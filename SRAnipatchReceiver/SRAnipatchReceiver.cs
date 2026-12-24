using System;
using Elements.Core;
using FrooxEngine;
using ResoniteModLoader;

namespace SRAnipatchReceiver
{
	public class SRAnipatch : ResoniteMod
	{
		internal const string VERSION_CONSTANT = "1.0.0";
		public override string Name => "SRAnipatchReceiver";
		public override string Author => "Noble";
		public override string Version => VERSION_CONSTANT;
		public override string Link => "https://github.com/noblereign/ResoniteSRAnipatchReceiver";

		private static ModConfiguration? _config;
		private static bool _initialized;

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<bool> ModEnabled = new("Enabled", "Mod Enabled", () => true);

		[AutoRegisterConfigKey]
		private static readonly ModConfigurationKey<int> OscPort = new("osc_port", "SRAnipatch OSC port", () => SRAPOSC.DefaultPort);

		public override void OnEngineInit()
		{
			_config = GetConfiguration();

			_config?.OnThisConfigurationChanged += OnConfigurationChanged;

			Engine.Current.OnShutdown += OnShutdown;

			Engine.Current.RunPostInit(() =>
			{
				try
				{
					int port = _config?.GetValue(OscPort) ?? SRAPOSC.DefaultPort;
					if (port < 1 || port > 65535)
					{
						Warn($"Invalid OSC port {port}; falling back to {SRAPOSC.DefaultPort}.");
						port = SRAPOSC.DefaultPort;
					}

					SRAPOSC.Start(port);
					var gen = new SRAnipatchInterface();
					Engine.Current.InputInterface.RegisterInputDriver(gen);
					_initialized = true;
				}
				catch (Exception e)
				{
					Warn("Module failed to initialize.");
					Warn(e.ToString());
				}
			});
		}

		private static void OnShutdown()
		{
			_config?.OnThisConfigurationChanged -= OnConfigurationChanged;

			_initialized = false;
			SRAPOSC.Teardown();
		}

		private static void OnConfigurationChanged(ConfigurationChangedEvent e)
		{
			if (!_initialized || e.Key != OscPort)
			{
				return;
			}

			int newPort = e.Config.GetValue(OscPort);
			if (newPort < 1 || newPort > 65535)
			{
				Warn($"Invalid OSC port {newPort}; expected 1-65535.");
				return;
			}

			try
			{
				SRAPOSC.Restart(newPort);
			}
			catch (Exception ex)
			{
				Warn($"Failed to restart OSC listener on port {newPort}.");
				Warn(ex.ToString());
			}
		}

		private class SRAnipatchInterface : IInputDriver
		{
			private Mouth? _mouth;
			public int UpdateOrder => 100;

			public void CollectDeviceInfos(DataTreeList list)
			{
				var mouthDataTreeDictionary = new DataTreeDictionary
				{
					{ "Name", "SRAnipatch Lip Tracking" },
					{ "Type", "Lip Tracking" },
					{ "Model", "Lip Tracker" }
				};
				list.Add(mouthDataTreeDictionary);
			}

			public void RegisterInputs(InputInterface inputInterface)
			{
				_mouth = new Mouth(inputInterface, "SRAnipatch Lip Tracking",
				[
					MouthParameterGroup.JawPose,
					MouthParameterGroup.JawOpen,
					MouthParameterGroup.TonguePose,
					MouthParameterGroup.TongueRoll,
					MouthParameterGroup.LipRaise,
					MouthParameterGroup.LipHorizontal,
					MouthParameterGroup.SmileFrown,
					MouthParameterGroup.MouthPout,
					MouthParameterGroup.LipOverturn,
					MouthParameterGroup.LipOverUnder,
					MouthParameterGroup.CheekPuffSuck
				]);
			}

			public void UpdateInputs(float deltaTime)
			{
				if (_mouth is null)
				{
					return;
				}

				if (!(_config?.GetValue(ModEnabled) ?? true))
				{
					_mouth.IsTracking = false;
					return;
				}

				Span<float> frame = stackalloc float[SRAPOSC.ExpressionCount];
				if (!SRAPOSC.TryGetExpressions(frame))
				{
					_mouth.IsTracking = false;
					return;
				}

				static float Get(ReadOnlySpan<float> data, SRAnipatchExpression expression) => data[(int)expression];

				_mouth.IsTracking = true;

				float jawHorizontal = Get(frame, SRAnipatchExpression.JawRight) - Get(frame, SRAnipatchExpression.JawLeft);
				float jawDown = Get(frame, SRAnipatchExpression.MouthApeShape);
				float jawForward = Get(frame, SRAnipatchExpression.JawForward);
				_mouth.Jaw = new float3(jawHorizontal, -jawDown, jawForward);
				_mouth.JawOpen = Get(frame, SRAnipatchExpression.JawOpen);

				float tongueOut = (Get(frame, SRAnipatchExpression.TongueLongStep1) + Get(frame, SRAnipatchExpression.TongueLongStep2)) * 0.5f;
				float tongueUp = Get(frame, SRAnipatchExpression.TongueUp) - Get(frame, SRAnipatchExpression.TongueDown);
				float tongueRight = Get(frame, SRAnipatchExpression.TongueRight) - Get(frame, SRAnipatchExpression.TongueLeft);
				_mouth.Tongue = new float3(tongueRight, tongueUp, tongueOut);
				_mouth.TongueRoll = Get(frame, SRAnipatchExpression.TongueRoll);

				_mouth.LipUpperLeftRaise = Get(frame, SRAnipatchExpression.MouthUpperUpLeft);
				_mouth.LipUpperRightRaise = Get(frame, SRAnipatchExpression.MouthUpperUpRight);
				_mouth.LipLowerLeftRaise = Get(frame, SRAnipatchExpression.MouthLowerDownLeft);
				_mouth.LipLowerRightRaise = Get(frame, SRAnipatchExpression.MouthLowerDownRight);

				_mouth.LipUpperHorizontal = Get(frame, SRAnipatchExpression.MouthUpperRight) - Get(frame, SRAnipatchExpression.MouthUpperLeft);
				_mouth.LipLowerHorizontal = Get(frame, SRAnipatchExpression.MouthLowerRight) - Get(frame, SRAnipatchExpression.MouthLowerLeft);

				_mouth.MouthLeftSmileFrown = Get(frame, SRAnipatchExpression.MouthSmileLeft) - Get(frame, SRAnipatchExpression.MouthSadLeft);
				_mouth.MouthRightSmileFrown = Get(frame, SRAnipatchExpression.MouthSmileRight) - Get(frame, SRAnipatchExpression.MouthSadRight);

				float pout = Get(frame, SRAnipatchExpression.MouthPout);
				_mouth.MouthPoutLeft = pout;
				_mouth.MouthPoutRight = pout;

				float topOverturn = Get(frame, SRAnipatchExpression.MouthUpperOverturn);
				_mouth.LipTopLeftOverturn = topOverturn;
				_mouth.LipTopRightOverturn = topOverturn;

				float bottomOverturn = Get(frame, SRAnipatchExpression.MouthLowerOverturn);
				_mouth.LipBottomLeftOverturn = bottomOverturn;
				_mouth.LipBottomRightOverturn = bottomOverturn;

				float topOverUnder = -Get(frame, SRAnipatchExpression.MouthUpperInside);
				_mouth.LipTopLeftOverUnder = topOverUnder;
				_mouth.LipTopRightOverUnder = topOverUnder;

				float bottomOverUnder = Get(frame, SRAnipatchExpression.MouthLowerOverlay) - Get(frame, SRAnipatchExpression.MouthLowerInside);
				_mouth.LipBottomLeftOverUnder = bottomOverUnder;
				_mouth.LipBottomRightOverUnder = bottomOverUnder;

				float cheekSuck = Get(frame, SRAnipatchExpression.CheekSuck);
				_mouth.CheekLeftPuffSuck = Get(frame, SRAnipatchExpression.CheekPuffLeft) - cheekSuck;
				_mouth.CheekRightPuffSuck = Get(frame, SRAnipatchExpression.CheekPuffRight) - cheekSuck;
			}
		}
	}
}