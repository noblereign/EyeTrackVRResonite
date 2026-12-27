using OscCore;
using OscCore.LowLevel;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EyeTrackVRResonite {
	// Credit to yewnyx on the VRC OSC Discord for this

	public class ETVROSC {
		private static readonly Lock _lifecycleLock = new();
		private static Timer? _debounceTimer;
		private const int PortChangeDebounceMs = 500;
		private static int _pendingPort;
		private static bool _isShuttingDown;

		public static readonly Dictionary<string, float> EyeDataWithAddress = [];
		private static long _lastMessageTicks;
		private static long _lastPupilTicks;


		private static UdpClient? _receiver;
		private static CancellationTokenSource? _cts;
		private static Task? _task;
		private static int? _currentPort;

		private const int DefaultPort = 9000;

		private static bool _isSingleEye = false;
		public static bool IsSingleEye {
			get => Volatile.Read(ref _isSingleEye);
			set => Volatile.Write(ref _isSingleEye, value);
		}
		public static bool IsTracking() {
			var ticks = Interlocked.Read(ref _lastMessageTicks);
			if (ticks == 0) return false;
			return (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalSeconds <= 10.0;
		}

		public static bool IsPupilSupported() {
			var ticks = Interlocked.Read(ref _lastPupilTicks);
			if (ticks == 0) return false;
			return (DateTime.UtcNow - new DateTime(ticks, DateTimeKind.Utc)).TotalSeconds <= 10.0;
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

			if (_receiver != null && _currentPort == port) {
				EyeTrackVR.Msg($"EyeTrackVR receiver is already listening on port {port}.");
				return;
			}

			UdpClient newReceiver;
			try {
				newReceiver = new UdpClient(new IPEndPoint(IPAddress.Any, port));
			} catch (Exception e) {
				EyeTrackVR.Warn($"Failed to bind EyeTrackVR OSC receiver to port {port}: {e.Message}");
				return;
			}

			TeardownInternal();

			_receiver = newReceiver;
			_currentPort = port;
			_cts = new CancellationTokenSource();
			var token = _cts.Token;
			_task = Task.Run(() => ListenLoop(newReceiver, token));
		}

		private static async Task ListenLoop(UdpClient receiver, CancellationToken token) {
			try {
				EyeTrackVR.Msg($"Listening for EyeTrackVR on port {((IPEndPoint?)receiver.Client.LocalEndPoint)?.Port}");
				while (!token.IsCancellationRequested) {
					var result = await receiver.ReceiveAsync(token);
					var bytes = new ArraySegment<byte>(result.Buffer, 0, result.Buffer.Length);
					if (IsBundle(bytes)) {
						var bundle = new OscBundleRaw(bytes);
						foreach (var message in bundle)
							ProcessOscMessage(message);
					} else {
						var message = new OscMessageRaw(bytes);
						ProcessOscMessage(message);
					}
				}
			} catch (OperationCanceledException) {
				// port is switching or engine is shutting down
			} catch (ObjectDisposedException) {
				// engine is shutting down
			} catch (SocketException e) when (token.IsCancellationRequested) {
				EyeTrackVR.Msg($"EyeTrackVR listener stopped: {e.Message}");
			} catch (Exception e) {
				EyeTrackVR.Warn($"EyeTrackVR listener exited unexpectedly: {e}");
			}
		}

		private static void ProcessOscMessage(OscMessageRaw message) {
			if (!EyeDataWithAddress.ContainsKey(message.Address)) {
				EyeTrackVR.Warn($"Unknown OSC Address: {message.Address}");
				return;
			}

			var arg = message[0];

			switch (arg.Type) {
				case (OscToken.Float):
					EyeDataWithAddress[message.Address] = message.ReadFloat(ref arg);

					if (message.Address == "/avatar/parameters/v2/EyeX" || message.Address == "/avatar/parameters/v2/EyeY")
						IsSingleEye = true;
					else if (message.Address == "/avatar/parameters/v2/EyeLeftX" || message.Address == "/avatar/parameters/v2/EyeRightX")
						IsSingleEye = false;

					if (message.Address == "/avatar/parameters/v2/PupilDilation" || message.Address == "/avatar/parameters/v2/PupilDiameter" || message.Address == "/avatar/parameters/v2/PupilDiameterLeft" || message.Address == "/avatar/parameters/v2/PupilDiameterRight")
						Interlocked.Exchange(ref _lastPupilTicks, DateTime.UtcNow.Ticks);

					break;
				case (OscToken.Int):
					EyeDataWithAddress[message.Address] = message.ReadInt(ref arg);
					break;
				case (OscToken.Bool):
					EyeDataWithAddress[message.Address] = message.ReadBool(ref arg) ? 0 : 1;
					break;
				default:
					EyeTrackVR.Warn($"Unknown OSC type: {arg.Type}");
					break;
			}

			Interlocked.Exchange(ref _lastMessageTicks, DateTime.UtcNow.Ticks);
		}

		private static readonly byte[] BundlePrefix = Encoding.ASCII.GetBytes("#bundle");
		private static bool IsBundle(ArraySegment<byte> bytes) {
			var prefix = BundlePrefix;
			if (bytes.Count < prefix.Length)
				return false;

			var i = 0;
			foreach (var b in bytes) {
				if (i < prefix.Length && b != prefix[i++])
					return false;
				if (i == prefix.Length)
					break;
			}
			return true;
		}

		private static void TeardownInternal() {
			var cts = _cts;
			var receiver = _receiver;
			var task = _task;

			_cts = null;
			_receiver = null;
			_task = null;
			_currentPort = null;

			cts?.Cancel();
			receiver?.Dispose();

			try {
				task?.Wait(TimeSpan.FromSeconds(2));
			} catch (AggregateException e) {
				EyeTrackVR.Warn($"Error waiting for EyeTrackVR listener shutdown: {e.Flatten().Message}");
			}

			Interlocked.Exchange(ref _lastMessageTicks, 0);
			Interlocked.Exchange(ref _lastPupilTicks, 0);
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