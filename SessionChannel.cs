using System;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace LanHandoff
{
    // One writer per TLS stream. Even on the receiving PC the UI never waits for a network write.
    internal sealed class SessionChannel : IDisposable
    {
        public const int HeartbeatMs = 1000;
        public const int TimeoutMs = 5000;
        private readonly PacketQueue _queue = new PacketQueue();
        private readonly TcpClient _client;
        private int _closed;
        public readonly ClipboardSession Clipboard;

        public SessionChannel(TcpClient client)
        {
            _client = client;
            _client.ReceiveTimeout = _client.SendTimeout = TimeoutMs;
            Clipboard = new ClipboardSession(enabled =>
                Send(new InputPacket { Type = WireMessage.ClipboardEnabled, Down = enabled }));
        }

        public bool IsOpen { get { return Volatile.Read(ref _closed) == 0; } }
        public void Send(InputPacket packet) { _queue.Add(packet); }

        public void Run(BinaryReader reader, BinaryWriter writer, Action<WireMessage, BinaryReader> receive)
        {
            Task sender = Task.Run(delegate { WriteLoop(writer); });
            try
            {
                while (IsOpen)
                {
                    WireMessage type = (WireMessage)reader.ReadByte();
                    if (type == WireMessage.ClipboardEnabled) Clipboard.SetPeer(reader.ReadBoolean());
                    else if (type != WireMessage.Ping) receive(type, reader);
                }
            }
            finally
            {
                Dispose();
                sender.GetAwaiter().GetResult();
            }
        }

        private void WriteLoop(BinaryWriter writer)
        {
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                while (IsOpen)
                {
                    if (clock.ElapsedMilliseconds >= HeartbeatMs)
                    {
                        writer.Write((byte)WireMessage.Ping);
                        writer.Flush();
                        clock.Restart();
                    }
                    InputPacket packet = _queue.Take(Math.Max(0, HeartbeatMs - (int)clock.ElapsedMilliseconds));
                    if (packet == null) continue;
                    if (packet.Type == WireMessage.ClipboardText && !Clipboard.Enabled) continue;
                    WritePacket(writer, packet);
                }
            }
            finally { Dispose(); }
        }

        internal static void WritePacket(BinaryWriter writer, InputPacket packet)
        {
            writer.Write((byte)packet.Type);
            switch (packet.Type)
            {
                case WireMessage.MouseMove:
                case WireMessage.SetReturnEdge:
                    writer.Write(packet.A);
                    writer.Write(packet.B);
                    break;
                case WireMessage.MouseButton:
                case WireMessage.Key:
                    writer.Write(packet.A);
                    writer.Write(packet.Down);
                    break;
                case WireMessage.MouseWheel:
                case WireMessage.ReturnControl:
                    writer.Write(packet.A);
                    break;
                case WireMessage.ClipboardEnabled:
                    writer.Write(packet.Down);
                    break;
                case WireMessage.ClipboardText:
                    WireProtocol.WriteClipboardText(writer, packet.Text);
                    break;
                case WireMessage.ReleaseAll:
                    break;
                default:
                    throw new InvalidDataException("Неизвестное исходящее сообщение.");
            }
            writer.Flush();
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _queue.Close();
            _client.Close();
        }
    }
}
