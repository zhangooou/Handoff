using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading;

namespace LanHandoff
{
    // Only the tail can be merged. Once dequeued, a packet belongs to the writer.
    internal sealed class PacketQueue
    {
        private readonly Queue<InputPacket> _items = new Queue<InputPacket>();
        private readonly Queue<InputPacket> _bulk=new Queue<InputPacket>();
        private int _burst;
        private InputPacket _tailMove;
        private bool _closed;

        public void Add(InputPacket packet)
        {
            lock (_items)
            {
                if (_closed) return;
                // Keep transfer order intact. A sustained input burst still yields to one block.
                if((packet.Type>=WireMessage.Offer && packet.Type<=WireMessage.Receipt) ||
                    (packet.Type>=WireMessage.Bundle && packet.Type<=WireMessage.CancelFile))
                {
                    _bulk.Enqueue(packet);
                    Monitor.Pulse(_items);
                    return;
                }
                if (packet.Type == WireMessage.MouseMove && _tailMove != null)
                {
                    _tailMove.A += packet.A;
                    _tailMove.B += packet.B;
                    return;
                }
                _tailMove = packet.Type == WireMessage.MouseMove ? packet : null;
                _items.Enqueue(packet);
                Monitor.Pulse(_items);
            }
        }

        public InputPacket Take(int waitMs)
        {
            lock (_items)
            {
                if (!_closed && _items.Count==0 && _bulk.Count==0) Monitor.Wait(_items,waitMs);
                if(_bulk.Count!=0 && (_items.Count==0 || _burst>=16))
                {
                    _burst=0;
                    return _bulk.Dequeue();
                }
                _burst=_bulk.Count==0?0:_burst+1;
                if (_items.Count == 0) return null;
                InputPacket packet = _items.Dequeue();
                if (_items.Count == 0) _tailMove = null;
                return packet;
            }
        }

        public void Close()
        {
            lock (_items)
            {
                _closed = true;
                _items.Clear();
                _bulk.Clear();
                _tailMove = null;
                Monitor.PulseAll(_items);
            }
        }
    }

    internal sealed class PairingWindow
    {
        private readonly Stopwatch _age = Stopwatch.StartNew();
        private readonly string _code;
        private int _remaining = 5;
        public const int LifetimeSeconds = 300;

        public PairingWindow()
        {
            byte[] bytes = new byte[4];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
                rng.GetBytes(bytes);
            _code = (BitConverter.ToUInt32(bytes, 0) % 1000000).ToString("D6", CultureInfo.InvariantCulture);
        }

        public bool IsOpen(long elapsedSeconds)
        {
            return _remaining > 0 && elapsedSeconds < LifetimeSeconds;
        }

        public string Code { get { return IsOpen(_age.ElapsedMilliseconds / 1000) ? _code : null; } }

        // Serialized with claiming the connection in TargetServer.
        public bool Accept(string supplied)
        {
            if (Code == null || !ValidCode(supplied)) return false;
            int diff = 0;
            for (int i = 0; i < 6; i++) diff |= _code[i] ^ supplied[i];
            _remaining = diff == 0 ? 0 : _remaining - 1;
            return diff == 0;
        }

        public static bool ValidCode(string code)
        {
            if (code == null || code.Length != 6) return false;
            foreach (char ch in code) if (ch < '0' || ch > '9') return false;
            return true;
        }

        public static string Fingerprint(X509Certificate cert)
        {
            // 128 bits of SHA-256, grouped for comparison on the two displays.
            using (SHA256 sha = SHA256.Create())
            {
                string hex = BitConverter.ToString(sha.ComputeHash(cert.GetRawCertData()), 0, 16).Replace("-", "");
                string[] groups = new string[8];
                for (int i = 0; i < groups.Length; i++) groups[i] = hex.Substring(i * 4, 4);
                return string.Join(" ", groups);
            }
        }
    }

    internal static class ScreenEdge
    {
        public static int Local(PeerPlacement placement)
        {
            if (placement == PeerPlacement.Right) return 1;
            if (placement == PeerPlacement.Left) return 0;
            return placement == PeerPlacement.Above ? 2 : 3;
        }

        public static int Position(Rectangle area, int edge, Point cursor)
        {
            int offset = edge < 2 ? cursor.Y - area.Top : cursor.X - area.Left;
            int range = Math.Max(1, (edge < 2 ? area.Height : area.Width) - 1);
            return (int)Math.Round(Math.Min(range, Math.Max(0, offset)) * 65535.0 / range);
        }

        public static Point Entry(Rectangle area, int edge, int position)
        {
            if (edge < 0 || edge > 3 || position < 0 || position > 65535)
                throw new InvalidDataException("Недопустимая позиция перехода.");
            int x = area.Left + (int)Math.Round((area.Width - 1) * position / 65535.0);
            int y = area.Top + (int)Math.Round((area.Height - 1) * position / 65535.0);
            if (edge == 0) x = area.Left + 3;
            if (edge == 1) x = area.Right - 4;
            if (edge == 2) y = area.Top + 3;
            if (edge == 3) y = area.Bottom - 4;
            return new Point(x, y);
        }

        public static Point Across(Rectangle area, int edge, Point point)
        {
            if (edge == 0) point.X = area.Left - 1;
            if (edge == 1) point.X = area.Right;
            if (edge == 2) point.Y = area.Top - 1;
            if (edge == 3) point.Y = area.Bottom;
            return point;
        }

        public static bool IsExterior(Rectangle area, int edge, Point point, Rectangle[] monitors)
        {
            Point across = Across(area, edge, point);
            foreach (Rectangle bounds in monitors)
                if (bounds.Contains(across)) return false;
            return true;
        }

        public static Point DesktopEntry(Rectangle area, int edge, int position, Rectangle[] monitors)
        {
            // Follow the same row or column across local monitor seams to an exposed edge.
            Point entry = Entry(area, edge, position);
            for (int i = 0; i < monitors.Length; i++)
            {
                Point across = Across(area, edge, entry);
                int next = Array.FindIndex(monitors, bounds => bounds.Contains(across));
                if (next < 0) break;
                area = monitors[next];
                entry = Entry(area, edge, Position(area, edge, entry));
            }
            return entry;
        }
    }

    internal sealed class ClipboardSession
    {
        private readonly object _gate = new object();
        private readonly Action<bool> _notify;
        private uint _sequence;
        private bool _local, _peer;
        // A new opt-in must never revive an automatic transfer from an earlier one.
        private object _consent;
        public object Consent { get { lock (_gate) return _consent; } }

        public ClipboardSession(Action<bool> notify) { _notify = notify; }
        public bool Enabled { get { lock (_gate) return _local && _peer; } }

        public void SetLocal(bool enabled)
        {
            lock (_gate)
            {
                if (_local == enabled) return;
                _sequence = NativeMethods.GetClipboardSequenceNumber();
                _local = enabled;
                _consent = _local && _peer ? new object() : null;
                _notify(enabled);
            }
        }

        public void SetPeer(bool enabled)
        {
            lock (_gate)
            {
                if (_peer == enabled) return;
                _sequence = NativeMethods.GetClipboardSequenceNumber();
                _peer = enabled;
                _consent = _local && _peer ? new object() : null;
            }
        }

        public bool HasChange(uint sequence)
        {
            lock (_gate) return _local && _peer && sequence != 0 && sequence != _sequence;
        }

        public void MarkHandled(uint sequence) { lock (_gate) _sequence = sequence; }
    }
}
