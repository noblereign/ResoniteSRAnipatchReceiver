using OscCore;
using OscCore.LowLevel;
using System;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace SRAnipatchReceiver
{
	// Credit to yewnyx on the VRC OSC Discord for this
	public static class SRAPOSC
	{
		public const int ExpressionCount = 37;
		public const int DefaultPort = 9337;

		private static readonly TimeSpan PacketTimeout = TimeSpan.FromMilliseconds(500);
		private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(2);

		private static readonly Lock _lifecycleLock = new();
		private static readonly Lock _expressionLock = new();
		private static readonly float[] _expressionData = new float[ExpressionCount];

		private static bool _hasReceivedPacket;
		private static long _lastPacketTimestamp;

		private static volatile bool _oscSocketState;
		private static int _activePort;
		private static CancellationTokenSource? _cts;
		private static UdpClient? _receiver;
		private static Task? _task;

		public static void Start(int port = DefaultPort)
		{
			lock (_lifecycleLock)
			{
				if (_receiver != null && _activePort == port)
				{
					return;
				}

				if (_receiver != null || _task != null)
				{
					TeardownCore();
				}

				StartCore(port);
			}
		}

		public static void Restart(int port)
		{
			lock (_lifecycleLock)
			{
				if (_receiver != null && _activePort == port)
				{
					return;
				}

				TeardownCore();
				StartCore(port);
			}
		}

		public static void Teardown()
		{
			lock (_lifecycleLock)
			{
				TeardownCore();
			}
		}

		public static bool TryGetExpressions(Span<float> destination)
		{
			if (destination.Length < ExpressionCount)
			{
				return false;
			}

			lock (_expressionLock)
			{
				if (!_hasReceivedPacket || Stopwatch.GetElapsedTime(_lastPacketTimestamp) > PacketTimeout)
				{
					return false;
				}

				_expressionData.AsSpan().CopyTo(destination);
				return true;
			}
		}

		private static void StartCore(int port)
		{
			var receiver = new UdpClient(new IPEndPoint(IPAddress.Any, port));
			var cts = new CancellationTokenSource();

			_receiver = receiver;
			_cts = cts;
			_activePort = port;
			_oscSocketState = true;

			_task = Task.Run(() => ListenLoop(receiver, cts.Token));
		}

		private static void TeardownCore()
		{
			if (_receiver == null && _task == null)
			{
				return;
			}

			SRAnipatch.Msg("SRAnipatch teardown called");
			_oscSocketState = false;
			_cts?.Cancel();
			_receiver?.Close();
			_task?.Wait(ShutdownTimeout);

			_cts?.Dispose();
			_cts = null;
			_receiver = null;
			_task = null;
			_activePort = 0;

			lock (_expressionLock)
			{
				_hasReceivedPacket = false;
				_lastPacketTimestamp = 0;
				Array.Clear(_expressionData);
			}

			SRAnipatch.Msg("SRAnipatch teardown completed");
		}

		private static async Task ListenLoop(UdpClient receiver, CancellationToken token)
		{
			SRAnipatch.Msg($"SRAnipatch loop now listening on port {((IPEndPoint?)receiver.Client.LocalEndPoint)?.Port}");

			while (_oscSocketState && !token.IsCancellationRequested)
			{
				UdpReceiveResult result;
				try
				{
					result = await receiver.ReceiveAsync(token);
				}
				catch (OperationCanceledException) when (!_oscSocketState || token.IsCancellationRequested)
				{
					break;
				}
				catch (ObjectDisposedException) when (!_oscSocketState)
				{
					break;
				}
				catch (SocketException) when (!_oscSocketState)
				{
					break;
				}
				catch (Exception ex)
				{
					SRAnipatch.Warn($"SRAnipatch OSC receive error: {ex.Message}");
					continue;
				}

				try
				{
					var bytes = new ArraySegment<byte>(result.Buffer, 0, result.Buffer.Length);
					var message = new OscMessageRaw(bytes);
					ProcessOscMessage(message);
				}
				catch (Exception ex)
				{
					SRAnipatch.Warn($"Failed to parse OSC packet: {ex.Message}");
				}
			}
		}

		private static void ProcessOscMessage(OscMessageRaw message)
		{
			if (message.Address != "/sranipatch/parameters")
			{
				return;
			}

			if (message.Count != ExpressionCount)
			{
				SRAnipatch.Warn($"Expected {ExpressionCount} args for {message.Address}, got {message.Count}");
				return;
			}

			Span<float> pending = stackalloc float[ExpressionCount];

			for (int i = 0; i < ExpressionCount; i++)
			{
				var arg = message[i];
				float value;

				switch (arg.Type)
				{
					case OscToken.Float:
						value = message.ReadFloat(ref arg);
						break;
					case OscToken.Int:
						value = message.ReadInt(ref arg);
						break;
					case OscToken.Bool:
						value = message.ReadBool(ref arg) ? 1f : 0f;
						break;
					default:
						SRAnipatch.Warn($"Unknown OSC type at {(SRAnipatchExpression)i}: {arg.Type}");
						return;
				}

				if (!float.IsFinite(value))
				{
					SRAnipatch.Warn($"Non-finite value at {(SRAnipatchExpression)i}: {value}");
					return;
				}

				pending[i] = value;
			}

			lock (_expressionLock)
			{
				pending.CopyTo(_expressionData);
				_lastPacketTimestamp = Stopwatch.GetTimestamp();
				_hasReceivedPacket = true;
			}
		}
	}
}