using Elements.Core;
using FrooxEngine;
using ResoniteModLoader;
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
#pragma warning disable IDE0060 // Remove unused parameter

namespace EyeTrackVRResonite {
	public class EyeTrackVR : ResoniteMod {
		internal const string VERSION_CONSTANT = "5.0.0";
		public override string Name => "EyeTrackVRResonite";
		public override string Author => "qualia + Wolf-Seisenbacher + PLYSHKA + dfgHiatus + Noble";
		public override string Version => VERSION_CONSTANT;
		public override string Link => "https://github.com/noblereign/EyeTrackVRResonite";

		public override void OnEngineInit() {
			_config = GetConfiguration()!;
			MigrateLegacyConfig();
			Engine.Current.OnShutdown += () => {
				lock (_configSaveLock) {
					_isShuttingDown = true;
					_configSaveTimer?.Dispose();
					_configSaveTimer = null;
					if (_hasPendingConfigSave) {
						_hasPendingConfigSave = false;
						_config.Save(true);
					}
				}
				ETVROSC.Teardown();
			};

			Engine.Current.RunPostInit(() => {
				try {
					_etvr = new ETVROSC(_config.GetValue(OscPort));
					OscPort.OnChanged += (value) => {
						if (value is int port)
							ETVROSC.SchedulePortChange(port);
					};
					ETVROSC.ConfigValueReceived += HandleOscConfig;
					var gen = new EyeTrackVRInterface();
					Engine.Current.InputInterface.RegisterInputDriver(gen);
				} catch (Exception e) {
					Warn("Module failed to initialize.");
					Warn(e.ToString());
				}
			});
		}

		internal enum TrackingType {
			VRCFTv1,
			VRCFTv2
		}

		private static ETVROSC? _etvr;
		private static ModConfiguration? _config;

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<bool> ModEnabled = new("enabled", "Mod Enabled", () => true);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> Alpha = new("alpha", "Eye Swing Multiplier X", () => 1.0f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> Beta = new("beta", "Eye Swing Multiplier Y", () => 1.0f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> DilationScale = new("dilation_scale", "Dilation Scale Divider", () => 100.0f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<int> OscPort = new("osc_port", "EyeTrackVR OSC port", () => 9000);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<string> LegacyTrackingType = new("tracking_type", "Please use vrcft_version instead.", internalAccessOnly: true);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<TrackingType> OscTrackingType = new("vrcft_version", "Which parameters are being sent by EyeTrackVR?", () => TrackingType.VRCFTv2);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<bool> UseFakeWiden = new("fake_widen", "Use Fake Widen (for v1 only)", () => true);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<bool> AllowOscConfigChanges = new("allow_osc_config_changes", "Allow EyeTrackVR app to change config over OSC", () => true);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<bool> RemapOpennessToWiden = new("remap_openness", "Remap openness to also control eye widen (like in VRCFT's spec)", () => false);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<bool> RemapOpennessToSqueeze = new("remap_squeeze", "Remap openness to also control eye squeeze (like in VRCFT's spec)", () => false);

		private static void MigrateLegacyConfig() {
			if (!_config!.TryGetValue(LegacyTrackingType, out string? legacyValue) || string.IsNullOrEmpty(legacyValue))
				return;

			if (!_config.TryGetValue(OscTrackingType, out TrackingType _)) {
				Msg($"Migrating legacy tracking_type ({legacyValue}) to vrcft_version");
				_config.Set(OscTrackingType, legacyValue == nameof(TrackingType.VRCFTv1) ? TrackingType.VRCFTv1 : TrackingType.VRCFTv2);
			}

			_config.Unset(LegacyTrackingType);
			_config.Save(true);
		}

		// ETVR-side configs

		private static readonly Lock _configSaveLock = new();
		private static Timer? _configSaveTimer;
		private static bool _hasPendingConfigSave;
		private static bool _isShuttingDown;
		private const int ConfigSaveDebounceMs = 500;

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<bool> EmulateEyebrows = new("emulate_eyebrows", "Emulate eyebrows from eye openness", () => false);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> WidenThresholdV1Min = new("widen_threshold_v1_min", "Widen V1 Min", () => 0.6f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> WidenThresholdV1Max = new("widen_threshold_v1_max", "Widen V1 Max", () => 1.0f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> WidenThresholdV2Min = new("widen_threshold_v2_min", "Widen V2 Min", () => 0.6f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> WidenThresholdV2Max = new("widen_threshold_v2_max", "Widen V2 Max", () => 1.05f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> SqueezeThresholdV1Min = new("squeeze_threshold_v1_min", "Squeeze V1 Min", () => 0.07f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> SqueezeThresholdV1Max = new("squeeze_threshold_v1_max", "Squeeze V1 Max", () => 0.5f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> SqueezeThresholdV2Min = new("squeeze_threshold_v2_min", "Squeeze V2 Min", () => 0.07f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> SqueezeThresholdV2Max = new("squeeze_threshold_v2_max", "Squeeze V2 Max", () => -1.0f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> EyebrowThresholdRising = new("eyebrow_threshold_rising", "Eyebrow Rising", () => 0.8f);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<float> EyebrowThresholdLowering = new("eyebrow_threshold_lowering", "Eyebrow Lowering", () => 0.15f);

		private static readonly Dictionary<string, Action<object?>> OscConfigHandlers = new(StringComparer.Ordinal) {
			["gui_ShouldEmulateEyeWiden"] = raw => SetConfigBool("gui_ShouldEmulateEyeWiden", RemapOpennessToWiden, raw),
			["gui_ShouldEmulateEyeSquint"] = raw => SetConfigBool("gui_ShouldEmulateEyeSquint", RemapOpennessToSqueeze, raw),
			["gui_ShouldEmulateEyebrows"] = raw => SetConfigBool("gui_ShouldEmulateEyebrows", EmulateEyebrows, raw),
			["gui_WidenThresholdV1_min"] = raw => SetConfigFloat("gui_WidenThresholdV1_min", WidenThresholdV1Min, raw),
			["gui_WidenThresholdV1_max"] = raw => SetConfigFloat("gui_WidenThresholdV1_max", WidenThresholdV1Max, raw),
			["gui_WidenThresholdV2_min"] = raw => SetConfigFloat("gui_WidenThresholdV2_min", WidenThresholdV2Min, raw),
			["gui_WidenThresholdV2_max"] = raw => SetConfigFloat("gui_WidenThresholdV2_max", WidenThresholdV2Max, raw),
			["gui_SqueezeThresholdV1_min"] = raw => SetConfigFloat("gui_SqueezeThresholdV1_min", SqueezeThresholdV1Min, raw),
			["gui_SqueezeThresholdV1_max"] = raw => SetConfigFloat("gui_SqueezeThresholdV1_max", SqueezeThresholdV1Max, raw),
			["gui_SqueezeThresholdV2_min"] = raw => SetConfigFloat("gui_SqueezeThresholdV2_min", SqueezeThresholdV2Min, raw),
			["gui_SqueezeThresholdV2_max"] = raw => SetConfigFloat("gui_SqueezeThresholdV2_max", SqueezeThresholdV2Max, raw),
			["gui_EyebrowThresholdRising"] = raw => SetConfigFloat("gui_EyebrowThresholdRising", EyebrowThresholdRising, raw),
			["gui_EyebrowThresholdLowering"] = raw => SetConfigFloat("gui_EyebrowThresholdLowering", EyebrowThresholdLowering, raw),
		};

		private static void HandleOscConfig(string key, object? raw) {
			if (!_config!.GetValue(AllowOscConfigChanges))
				return;

			if (!OscConfigHandlers.TryGetValue(key, out var handler)) {
				Warn($"Unknown OSC config key: {key} ({raw?.GetType().Name ?? "null"} = {raw})");
				return;
			}

			handler(raw);
		}

		private static void SetConfigBool(string oscKey, ModConfigurationKey<bool> key, object? raw) {
			if (!TryReadBool(raw, out bool value)) {
				Warn($"Invalid bool for OSC config '{oscKey}': {raw?.GetType().Name ?? "null"} = {raw}");
				return;
			}

			if (_config!.GetValue(key) == value)
				return;

			_config.Set(key, value);
			ScheduleConfigSave();
		}

		private static void SetConfigFloat(string oscKey, ModConfigurationKey<float> key, object? raw) {
			if (!TryReadFloat(raw, out float value)) {
				Warn($"Invalid float for OSC config '{oscKey}': {raw?.GetType().Name ?? "null"} = {raw}");
				return;
			}

			if (Math.Abs(_config!.GetValue(key) - value) <= 1e-6f)
				return;

			_config.Set(key, value);
			ScheduleConfigSave();
		}

		private static bool TryReadBool(object? raw, out bool value) {
			switch (raw) {
				case bool b:
					value = b;
					return true;
				case int i:
					value = i != 0;
					return true;
				case float f when float.IsFinite(f):
					value = f != 0f;
					return true;
				default:
					value = false;
					return false;
			}
		}

		private static bool TryReadFloat(object? raw, out float value) {
			switch (raw) {
				case float f when float.IsFinite(f):
					value = f;
					return true;
				case double d when double.IsFinite(d):
					value = (float)d;
					return true;
				case int i:
					value = i;
					return true;
				default:
					value = 0f;
					return false;
			}
		}

		private static void ScheduleConfigSave() {
			lock (_configSaveLock) {
				if (_isShuttingDown)
					return;

				_hasPendingConfigSave = true;
				if (_configSaveTimer == null)
					_configSaveTimer = new Timer(_ => FlushConfigSave(), null, ConfigSaveDebounceMs, Timeout.Infinite);
				else
					_configSaveTimer.Change(ConfigSaveDebounceMs, Timeout.Infinite);
			}
		}

		private static void FlushConfigSave() {
			lock (_configSaveLock) {
				if (!_hasPendingConfigSave)
					return;

				_hasPendingConfigSave = false;
				_config?.Save(true);
			}
		}

		private class EyeTrackVRInterface : IInputDriver {
			private Eyes? _eyes;
			private const float DefaultPupilSize = 0.0035f;
			public int UpdateOrder => 100;

			public void CollectDeviceInfos(DataTreeList list) {
				var eyeDataTreeDictionary = new DataTreeDictionary
				{
					{ "Name", "EyeTrackVR Eye Tracking" },
					{ "Type", "Eye Tracking" },
					{ "Model", "ETVR Module" }
				};
				list.Add(eyeDataTreeDictionary);
			}

			public void RegisterInputs(InputInterface inputInterface) {
				_eyes = new Eyes(inputInterface, "EyeTrackVR Eye Tracking", true);
			}

			private const float RemapEpsilon = 1e-4f;

			private static float OpennessRemap(float openness, bool allowWidenRemap, bool isWiden, float widenMin, float widenMax) {
				float clampedOpenness = float.IsFinite(openness) ? MathX.Clamp01(openness) : 0f;
				if (!allowWidenRemap)
					return isWiden ? 0f : clampedOpenness;

				if (isWiden)
					return SafeRemap(openness, widenMin, widenMax, 0f, 1f, 0f);

				return SafeRemap(openness, 0f, widenMin, 0f, 1f, clampedOpenness);
			}

			private static float SqueezeRemap(float openness, bool allowSqueezeRemap, float squeezeMin, float squeezeMax, float fallback = 0f) {
				return allowSqueezeRemap ? SafeRemap(openness, squeezeMin, squeezeMax, 1f, 0f, fallback) : fallback;
			}

			private static float SafeRemap(float value, float inMin, float inMax, float outMin, float outMax, float fallback = 0f) {
				if (!float.IsFinite(value) || !float.IsFinite(inMin) || !float.IsFinite(inMax) || !float.IsFinite(outMin) || !float.IsFinite(outMax))
					return fallback;

				// when changing settings sometimes they get sent in bursts, which might cause the values to make no sense for a sec, this is here to prevent weird math
				if (inMax - inMin <= RemapEpsilon)
					return fallback;

				float remapped = MathX.Remap(value, inMin, inMax, outMin, outMax);
				if (!float.IsFinite(remapped))
					return fallback;

				return Math.Clamp(remapped, Math.Min(outMin, outMax), Math.Max(outMin, outMax));
			}

			private static float BrowRemap(float openness, bool allowBrowEmulation, float loweringThreshold, float risingThreshold, float rawBrow = 0f, float minOpenness = 0f, float maxOpenness = 1f) {
				if (!allowBrowEmulation)
					return rawBrow;

				if (!float.IsFinite(openness) || !float.IsFinite(loweringThreshold) || !float.IsFinite(risingThreshold))
					return rawBrow;

				// ditto to SafeRemap
				if (loweringThreshold > risingThreshold)
					return rawBrow;

				if (openness > risingThreshold)
					return SafeRemap(openness, risingThreshold, maxOpenness, 0f, 1f, 0f);

				if (openness < loweringThreshold)
					return SafeRemap(openness, minOpenness, loweringThreshold, -1f, 0f, 0f);

				return 0f;
			}

			[UnsafeAccessor(UnsafeAccessorKind.Method, Name = "set_SupportsPupilTracking")]
			static extern void SetSupportsPupilTracking(Eyes target, bool value);

			public void UpdateInputs(float deltaTime) {
				if (_eyes == null) return;

				if (!_config!.GetValue(ModEnabled)) {
					_eyes.IsTracking = false;
					_eyes.IsEyeTrackingActive = false;
					return;
				}

				_eyes.IsEyeTrackingActive = ETVROSC.IsTracking();
				_eyes.IsTracking = _eyes.IsEyeTrackingActive;
				SetSupportsPupilTracking(_eyes, ETVROSC.IsPupilSupported());

				bool remapOpenness = _config.GetValue(RemapOpennessToWiden);
				bool remapSqueeze = _config.GetValue(RemapOpennessToSqueeze);
				bool emulateEyebrows = _config.GetValue(EmulateEyebrows);
				float browLowering = _config.GetValue(EyebrowThresholdLowering);
				float browRising = _config.GetValue(EyebrowThresholdRising);

				if (_config.GetValue(OscTrackingType) is TrackingType.VRCFTv2) {
					float widenMin = _config.GetValue(WidenThresholdV2Min);
					float widenMax = _config.GetValue(WidenThresholdV2Max);
					float squeezeMin = _config.GetValue(SqueezeThresholdV2Min);
					float squeezeMax = _config.GetValue(SqueezeThresholdV2Max);

					float dilationScale = MathX.Max(_config.GetValue(DilationScale), 0.00001f);
					float pupilLeft, pupilRight, combinedPupil;

					if (ETVROSC.HasSeparatePupilDiameter()) {
						pupilLeft = MathX.Clamp01(ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/PupilDiameterLeft"] / dilationScale);
						pupilRight = MathX.Clamp01(ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/PupilDiameterRight"] / dilationScale);
						combinedPupil = MathX.Average(pupilLeft, pupilRight);
					} else {
						float singlePupil = MathX.Clamp01(ETVROSC.EyeDataWithAddress[ETVROSC.UsesDiameter() ? "/avatar/parameters/v2/PupilDiameter" : "/avatar/parameters/v2/PupilDilation"] / dilationScale);
						pupilLeft = pupilRight = combinedPupil = singlePupil;
					}

					if (ETVROSC.IsSingleEye) { // need to compute left and right from combined eye
						var eyeDirection = Project2DTo3D(ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeX"], ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeY"]);
						float rawLid = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeLid"];
						float rawSquint = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeSquint"];
						float rawBrow = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/BrowExpression"];

						float openness = OpennessRemap(rawLid, remapOpenness, false, widenMin, widenMax);
						float widen = OpennessRemap(rawLid, remapOpenness, true, widenMin, widenMax);
						float squeeze = SqueezeRemap(rawLid, remapSqueeze, squeezeMin, squeezeMax, rawSquint);
						float brow = BrowRemap(rawLid, emulateEyebrows, browLowering, browRising, rawBrow, 0f, 1f);

						UpdateEye(eyeDirection, float3.Zero, true, combinedPupil, openness, widen, squeeze, brow, deltaTime, _eyes.CombinedEye);
						UpdateEye(eyeDirection, float3.Zero, true, pupilLeft, openness, widen, squeeze, brow, deltaTime, _eyes.LeftEye);
						UpdateEye(eyeDirection, float3.Zero, true, pupilRight, openness, widen, squeeze, brow, deltaTime, _eyes.RightEye);
					} else { // need to compute combined parameters from both eyes
						var leftEyeDirection = Project2DTo3D(ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeLeftX"], ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeLeftY"]);
						float rawLeftLid = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeLidLeft"];
						float rawLeftSquint = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeSquintLeft"];
						float rawLeftBrow = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/BrowExpressionLeft"];

						float leftOpenness = OpennessRemap(rawLeftLid, remapOpenness, false, widenMin, widenMax);
						float leftWiden = OpennessRemap(rawLeftLid, remapOpenness, true, widenMin, widenMax);
						float leftSqueeze = SqueezeRemap(rawLeftLid, remapSqueeze, squeezeMin, squeezeMax, rawLeftSquint);
						float leftBrow = BrowRemap(rawLeftLid, emulateEyebrows, browLowering, browRising, rawLeftBrow, 0f, 1f);

						UpdateEye(leftEyeDirection, float3.Zero, true, pupilLeft, leftOpenness, leftWiden, leftSqueeze, leftBrow, deltaTime, _eyes.LeftEye);

						var rightEyeDirection = Project2DTo3D(ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeRightX"], ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeRightY"]);
						float rawRightLid = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeLidRight"];
						float rawRightSquint = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/EyeSquintRight"];
						float rawRightBrow = ETVROSC.EyeDataWithAddress["/avatar/parameters/v2/BrowExpressionRight"];

						float rightOpenness = OpennessRemap(rawRightLid, remapOpenness, false, widenMin, widenMax);
						float rightWiden = OpennessRemap(rawRightLid, remapOpenness, true, widenMin, widenMax);
						float rightSqueeze = SqueezeRemap(rawRightLid, remapSqueeze, squeezeMin, squeezeMax, rawRightSquint);
						float rightBrow = BrowRemap(rawRightLid, emulateEyebrows, browLowering, browRising, rawRightBrow, 0f, 1f);

						UpdateEye(rightEyeDirection, float3.Zero, true, pupilRight, rightOpenness, rightWiden, rightSqueeze, rightBrow, deltaTime, _eyes.RightEye);

						var combinedDirection = MathX.Average(leftEyeDirection, rightEyeDirection);
						var combinedOpenness = OpennessRemap(MathX.Average(rawLeftLid, rawRightLid), remapOpenness, false, widenMin, widenMax);

						UpdateEye(
							combinedDirection,
							float3.Zero,
							true,
							combinedPupil,
							combinedOpenness,
							0f, // These get calculated immediately after
							0f,
							0f,
							deltaTime,
							_eyes.CombinedEye
						);

						_eyes.ComputeCombinedEyeParameters();
					}
				} else {
					float widenMin = _config.GetValue(WidenThresholdV1Min);
					float widenMax = _config.GetValue(WidenThresholdV1Max);
					float squeezeMin = _config.GetValue(SqueezeThresholdV1Min);
					float squeezeMax = _config.GetValue(SqueezeThresholdV1Max);

					var fakeWiden = _config.GetValue(UseFakeWiden) ? MathX.Remap(MathX.Clamp01(ETVROSC.EyeDataWithAddress["/avatar/parameters/EyesY"]), 0f, 1f, 0f, 0.33f) : 0f;
					var pupilDiameter = MathX.Clamp01(ETVROSC.EyeDataWithAddress["/avatar/parameters/EyesDilation"] / MathX.Max(_config.GetValue(DilationScale), 0.00001f));

					var leftEyeDirection = Project2DTo3D(ETVROSC.EyeDataWithAddress["/avatar/parameters/LeftEyeX"], ETVROSC.EyeDataWithAddress["/avatar/parameters/EyesY"]);
					float rawLeftLid = ETVROSC.EyeDataWithAddress["/avatar/parameters/LeftEyeLidExpandedSqueeze"];

					var leftEyeOpenness = OpennessRemap(rawLeftLid, remapOpenness, false, widenMin, widenMax);
					var leftEyeWiden = OpennessRemap(rawLeftLid, remapOpenness, true, widenMin, widenMax);
					var leftEyeSqueeze = SqueezeRemap(rawLeftLid, remapSqueeze, squeezeMin, squeezeMax, fakeWiden);
					var leftEyeBrow = BrowRemap(rawLeftLid, emulateEyebrows, browLowering, browRising, 0f, -1f, 1f);

					UpdateEye(leftEyeDirection, float3.Zero, true, pupilDiameter, leftEyeOpenness, leftEyeWiden, leftEyeSqueeze, leftEyeBrow, deltaTime, _eyes.LeftEye);

					var rightEyeDirection = Project2DTo3D(ETVROSC.EyeDataWithAddress["/avatar/parameters/RightEyeX"], ETVROSC.EyeDataWithAddress["/avatar/parameters/EyesY"]);
					float rawRightLid = ETVROSC.EyeDataWithAddress["/avatar/parameters/RightEyeLidExpandedSqueeze"];

					var rightEyeOpenness = OpennessRemap(rawRightLid, remapOpenness, false, widenMin, widenMax);
					var rightEyeWiden = OpennessRemap(rawRightLid, remapOpenness, true, widenMin, widenMax);
					var rightEyeSqueeze = SqueezeRemap(rawRightLid, remapSqueeze, squeezeMin, squeezeMax, fakeWiden);
					var rightEyeBrow = BrowRemap(rawRightLid, emulateEyebrows, browLowering, browRising, 0f, -1f, 1f);

					UpdateEye(rightEyeDirection, float3.Zero, true, pupilDiameter, rightEyeOpenness, rightEyeWiden, rightEyeSqueeze, rightEyeBrow, deltaTime, _eyes.RightEye);

					var combinedDirection = MathX.Average(leftEyeDirection, rightEyeDirection);
					var combinedOpenness = MathX.Average(leftEyeOpenness, rightEyeOpenness);
					UpdateEye(combinedDirection, float3.Zero, true, pupilDiameter, combinedOpenness, 0f, 0f, 0f, deltaTime, _eyes.CombinedEye);

					_eyes.ComputeCombinedEyeParameters();
				}

				_eyes.ConvergenceDistance = 0f;
				_eyes.Timestamp += deltaTime;
				_eyes.FinishUpdate();
			}

			private static void UpdateEye(float3 gazeDirection, float3 gazeOrigin, bool status, float pupilSize,
				float openness, float widen, float squeeze, float brow, float deltaTime, Eye eye) {
				eye.IsDeviceActive = Engine.Current.InputInterface.VR_Active;
				eye.IsTracking = status;

				if (eye.IsTracking) {
					eye.UpdateWithDirection(gazeDirection);
					eye.RawPosition = gazeOrigin;
					eye.PupilDiameter = pupilSize != 0f ? pupilSize : DefaultPupilSize;
				}

				eye.Openness = openness;
				eye.Widen = widen;
				eye.Squeeze = squeeze;
				eye.OuterBrowVertical = brow;
				eye.InnerBrowVertical = brow;
			}

			private static float3 Project2DTo3D(float x, float y) {
				return new float3(MathX.Tan(_config!.GetValue(Alpha) * x),
					MathX.Tan(_config.GetValue(Beta) * y),
					1f).Normalized;
			}
		}
	}
}
