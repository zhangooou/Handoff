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
        public readonly LinkQuality Quality = new LinkQuality();
        public readonly ClipboardSession Clipboard;
        public readonly Transfers Transfers;

        private readonly DeviceOptions _access;
        public SessionChannel(TcpClient client,DeviceOptions options=null,bool trusted=false)
        {
            _access=options??new DeviceOptions();
            Transfers = new Transfers(Send);
            Transfers.Access=_access;
            if(trusted) Transfers.Files.Checkpoints=_access.Resume;
            Transfers.Files.Allowed=()=>_access.Files;
            _client = client;
            _client.ReceiveTimeout = _client.SendTimeout = TimeoutMs;
            Clipboard = new ClipboardSession(enabled =>
                Send(new InputPacket { Type = WireMessage.ClipboardEnabled, Down = enabled }));
            Transfers.Clipboard = Clipboard;
        }

        public bool IsOpen { get { return Volatile.Read(ref _closed) == 0; } }
        public void Send(InputPacket packet)
        {
            if (packet.Type == WireMessage.ClipboardText)
            {
                packet.Consent = Clipboard.Consent;
                if (packet.Consent == null || !_access.Clipboard) return;
            }
            _queue.Add(packet);
        }

        public void Run(BinaryReader reader, BinaryWriter writer, Action<WireMessage, BinaryReader> receive)
        {
            Task sender = Task.Factory.StartNew(delegate { WriteLoop(writer); }, CancellationToken.None,
                        TaskCreationOptions.LongRunning, TaskScheduler.Default);
            try
            {
                while (IsOpen)
                {
                    WireMessage type = (WireMessage)reader.ReadByte();
                    if (type == WireMessage.ClipboardEnabled) Clipboard.SetPeer(reader.ReadBoolean());
                    else if(type==WireMessage.DropPoint)
                    {
                        int x=reader.ReadUInt16(),y=reader.ReadUInt16(),display=reader.ReadInt32();
                        var pipe=Transfers.Files;
                        if(pipe.Marker!=null && pipe.Allowed()) pipe.Marker(x,y,display);
                    }
                    else if(type>=WireMessage.Bundle && type<=WireMessage.CancelFile) Transfers.Files.Read(type,reader);
                    else if (type >= WireMessage.Offer && type <= WireMessage.Receipt) Transfers.Read(type, reader);
                    else if (type == WireMessage.Ping) Send(new InputPacket { Type = WireMessage.Pong, Stamp = reader.ReadInt64() });
                    else if (type == WireMessage.Pong) Quality.Record(reader.ReadInt64(), Stopwatch.GetTimestamp());
                    else receive(type, reader);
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
            // Batch the fields of each packet into one TLS write, without a delay timer.
            var frame=new MemoryStream(65568);
            var buffer=new BinaryWriter(frame);
            Stopwatch clock = Stopwatch.StartNew();
            try
            {
                while (IsOpen)
                {
                    if (clock.ElapsedMilliseconds >= HeartbeatMs)
                    {
                        writer.Write((byte)WireMessage.Ping);
                        writer.Write(Stopwatch.GetTimestamp());
                        writer.Flush();
                        clock.Restart();
                    }
                    InputPacket packet = _queue.Take(Math.Max(0, HeartbeatMs - (int)clock.ElapsedMilliseconds));
                    if (packet == null) continue;
                    if (packet.Type == WireMessage.ClipboardText && (packet.Consent != Clipboard.Consent || !_access.Clipboard)) continue;
                    if (packet.Type == WireMessage.Block && !Transfers.Permitted(packet.Attachment)) packet.B = -1;
                    if (packet.Type == WireMessage.FileBytes && !_access.Files) continue;
                    frame.SetLength(0);
                    WritePacket(buffer,packet);
                    writer.Write(frame.GetBuffer(),0,(int)frame.Length);
                    writer.Flush();
                    if (packet.Type == WireMessage.Block && packet.B >= 0) Transfers.AfterBlock();
                }
            }
            finally { buffer.Dispose(); Dispose(); }
        }

        internal static void WritePacket(BinaryWriter writer, InputPacket packet)
        {
            writer.Write((byte)packet.Type);
            switch (packet.Type)
            {
                case WireMessage.DropPoint:
                    writer.Write((ushort)packet.A); writer.Write((ushort)packet.B); writer.Write(packet.Display);
                    break;
                case WireMessage.Bundle:
                case WireMessage.PullFile:
                case WireMessage.FileBytes:
                case WireMessage.CancelFile:
                case WireMessage.FileDone:
                    writer.Write(packet.Job.Id.ToByteArray());
                    if(packet.Type==WireMessage.Bundle) packet.Job.Write(writer);
                    if(packet.Type==WireMessage.PullFile) writer.Write(packet.Stamp);
                    if(packet.Type==WireMessage.FileBytes) { writer.Write(packet.Bytes.Length); writer.Write(packet.Bytes); }
                    break;
                case WireMessage.Pong:
                    writer.Write(packet.Stamp);
                    break;
                case WireMessage.SetReturnEdge:
                    writer.Write(packet.A);
                    writer.Write(packet.B);
                    writer.Write(packet.Display);
                    writer.Write(packet.First);
                    writer.Write(packet.Last);
                    break;
                case WireMessage.Identify:
                    writer.Write(packet.A);
                    writer.Write(packet.B);
                    break;
                case WireMessage.MouseMove:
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
                case WireMessage.Offer:
                    Transfers.WriteHeader(writer, packet.Attachment);
                    break;
                case WireMessage.Block:
                    writer.Write(packet.B);
                    if (packet.B >= 0) writer.Write(packet.Attachment.Data, packet.A, packet.B);
                    break;
                case WireMessage.Receipt:
                case WireMessage.Decision:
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
            Transfers.Files.Close();
            _client.Close();
        }
    }
}
