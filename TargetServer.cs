using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed class TargetServer : IDisposable
    {
        private readonly Action<string, bool> _status;
        private readonly Action<string> _clipboardReceived;
        private readonly object _gate = new object();
        private readonly HashSet<TcpClient> _pending = new HashSet<TcpClient>();
        private readonly HashSet<int> _heldKeys = new HashSet<int>();
        private readonly HashSet<int> _heldButtons = new HashSet<int>();
        private TcpListener _listener;
        private X509Certificate2 _certificate;
        private PairingWindow _pairing;
        private DeviceStore _store;
        public bool TrustedOnly { get; private set; }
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
        private volatile bool _running;
        private int _first, _last, _lastProbe;
        private Rectangle _entryBounds;
        public Action<int, int> Identify;
        private bool _remote;
        public DeviceOptions Access=new DeviceOptions();
        private readonly object _inputLock=new object();
        public void ResetInput()
        {
            lock(_inputLock)
            {
                var current=_channel;
                if(_remote && current!=null) current.Send(new InputPacket {Type=WireMessage.ReturnControl,A=-1});
                ReleaseAllKeys();
            }
        }
        public LinkQuality Metrics { get {var session=_channel;return session==null?null:session.Quality;} }

        public TargetServer(Action<string, bool> status, Action<string> clipboardReceived)
        {
            _status = status;
            _clipboardReceived = clipboardReceived;
        }

        public bool IsRunning { get { return _running; } }
        public string Fingerprint { get; private set; }
        public string PairingCode { get { lock (_gate) return TrustedOnly || _pairing == null ? null : _pairing.Code; } }
        public bool IsClientConnected { get { return Clipboard != null; } }
        public ClipboardSession Clipboard
        {
            get
            {
                SessionChannel session = _channel;
                return session != null && session.IsOpen ? session.Clipboard : null;
            }
        }

        public int Start(int port, bool loopbackOnly = false, DeviceStore store = null)
        {
            _store = store;
            _certificate = store == null ? CertificateFactory.CreateEphemeral() : store.Identity();
            TrustedOnly = store != null && store.HasController;
            Fingerprint = PairingWindow.Fingerprint(_certificate);
            _listener = new TcpListener(loopbackOnly ? IPAddress.Loopback : IPAddress.Any, port);
            _listener.Start(4);
            _pairing = new PairingWindow();
            _running = true;
            new Thread(AcceptLoop) { IsBackground = true, Name = "LanHandoff target" }.Start();
            return ((IPEndPoint)_listener.LocalEndpoint).Port;
        }

        private void AcceptLoop()
        {
            try
            {
                while (_running)
                {
                    TcpClient client = _listener.AcceptTcpClient();
                    lock (_gate)
                    {
                        if (!_running || _pending.Count >= 4 || _channel != null || (!TrustedOnly && _pairing.Code == null))
                        {
                            client.Close();
                            continue;
                        }
                        _pending.Add(client);
                    }
                    Task.Factory.StartNew(delegate { HandleConnection(client); }, CancellationToken.None,
                        TaskCreationOptions.LongRunning, TaskScheduler.Default);
                }
            }
            catch (Exception ex)
            {
                if (_running)
                {
                    Stop();
                    _status("Ошибка приёма. " + ex.Message, true);
                }
            }
        }

        private void HandleConnection(TcpClient client)
        {
            SessionChannel session = null;
            try
            {
                using (client)
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = client.SendTimeout = 60000;
                    using (SslStream ssl = new SslStream(client.GetStream(), false))
                    {
                        ssl.AuthenticateAsServer(_certificate, false, SslProtocols.Tls12, false);
                        BinaryReader reader = new BinaryReader(ssl, Encoding.UTF8, true);
                        BinaryWriter writer = new BinaryWriter(ssl, Encoding.UTF8, true);
                        WireMessage mode = (WireMessage)reader.ReadByte();
                        bool compatible = mode == WireMessage.Pair || mode == WireMessage.Resume;
                        bool resume = mode == WireMessage.Resume;
                        string code = null;
                        bool remember = false;
                        byte[] proof = null, nonce = null, issued = null;
                        if (resume)
                        {
                            nonce = DeviceStore.RandomBytes();
                            writer.Write(nonce);
                            writer.Flush();
                            proof = reader.ReadBytes(32);
                        }
                        else if (compatible)
                        {
                            code = Encoding.ASCII.GetString(reader.ReadBytes(6));
                            remember = reader.ReadBoolean();
                        }
                        lock (_gate)
                        {
                            if (_running && _channel == null && compatible &&
                                (resume ? TrustedOnly && _store.Verify(nonce, proof) : !TrustedOnly && _pairing.Accept(code)))
                            {
                                if (!resume && remember && _store != null)
                                {
                                    issued = _store.Issue();
                                    TrustedOnly = true;
                                }
                                session = new SessionChannel(client,Access,TrustedOnly);
                                _channel = session;
                            }
                        }
                        writer.Write((byte)WireMessage.AuthResult);
                        writer.Write(session != null);
                        if (session != null)
                        {
                            writer.Write(issued != null);
                            if (issued != null) writer.Write(issued);
                            Placement.SendDisplays(writer);
                        }
                        writer.Flush();
                        if (session == null)
                        {
                            if (_running && _channel == null)
                                _status(compatible ? "Код неверен или устарел." : "Обновите оба ПК до одной версии.", true);
                            return;
                        }
                        _status("Подключено. Ожидание перехода курсора.", false);
                        session.Run(reader, writer, ReceivePacket);
                    }
                }
            }
            catch (Exception ex)
            {
                if (_running && (_channel == null || session != null))
                    _status(session == null ? "Сопряжение прервано. " + ex.Message : "Основной ПК отключился.", true);
            }
            finally
            {
                if (session != null)
                {
                    session.Dispose();
                    ResetInput();
                }
                lock (_gate)
                {
                    _pending.Remove(client);
                    if (session != null && session == _channel)
                    {
                        _channel = null;
                        if (_running) _pairing = new PairingWindow();
                    }
                }
            }
        }

        private void ReceivePacket(WireMessage type, BinaryReader reader)
        {
            switch (type)
            {
                case WireMessage.Identify:
                    int display = reader.ReadInt32(), number = reader.ReadInt32();
                    if (Identify != null && number >= 2 && number <= 5) Identify(display, number);
                    break;
                case WireMessage.SetReturnEdge:
                    int edge = reader.ReadInt32();
                    int position = reader.ReadInt32();
                    int target = reader.ReadInt32();
                    _first = reader.ReadInt32();
                    _last = reader.ReadInt32();
                    if (_first < 0 || _last > 65535 || _last < _first)
                        throw new InvalidDataException("Неверная область перехода.");
                    Rectangle[] monitors = Placement.Monitors();
                    _entryBounds = monitors[Placement.Index(target, monitors.Length)];
                    Point entry = ScreenEdge.Entry(_entryBounds, edge, position);
                    _lastProbe = Environment.TickCount-50;
                    lock(_inputLock)
                    {
                        _remote = true;
                        if(Access.Mouse) NativeMethods.SetCursorPos(entry.X, entry.Y);
                    }
                    break;
                case WireMessage.MouseMove:
                    int dx = reader.ReadInt32(), dy = reader.ReadInt32();
                    lock(_inputLock) if (_remote && Access.Mouse) ApplyMouseMove(dx, dy);
                    break;
                case WireMessage.MouseButton:
                    int button = reader.ReadInt32();
                    bool pressed = reader.ReadBoolean();
                    lock(_inputLock) if (_remote && Access.Mouse && button >= 1 && button <= 3)
                    {
                        if (pressed) _heldButtons.Add(button); else _heldButtons.Remove(button);
                        ApplyMouseButton(button, pressed);
                    }
                    break;
                case WireMessage.Key:
                    int key = reader.ReadInt32();
                    bool down = reader.ReadBoolean();
                    lock(_inputLock) if (_remote && Access.Keyboard && key > 0 && key < 255)
                    {
                        if (down) _heldKeys.Add(key); else _heldKeys.Remove(key);
                        ApplyKey(key, down);
                    }
                    break;
                case WireMessage.MouseWheel:
                    int delta = reader.ReadInt32();
                    lock(_inputLock) if (_remote && Access.Mouse) ApplyMouseWheel(delta);
                    break;
                case WireMessage.ReleaseAll:
                    lock(_inputLock) ReleaseAllKeys();
                    break;
                case WireMessage.ClipboardText:
                    string text=WireProtocol.ReadClipboardText(reader);
                    if(Access.Clipboard) _clipboardReceived(text);
                    break;
                default:
                    throw new InvalidDataException("Неизвестное сетевое сообщение.");
            }
        }

        private void ApplyMouseMove(int dx, int dy)
        {
            NativeMethods.POINT point;
            if (!NativeMethods.GetCursorPos(out point)) return;
            Point cursor = new Point(point.X, point.Y);
            Rectangle area = Screen.FromPoint(cursor).Bounds;
            int x = point.X + dx, y = point.Y + dy;
            int edge=dx<0 && x<=area.Left?0:dx>0 && x>=area.Right-1?1:dy<0 && y<=area.Top?2:dy>0 && y>=area.Bottom-1?3:-1;
            if(edge>=0 && area==_entryBounds && unchecked(Environment.TickCount-_lastProbe)>=25 &&
                ScreenEdge.IsExterior(area,edge,cursor,Placement.Monitors()))
            {
                _lastProbe=Environment.TickCount;
                _channel.Send(new InputPacket { Type=WireMessage.ReturnControl,
                    A=(edge<<16)|ScreenEdge.Position(area,edge,new Point(x,y)) });
            }
            Rectangle desktop = SystemInformation.VirtualScreen;
            NativeMethods.SetCursorPos(Math.Max(desktop.Left, Math.Min(desktop.Right - 1, x)),
                                       Math.Max(desktop.Top, Math.Min(desktop.Bottom - 1, y)));
        }

        private void ApplyMouseButton(int button, bool down)
        {
            uint flag = 0;
            if (button == 1) flag = down ? NativeMethods.MOUSEEVENTF_LEFTDOWN : NativeMethods.MOUSEEVENTF_LEFTUP;
            if (button == 2) flag = down ? NativeMethods.MOUSEEVENTF_RIGHTDOWN : NativeMethods.MOUSEEVENTF_RIGHTUP;
            if (button == 3) flag = down ? NativeMethods.MOUSEEVENTF_MIDDLEDOWN : NativeMethods.MOUSEEVENTF_MIDDLEUP;
            if (flag == 0) return;
            NativeMethods.INPUT input = NativeMethods.NewMouseInput(flag, 0);
            NativeMethods.SendInput(1, new NativeMethods.INPUT[] { input }, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private void ApplyMouseWheel(int delta)
        {
            NativeMethods.INPUT input = NativeMethods.NewMouseInput(NativeMethods.MOUSEEVENTF_WHEEL, delta);
            NativeMethods.SendInput(1, new NativeMethods.INPUT[] { input }, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private void ApplyKey(int virtualKey, bool down)
        {
            NativeMethods.INPUT input = NativeMethods.NewKeyboardInput((ushort)virtualKey, down);
            NativeMethods.SendInput(1, new NativeMethods.INPUT[] { input }, Marshal.SizeOf(typeof(NativeMethods.INPUT)));
        }

        private void ReleaseAllKeys()
        {
            _remote = false;
            foreach (int key in _heldKeys) ApplyKey(key, false);
            foreach (int button in _heldButtons) ApplyMouseButton(button, false);
            _heldKeys.Clear();
            _heldButtons.Clear();
        }

        public void SendClipboardText(string text, ClipboardSession source)
        {
            SessionChannel session = _channel;
            if (session != null && session.Clipboard == source) session.Send(new InputPacket { Type = WireMessage.ClipboardText, Text = text });
        }

        public void Stop()
        {
            lock (_gate)
            {
                _running = false;
                if (_listener != null) _listener.Stop();
                if (_channel != null) _channel.Dispose();
                foreach (TcpClient client in _pending) client.Close();
                if (_certificate != null) _certificate.Dispose();
                _pairing = null;
            }
        }

        public void Dispose() { Stop(); }
    }
}
