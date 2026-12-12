using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LanHandoff
{
    // Only an optional address hint. The discovery packet does not establish trust.
    internal sealed class LocalDiscovery : IDisposable
    {
        private const int Port = 24801;
        private const string Prefix = "LanHandoff/3 ";
        private readonly Timer _timer;
        public LocalDiscovery(IPAddress address, int port, string pin)
        {
            if (!Private(address)) return;
            byte[] message = Encoding.ASCII.GetBytes(Prefix + port + "|" + pin);
            _timer = new Timer(delegate
            {
                try
                {
                    using (UdpClient udp = new UdpClient(new IPEndPoint(address, 0)))
                    {
                        udp.EnableBroadcast = true;
                        udp.Ttl = 1;
                        udp.Send(message, message.Length, new IPEndPoint(IPAddress.Broadcast, Port));
                    }
                }
                catch (SocketException) { /* Manual address entry remains available. */ }
            }, null, 0, 1000);
        }

        private static bool Private(IPAddress ip)
        {
            byte[] b = ip.GetAddressBytes();
            return b.Length == 4 && (b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) ||
                (b[0] == 192 && b[1] == 168));
        }

        internal static Device Parse(IPAddress address, byte[] data)
        {
            if (!Private(address) || data.Length > Prefix.Length + 45) return null;
            string text = Encoding.ASCII.GetString(data);
            string[] fields=text.Split('|');
            if(fields.Length>2 || (fields.Length==2 && !System.Text.RegularExpressions.Regex.IsMatch(fields[1],@"\A[0-9A-F]{4}( [0-9A-F]{4}){7}\z"))) return null;
            text=fields[0];
            int port;
            if (!text.StartsWith(Prefix, StringComparison.Ordinal) ||
                !int.TryParse(text.Substring(Prefix.Length), out port) || port < 1024 || port > 65535) return null;
            return new Device { Host = address.ToString(), Port = port, Pin=fields.Length==2?fields[1]:null };
        }

        public static Task<List<Device>> Find()
        {
            return Task.Run(delegate
            {
                List<Device> found = new List<Device>();
                using (UdpClient listener = new UdpClient(Port))
                {
                    listener.Client.ReceiveTimeout = 350;
                    Stopwatch clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 2400 && found.Count < 16)
                    {
                        IPEndPoint from = new IPEndPoint(IPAddress.Any, 0);
                        try
                        {
                            byte[] bytes = listener.Receive(ref from);
                            Device d = Parse(from.Address, bytes);
                            if (d != null && !found.Exists(x => x.Host == d.Host && x.Port == d.Port)) found.Add(d);
                        }
                        catch (SocketException ex) { if (ex.SocketErrorCode != SocketError.TimedOut) throw; }
                    }
                }
                return found;
            });
        }
        public void Dispose() { if (_timer != null) _timer.Dispose(); }
    }
}
