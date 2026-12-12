using System;
using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LanHandoff
{
    internal sealed class ControllerClient : IDisposable
    {
        public DeviceOptions Access=new DeviceOptions();
        public LinkQuality Metrics { get { var session=_channel; return session==null?null:session.Quality; } }
        private readonly Action<int> _returnControl;
        private readonly Action<string> _clipboardReceived;
        private readonly Action<string> _disconnected;
        private readonly TcpClient _client = new TcpClient();
        private volatile SessionChannel _channel;
        public string Quality
        {
            get
            {
                SessionChannel current = _channel;
                return current == null ? "" : current.Quality.Describe(System.Diagnostics.Stopwatch.GetTimestamp());
            }
        }
        public Transfers Transfers
        {
            get
            {
                SessionChannel channel = _channel;
                return channel != null && channel.IsOpen ? channel.Transfers : null;
            }
        }
        private int _disposed;

        public ControllerClient(Action<int> returnControl, Action<string> clipboardReceived, Action<string> disconnected)
        {
            _returnControl = returnControl;
            _clipboardReceived = clipboardReceived;
            _disconnected = disconnected;
        }

        public bool IsConnected
        {
            get { return _channel != null && _channel.IsOpen && Volatile.Read(ref _disposed) == 0; }
        }

        public ClipboardSession Clipboard { get { return IsConnected ? _channel.Clipboard : null; } }

        public System.Drawing.Size[] Displays { get; private set; }
        public Device Paired { get; private set; }

        public Task ConnectAsync(string host, int port, string pairingCode, Func<string, bool> verify,
            bool remember = false, Device saved = null)
        {
            return Task.Run(delegate
            {
                SslStream ssl = null;
                bool confirmed = false;
                string fingerprint = null;
                try
                {
                    if (saved == null && !PairingWindow.ValidCode(pairingCode)) throw new ArgumentException("Введите шесть цифр.");
                    _client.NoDelay = true;
                    _client.ReceiveTimeout = _client.SendTimeout = 10000;
                    Task connect = _client.ConnectAsync(host, port);
                    if (Task.WhenAny(connect, Task.Delay(10000)).GetAwaiter().GetResult() != connect)
                        throw new TimeoutException("Время подключения истекло.");
                    connect.GetAwaiter().GetResult();

                    ssl = new SslStream(_client.GetStream(), false, delegate(object sender,
                        System.Security.Cryptography.X509Certificates.X509Certificate cert,
                        System.Security.Cryptography.X509Certificates.X509Chain chain, SslPolicyErrors errors)
                    {
                        fingerprint = cert == null ? null : PairingWindow.Fingerprint(cert);
                        confirmed = fingerprint != null && (saved != null ? fingerprint == saved.Pin : verify(fingerprint));
                        return confirmed;
                    });
                    ssl.AuthenticateAsClient("LanHandoff", null, SslProtocols.Tls12, false);
                    if (!confirmed) throw new AuthenticationException("Отпечаток не подтверждён.");
                    BinaryReader reader = new BinaryReader(ssl, Encoding.UTF8, true);
                    BinaryWriter writer = new BinaryWriter(ssl, Encoding.UTF8, true);
                    if (saved == null)
                    {
                        writer.Write((byte)WireMessage.Pair);
                        writer.Write(Encoding.ASCII.GetBytes(pairingCode));
                        writer.Write(remember);
                    }
                    else
                    {
                        writer.Write((byte)WireMessage.Resume);
                        writer.Flush();
                        writer.Write(DeviceStore.Proof(saved.Secret, reader.ReadBytes(32)));
                    }
                    writer.Flush();
                    if ((WireMessage)reader.ReadByte() != WireMessage.AuthResult || !reader.ReadBoolean())
                        throw new UnauthorizedAccessException("Код неверен, устарел или ПК занят. Проверьте версию на обоих ПК.");
                    if (reader.ReadBoolean())
                    {
                        byte[] secret = reader.ReadBytes(32);
                        if (!remember || saved != null || secret.Length != 32) throw new InvalidDataException();
                        Paired = new Device { Host = host, Port = port, Pin = fingerprint, Secret = secret };
                    }
                    Displays = Placement.ReadDisplays(reader);
                    if(saved!=null) Access=saved.Options;
                    else if(Paired!=null) Access=Paired.Options;
                    _channel = new SessionChannel(_client,Access,saved!=null || Paired!=null);
                    Task.Factory.StartNew(delegate { Receive(ssl, reader, writer); }, CancellationToken.None,
                        TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
                catch
                {
                    Dispose();
                    if (ssl != null) ssl.Dispose();
                    throw;
                }
            });
        }

        private void Receive(SslStream ssl, BinaryReader reader, BinaryWriter writer)
        {
            string reason = "Соединение закрыто.";
            try
            {
                using (ssl) _channel.Run(reader, writer, ReceivePacket);
            }
            catch (Exception ex)
            {
                reason = "Связь потеряна. " + ex.Message;
            }
            finally
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0) _disconnected(reason);
            }
        }

        private void ReceivePacket(WireMessage type, BinaryReader reader)
        {
            if (type == WireMessage.ReturnControl)
            {
                int position = reader.ReadInt32();
                if (position < -1 || position > 262143) throw new InvalidDataException("Ошибка координаты.");
                _returnControl(position);
            }
            else if (type == WireMessage.ClipboardText)
                _clipboardReceived(WireProtocol.ReadClipboardText(reader));
            else throw new InvalidDataException("Неизвестное сетевое сообщение.");
        }

        public void Enqueue(InputPacket packet)
        {
            if(packet.Type==WireMessage.Key && !Access.Keyboard) return;
            if((packet.Type==WireMessage.MouseMove || packet.Type==WireMessage.MouseButton || packet.Type==WireMessage.MouseWheel) && !Access.Mouse) return;
            if (IsConnected) _channel.Send(packet);
        }

        public void SendClipboardText(string text)
        {
            Enqueue(new InputPacket { Type = WireMessage.ClipboardText, Text = text });
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            if (_channel != null) _channel.Dispose();
            else _client.Close();
        }
    }
}
