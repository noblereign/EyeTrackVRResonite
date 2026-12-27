using Rug.Osc;
using System;
using System.Collections.Generic;
using System.Net.Sockets;
using System.Threading;

namespace EyeTrackVRResonite {
	public class ETVROSC {
		private static readonly Lock _lifecycleLock = new();
		private static Timer? _debounceTimer;
		private const int PortChangeDebounceMs = 500;
		private static int _pendingPort;
		private static bool _isShuttingDown;

		public static readonly Dictionary<string, float> EyeDataWithAddress = [];
		private static long _lastMessageTicks;
		private static long _lastPupilTicks;
		private static long _lastSeparatePupilTicks;
		private static long _lastDiameterTicks;

		private static OscReceiver? _receiver;
		private static CancellationTokenSource? _cts;
		private static Thread? _listenThread;
		private static int? _currentPort;

		private const int DefaultPort = 9000;
		public static event Action<string, object?>? ConfigValueReceived;

		private static bool _isSingleEye = false;
		public static bool IsSingleEye {
			get => Volatile.Read(ref _isSingleEye);
			set => Volatile.Write(ref _isSingleEye, value);
		}

		public static bool IsPupilSupported() => HasSeparatePupilDiameter() || IsRecent(Interlocked.Read(ref _lastPupilTicks));
		public static bool IsTracking() => IsRecent(Interlocked.Read(ref _lastMessageTicks));
		public static bool HasSeparatePupilDiameter() => IsRecent(Interlocked.Read(ref _lastSeparatePupilTicks));
		public static bool UsesDiameter() => IsRecent(Interlocked.Read(ref _lastDiameterTicks));

		private static bool IsRecent(long ticks) {
			if (ticks == 0) return false;
			return (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalSeconds <= 10;
		}

		static ETVROSC() {
			foreach (var shape in ETVRExpressions.EyeDataWithAddress)
				EyeDataWithAddress.TryAdd(shape, 0f);
		}

		public ETVROSC(int? port = null) {
			ChangePort(port ?? DefaultPort);
		}

		public static void SchedulePortChange(int port, int delayMs = PortChangeDebounceMs) {
			if (delayMs <= 0) {
				ChangePort(port);
				return;
			}

			lock (_lifecycleLock) {
				if (_isShuttingDown) return;

				_pendingPort = port;
				if (_debounceTimer == null)
					_debounceTimer = new Timer(OnDebounceElapsed, null, delayMs, Timeout.Infinite);
				else
					_debounceTimer.Change(delayMs, Timeout.Infinite);
			}
		}

		private static void OnDebounceElapsed(object? _) {
			lock (_lifecycleLock) {
				if (_isShuttingDown) return;
				ChangePortInternal(_pendingPort);
			}
		}

		public static void ChangePort(int port) {
			lock (_lifecycleLock) {
				if (_isShuttingDown) return;
				_debounceTimer?.Change(Timeout.Infinite, Timeout.Infinite);
				ChangePortInternal(port);
			}
		}

		private static void ChangePortInternal(int port) {
			if (port is < 1 or > 65535) {
				EyeTrackVR.Warn($"Invalid EyeTrackVR OSC port: {port}. Keeping current listener.");
				return;
			}

			if (_receiver != null && _currentPort == port && _listenThread is { IsAlive: true }) {
				EyeTrackVR.Msg($"EyeTrackVR receiver is already listening on port {port}.");
				return;
			}

			OscReceiver? newReceiver = null;
			try {
				newReceiver = new OscReceiver(port);
				newReceiver.Connect();
			} catch (Exception e) {
				newReceiver?.Dispose();
				EyeTrackVR.Warn($"Failed to bind EyeTrackVR OSC receiver to port {port}: {e.Message}");
				return;
			}

			TeardownInternal();

			var cts = new CancellationTokenSource();
			var token = cts.Token;

			_receiver = newReceiver;
			_currentPort = port;
			_cts = cts;
			_listenThread = new Thread(() => ListenLoop(newReceiver, token)) {
				IsBackground = true,
				Name = "EyeTrackVR OSC Listener"
			};
			_listenThread.Start();
		}

		private static void ListenLoop(OscReceiver receiver, CancellationToken token) {
			try {
				EyeTrackVR.Msg($"Listening for EyeTrackVR on port {receiver.Port}");
				while (!token.IsCancellationRequested && receiver.State == OscSocketState.Connected) {
					var packet = receiver.Receive();
					try {
						ProcessPacket(packet);
					} catch (Exception e) {
						EyeTrackVR.Warn($"Error processing EyeTrackVR OSC packet: {e.Message}");
					}
				}
			} catch (OperationCanceledException) {
				// port is switching or engine is shutting down
			} catch (ObjectDisposedException) {
				// receiver was closed
			} catch (SocketException e) when (token.IsCancellationRequested || receiver.State != OscSocketState.Connected) {
				EyeTrackVR.Msg($"EyeTrackVR listener stopped: {e.Message}");
			} catch (Exception e) when (token.IsCancellationRequested || receiver.State != OscSocketState.Connected) {
				EyeTrackVR.Msg($"EyeTrackVR listener closed: {e.Message}");
			} catch (Exception e) {
				EyeTrackVR.Warn($"EyeTrackVR listener exited unexpectedly: {e}");
			}
		}

		private static void ProcessPacket(OscPacket packet) {
			if (packet is OscBundle bundle) {
				foreach (var element in bundle)
					ProcessPacket(element);
			} else if (packet is OscMessage message) {
				ProcessOscMessage(message);
			}
		}

		private const string ConfigSetPrefix = "/command/set/";
		private static void ProcessConfigMessage(OscMessage message) {
			if (message.Count == 0)
				return;

			string key = message.Address[ConfigSetPrefix.Length..].TrimEnd('/');
			if (string.IsNullOrEmpty(key))
				return;

			ConfigValueReceived?.Invoke(key, message[0]);
		}

		private static void ProcessOscMessage(OscMessage message) {
			if (message.Address.StartsWith(ConfigSetPrefix, StringComparison.Ordinal)) {
				ProcessConfigMessage(message);
				return;
			}

			if (!EyeDataWithAddress.ContainsKey(message.Address)) {
				EyeTrackVR.Warn($"Unknown OSC Address: {message.Address}");
				return;
			}

			if (message.Count == 0)
				return;

			var arg = message[0];

			switch (arg) {
				case float f:
					EyeDataWithAddress[message.Address] = f;

					switch (message.Address) {
						case "/avatar/parameters/v2/EyeX":
						case "/avatar/parameters/v2/EyeY":
							IsSingleEye = true;
							break;
						case "/avatar/parameters/v2/EyeLeftX":
						case "/avatar/parameters/v2/EyeRightX":
							IsSingleEye = false;
							break;
						case "/avatar/parameters/v2/PupilDiameterLeft":
						case "/avatar/parameters/v2/PupilDiameterRight":
							Interlocked.Exchange(ref _lastSeparatePupilTicks, DateTime.UtcNow.Ticks);
							break;
						case "/avatar/parameters/v2/PupilDilation":
						case "/avatar/parameters/EyesDilation":
							Interlocked.Exchange(ref _lastPupilTicks, DateTime.UtcNow.Ticks);
							break;
						case "/avatar/parameters/v2/PupilDiameter":
							long now = DateTime.UtcNow.Ticks;
							Interlocked.Exchange(ref _lastPupilTicks, now);
							Interlocked.Exchange(ref _lastDiameterTicks, now);
							break;
					}

					break;
				case int i:
					EyeDataWithAddress[message.Address] = i;
					break;
				case bool b:
					EyeDataWithAddress[message.Address] = b ? 0f : 1f;
					break;
				default:
					EyeTrackVR.Warn($"Unknown OSC type: {arg?.GetType().Name ?? "null"}");
					break;
			}

			Interlocked.Exchange(ref _lastMessageTicks, DateTime.UtcNow.Ticks);
		}

		private static void TeardownInternal() {
			var cts = _cts;
			var receiver = _receiver;
			var thread = _listenThread;

			_cts = null;
			_receiver = null;
			_listenThread = null;
			_currentPort = null;

			cts?.Cancel();
			receiver?.Close();

			if (thread != null && !thread.Join(TimeSpan.FromSeconds(2)))
				EyeTrackVR.Warn("Timed out waiting for EyeTrackVR listener thread shutdown.");

			receiver?.Dispose();
			Interlocked.Exchange(ref _lastMessageTicks, 0);
			Interlocked.Exchange(ref _lastPupilTicks, 0);
			Interlocked.Exchange(ref _lastSeparatePupilTicks, 0);
			Interlocked.Exchange(ref _lastDiameterTicks, 0);
			cts?.Dispose();
		}

		public static void Teardown() {
			EyeTrackVR.Msg("EyeTrackVR teardown called");
			lock (_lifecycleLock) {
				_isShuttingDown = true;
				_debounceTimer?.Dispose();
				_debounceTimer = null;
				TeardownInternal();
			}
			EyeTrackVR.Msg("EyeTrackVR teardown completed");
		}
	}
}