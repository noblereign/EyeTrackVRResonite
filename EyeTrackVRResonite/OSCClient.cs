using OscCore;
using OscCore.LowLevel;
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace EyeTrackVRResonite
{
    // Credit to yewnyx on the VRC OSC Discord for this

    public class ETVROSC
    {
        private static bool _oscSocketState;
        public static readonly Dictionary<string, float> EyeDataWithAddress = [];
		private static DateTime? lastMessageTime;
		private static DateTime? lastPupilTime;

		private static UdpClient? _receiver;
        private static Task? _task;

        private const int DefaultPort = 9000;

        private static bool _isSingleEye = false;
		public static bool IsSingleEye
		{
			get => Volatile.Read(ref _isSingleEye);
			set => Volatile.Write(ref _isSingleEye, value);
		}

		public static bool IsTracking() {
			if (!lastMessageTime.HasValue) {
				return false;
			}
			if ((DateTime.UtcNow - lastMessageTime.Value).TotalSeconds > 10.0) {
				return false;
			}
			return true;
		}

		public static bool IsPupilSupported() {
			if (!lastPupilTime.HasValue) {
				return false;
			}
			if ((DateTime.UtcNow - lastPupilTime.Value).TotalSeconds > 10.0) {
				return false;
			}
			return true;
		}

		public ETVROSC(int? port = null)
        {
            if (_receiver != null)
            {
                return;
            }

            _receiver = port.HasValue
                ? new UdpClient(new IPEndPoint(IPAddress.Any, port.Value))
                : new UdpClient(new IPEndPoint(IPAddress.Any, DefaultPort));

            if (_receiver == null)
            {
                EyeTrackVR.Warn("Failed to create receiver!");
                return;
            }

            foreach (var shape in ETVRExpressions.EyeDataWithAddress)
                EyeDataWithAddress.Add(shape, 0f);

            _oscSocketState = true;
            _task = Task.Run(ListenLoop);
        }

        private static async void ListenLoop()
        {
            EyeTrackVR.Msg($"EyeTrackVR loop now listening on port {((IPEndPoint?)_receiver?.Client.LocalEndPoint)?.Port}");
            while (_oscSocketState)
            {
                var result = await _receiver!.ReceiveAsync();
                var bytes = new ArraySegment<byte>(result.Buffer, 0, result.Buffer.Length);
                if (IsBundle(bytes))
                {
                    var bundle = new OscBundleRaw(bytes);
                    foreach (var message in bundle)
                        ProcessOscMessage(message);
                }
                else
                {
                    var message = new OscMessageRaw(bytes);
                    ProcessOscMessage(message);
                }
            }
        }

        private static void ProcessOscMessage(OscMessageRaw message)
        {
            if (!EyeDataWithAddress.ContainsKey(message.Address))
            {
                EyeTrackVR.Warn($"Unknown OSC Address: {message.Address}");
                return;
            }

            var arg = message[0];

            switch (arg.Type)
            {
                case (OscToken.Float):
                    EyeDataWithAddress[message.Address] = message.ReadFloat(ref arg);

					if (message.Address == "/avatar/parameters/v2/EyeX" || message.Address == "/avatar/parameters/v2/EyeY")
						IsSingleEye = true;
					else if (message.Address == "/avatar/parameters/v2/EyeLeftX" || message.Address == "/avatar/parameters/v2/EyeRightX")
						IsSingleEye = false;

                    if (message.Address == "/avatar/parameters/v2/PupilDilation" || message.Address == "/avatar/parameters/v2/PupilDiameter" || message.Address == "/avatar/parameters/v2/PupilDiameterLeft" || message.Address == "/avatar/parameters/v2/PupilDiameterRight")
                        lastPupilTime = DateTime.UtcNow;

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

			lastMessageTime = DateTime.UtcNow;
		}

        private static readonly byte[] BundlePrefix = Encoding.ASCII.GetBytes("#bundle");
        private static bool IsBundle(System.ArraySegment<byte> bytes)
        {
            var prefix = BundlePrefix;
            if (bytes.Count < prefix.Length)
                return false;

            var i = 0;
            foreach (var b in bytes)
            {
                if (i < prefix.Length && b != prefix[i++])
                    return false;
                if (i == prefix.Length)
                    break;
            }
            return true;
        }


        public static void Teardown()
        {
            EyeTrackVR.Msg("EyeTrackVR teardown called");
            _oscSocketState = false;
            _receiver?.Close();
            _task?.Wait();
            EyeTrackVR.Msg("EyeTrackVR teardown completed");
        }
    }
}
