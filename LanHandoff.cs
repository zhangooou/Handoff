using System;
using System.Collections.Concurrent;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LanHandoff
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args != null && args.Length == 1 &&
                (args[0] == "--self-test-control-channel" || args[0] == "--self-test-dual-channel"))
            {
                Environment.ExitCode = ControlChannelSelfTest.Run() ? 0 : 1;
                return;
            }
            bool firstInstance;
            using (Mutex instanceMutex = new Mutex(true, "Local\\LanHandoff.App.v1", out firstInstance))
            {
                if (!firstInstance)
                {
                    IntPtr existing = NativeMethods.FindWindow(null, "LanHandoff");
                    if (existing != IntPtr.Zero)
                    {
                        NativeMethods.ShowWindow(existing, NativeMethods.SW_RESTORE);
                        NativeMethods.SetForegroundWindow(existing);
                    }
                    return;
                }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm(false));
            }
        }
    }

    internal enum WireMessage : byte
    {
        Auth = 1,
        AuthResult = 2,
        MouseMove = 3,
        MouseButton = 4,
        MouseWheel = 5,
        Key = 6,
        ReturnControl = 7,
        ReleaseAll = 8,
        Ping = 9,
        SetReturnEdge = 10,
        ClipboardText = 11
    }

    internal enum PeerPlacement
    {
        Right = 0,
        Left = 1,
        Above = 2,
        Below = 3
    }

    internal sealed class InputPacket
    {
        public WireMessage Type;
        public int A;
        public int B;
        public bool Down;
        public string Text;
    }

    internal static class WireProtocol
    {
        public const int MaxClipboardBytes = 512 * 1024;

        public static void WriteClipboardText(BinaryWriter writer, string text)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(text ?? string.Empty);
            if (bytes.Length > MaxClipboardBytes)
                throw new InvalidDataException("Текст в буфере обмена превышает 512 КБ.");
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }

        public static string ReadClipboardText(BinaryReader reader)
        {
            int length = reader.ReadInt32();
            if (length < 0 || length > MaxClipboardBytes)
                throw new InvalidDataException("Недопустимый размер буфера обмена.");
            byte[] bytes = reader.ReadBytes(length);
            if (bytes.Length != length) throw new EndOfStreamException();
            return new UTF8Encoding(false, true).GetString(bytes);
        }

    }

    internal static class CertificateFactory
    {
        public static X509Certificate2 CreateEphemeral()
        {
            using (RSA rsa = RSA.Create(2048))
            {
                CertificateRequest request = new CertificateRequest(
                    "CN=LanHandoff Local Session",
                    rsa,
                    HashAlgorithmName.SHA256,
                    RSASignaturePadding.Pkcs1);
                request.CertificateExtensions.Add(
                    new X509BasicConstraintsExtension(false, false, 0, false));
                request.CertificateExtensions.Add(
                    new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, false));
                DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(-5);
                DateTimeOffset end = start.AddDays(30);
                using (X509Certificate2 generated = request.CreateSelfSigned(start, end))
                {
                    return new X509Certificate2(
                        generated.Export(X509ContentType.Pfx),
                        (string)null,
                        X509KeyStorageFlags.Exportable | X509KeyStorageFlags.UserKeySet);
                }
            }
        }
    }

    internal static class ControlChannelSelfTest
    {
        public static bool Run()
        {
            TargetServer server = null;
            ControllerClient controller = null;
            ManualResetEventSlim targetControlReceived = new ManualResetEventSlim(false);
            ManualResetEventSlim controllerControlReceived = new ManualResetEventSlim(false);
            try
            {
                int port;
                TcpListener probe = new TcpListener(IPAddress.Loopback, 0);
                probe.Start();
                try { port = ((IPEndPoint)probe.LocalEndpoint).Port; }
                finally { probe.Stop(); }

                server = new TargetServer(
                    delegate { },
                    delegate(string text) { if (text == "control-to-target") targetControlReceived.Set(); });
                server.Start(port);

                controller = new ControllerClient(
                    delegate { },
                    delegate { },
                    delegate(string text) { if (text == "control-to-controller") controllerControlReceived.Set(); });
                Task connect = controller.ConnectAsync("127.0.0.1", port, server.PairingCode);
                if (!connect.Wait(10000)) throw new TimeoutException("Connection timed out.");
                if (connect.IsFaulted) throw connect.Exception;

                controller.SendClipboardText("control-to-target");
                if (!targetControlReceived.Wait(3000))
                    throw new TimeoutException("Controller-to-target clipboard timed out.");
                if (!controller.IsConnected || !server.IsClientConnected)
                    throw new InvalidOperationException("Connection closed after controller-to-target clipboard.");

                server.SendClipboardText("control-to-controller");
                if (!controllerControlReceived.Wait(3000))
                    throw new TimeoutException("Target-to-controller clipboard timed out.");
                return controller.IsConnected && server.IsClientConnected;
            }
            catch (Exception ex)
            {
                try
                {
                    File.WriteAllText(Path.Combine(Path.GetTempPath(), "LanHandoff-control-self-test.log"), ex.ToString());
                }
                catch { }
                return false;
            }
            finally
            {
                if (controller != null) controller.Dispose();
                if (server != null) server.Dispose();
                targetControlReceived.Dispose();
                controllerControlReceived.Dispose();
            }
        }
    }

    internal sealed class TargetServer : IDisposable
    {
        private readonly Action<string, bool> _status;
        private readonly Action<string> _clipboardReceived;
        private readonly object _writeLock = new object();
        private readonly object _connectionLock = new object();
        private TcpListener _listener;
        private TcpClient _controlClient;
        private SslStream _controlSsl;
        private BinaryWriter _controlWriter;
        private CancellationTokenSource _cancel;
        private X509Certificate2 _certificate;
        private Thread _thread;
        private int _returnEdge;
        private volatile bool _clientAuthenticated;

        public string PairingCode { get; private set; }
        public bool IsRunning { get { return _listener != null; } }
        public bool IsClientConnected { get { return _clientAuthenticated; } }

        public TargetServer(Action<string, bool> status, Action<string> clipboardReceived)
        {
            _status = status;
            _clipboardReceived = clipboardReceived;
        }

        public void Start(int port)
        {
            if (IsRunning) return;
            PairingCode = CreatePairingCode();
            _certificate = CertificateFactory.CreateEphemeral();
            _cancel = new CancellationTokenSource();
            _listener = new TcpListener(IPAddress.Any, port);
            _listener.Start(1);
            _thread = new Thread(delegate() { Run(port); });
            _thread.IsBackground = true;
            _thread.Name = "LanHandoff target";
            _thread.Start();
        }

        private void Run(int port)
        {
            Report("Ожидание подключения на порту " + port + ".", false);
            while (_cancel != null && !_cancel.IsCancellationRequested)
            {
                try
                {
                    TcpClient acceptedClient = _listener.AcceptTcpClient();
                    acceptedClient.NoDelay = true;
                    Task.Run(delegate { HandleConnection(acceptedClient); });
                }
                catch (SocketException)
                {
                    if (_cancel != null && !_cancel.IsCancellationRequested)
                        Report("Сетевое соединение прервано.", true);
                }
                catch (Exception ex)
                {
                    if (_cancel != null && !_cancel.IsCancellationRequested)
                        Report("Ошибка приёма: " + ex.Message, true);
                }
            }
        }

        private void HandleConnection(TcpClient client)
        {
            bool controlChannel = false;
            try
            {
                Report("Компьютер найден. Устанавливается защищённое соединение…", false);
                using (client)
                using (NetworkStream network = client.GetStream())
                using (SslStream ssl = new SslStream(network, false))
                {
                    ssl.AuthenticateAsServer(_certificate, false, SslProtocols.Tls12, false);
                    using (BinaryReader reader = new BinaryReader(ssl, Encoding.UTF8, true))
                    using (BinaryWriter writer = new BinaryWriter(ssl, Encoding.UTF8, true))
                    {
                        WireMessage first = (WireMessage)reader.ReadByte();
                        string supplied = first == WireMessage.Auth ? reader.ReadString() : string.Empty;
                        bool accepted = SlowEquals(PairingCode, supplied);
                        lock (_connectionLock)
                        {
                            accepted = accepted && !_clientAuthenticated;
                            if (accepted)
                            {
                                _controlClient = client;
                                _controlSsl = ssl;
                                _controlWriter = writer;
                                _clientAuthenticated = true;
                                controlChannel = true;
                            }
                        }

                        WriteAuthResult(writer, accepted);
                        if (!accepted)
                        {
                            Report("Отклонено: неверный код или лишнее соединение.", true);
                            return;
                        }

                        Report("Подключено. Этот компьютер принимает мышь, клавиатуру и текстовый буфер.", false);
                        ReadInputLoop(reader);
                    }
                }
            }
            catch (AuthenticationException ex)
            {
                if (_cancel != null && !_cancel.IsCancellationRequested)
                    Report("Ошибка TLS: " + ex.Message, true);
            }
            catch (IOException)
            {
                if (_cancel != null && !_cancel.IsCancellationRequested)
                    Report("Основной компьютер отключился.", true);
            }
            catch (Exception ex)
            {
                if (_cancel != null && !_cancel.IsCancellationRequested)
                    Report("Ошибка управления: " + ex.Message, true);
            }
            finally
            {
                if (controlChannel)
                {
                    _clientAuthenticated = false;
                    ReleaseAllKeys();
                    CloseControlChannel(client);
                }
            }
        }

        private void ReadInputLoop(BinaryReader reader)
        {
            while (_cancel != null && !_cancel.IsCancellationRequested)
            {
                WireMessage type = (WireMessage)reader.ReadByte();
                switch (type)
                {
                    case WireMessage.MouseMove:
                        ApplyMouseMove(reader.ReadInt32(), reader.ReadInt32());
                        break;
                    case WireMessage.MouseButton:
                        ApplyMouseButton(reader.ReadInt32(), reader.ReadBoolean());
                        break;
                    case WireMessage.MouseWheel:
                        ApplyMouseWheel(reader.ReadInt32());
                        break;
                    case WireMessage.Key:
                        ApplyKey(reader.ReadInt32(), reader.ReadBoolean());
                        break;
                    case WireMessage.ReleaseAll:
                        ReleaseAllKeys();
                        break;
                    case WireMessage.Ping:
                        break;
                    case WireMessage.SetReturnEdge:
                        _returnEdge = reader.ReadInt32();
                        PrepareRemoteCursor();
                        break;
                    case WireMessage.ClipboardText:
                        string clipboardText = WireProtocol.ReadClipboardText(reader);
                        if (_clipboardReceived != null) _clipboardReceived(clipboardText);
                        break;
                    default:
                        throw new InvalidDataException("Неизвестное сетевое сообщение.");
                }
            }
        }

        private void ApplyMouseMove(int dx, int dy)
        {
            NativeMethods.POINT point;
            NativeMethods.GetCursorPos(out point);
            Rectangle area = SystemInformation.VirtualScreen;
            int nextX = point.X + dx;
            int nextY = point.Y + dy;

            bool shouldReturn =
                (_returnEdge == 0 && dx < 0 && nextX <= area.Left) ||
                (_returnEdge == 1 && dx > 0 && nextX >= area.Right - 1) ||
                (_returnEdge == 2 && dy < 0 && nextY <= area.Top) ||
                (_returnEdge == 3 && dy > 0 && nextY >= area.Bottom - 1);

            if (shouldReturn)
            {
                if (_returnEdge == 0) nextX = area.Left + 1;
                if (_returnEdge == 1) nextX = area.Right - 2;
                if (_returnEdge == 2) nextY = area.Top + 1;
                if (_returnEdge == 3) nextY = area.Bottom - 2;
                NativeMethods.SetCursorPos(
                    Math.Max(area.Left, Math.Min(area.Right - 1, nextX)),
                    Math.Max(area.Top, Math.Min(area.Bottom - 1, nextY)));
                SendReturnControl();
                return;
            }

            nextX = Math.Max(area.Left, Math.Min(area.Right - 1, nextX));
            nextY = Math.Max(area.Top, Math.Min(area.Bottom - 1, nextY));
            NativeMethods.SetCursorPos(nextX, nextY);
        }

        private void PrepareRemoteCursor()
        {
            Rectangle area = SystemInformation.VirtualScreen;
            int x = area.Left + area.Width / 2;
            int y = area.Top + area.Height / 2;
            if (_returnEdge == 0) x = area.Left + 3;
            if (_returnEdge == 1) x = area.Right - 4;
            if (_returnEdge == 2) y = area.Top + 3;
            if (_returnEdge == 3) y = area.Bottom - 4;
            NativeMethods.SetCursorPos(x, y);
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
            NativeMethods.INPUT[] inputs = new NativeMethods.INPUT[256];
            for (int i = 0; i < 256; i++)
                inputs[i] = NativeMethods.NewKeyboardInput((ushort)i, false);
            NativeMethods.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(NativeMethods.INPUT)));

            ApplyMouseButton(1, false);
            ApplyMouseButton(2, false);
            ApplyMouseButton(3, false);
        }

        private static void WriteAuthResult(BinaryWriter writer, bool accepted)
        {
            writer.Write((byte)WireMessage.AuthResult);
            writer.Write(accepted);
            writer.Flush();
        }

        private void SendReturnControl()
        {
            try
            {
                lock (_writeLock)
                {
                    if (_controlWriter == null) return;
                    _controlWriter.Write((byte)WireMessage.ReturnControl);
                    _controlWriter.Flush();
                }
            }
            catch { }
        }

        public void SendClipboardText(string text)
        {
            try
            {
                lock (_writeLock)
                {
                    if (_controlWriter == null || !_clientAuthenticated) return;
                    _controlWriter.Write((byte)WireMessage.ClipboardText);
                    WireProtocol.WriteClipboardText(_controlWriter, text);
                    _controlWriter.Flush();
                }
            }
            catch (Exception ex)
            {
                Report("Не удалось передать буфер обмена: " + ex.Message, true);
            }
        }

        private static string CreatePairingCode()
        {
            byte[] bytes = new byte[4];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create()) rng.GetBytes(bytes);
            uint value = BitConverter.ToUInt32(bytes, 0) % 1000000;
            return value.ToString("D6");
        }

        private static bool SlowEquals(string a, string b)
        {
            byte[] aa = Encoding.UTF8.GetBytes(a ?? string.Empty);
            byte[] bb = Encoding.UTF8.GetBytes(b ?? string.Empty);
            int diff = aa.Length ^ bb.Length;
            int length = Math.Max(aa.Length, bb.Length);
            for (int i = 0; i < length; i++)
            {
                byte av = i < aa.Length ? aa[i] : (byte)0;
                byte bv = i < bb.Length ? bb[i] : (byte)0;
                diff |= av ^ bv;
            }
            return diff == 0;
        }

        private void Report(string message, bool error)
        {
            if (_status != null) _status(message, error);
        }

        private void CloseControlChannel(TcpClient expectedClient)
        {
            TcpClient client = null;
            SslStream ssl = null;
            lock (_connectionLock)
            {
                if (expectedClient != null && !object.ReferenceEquals(_controlClient, expectedClient)) return;
                client = _controlClient;
                ssl = _controlSsl;
                _controlWriter = null;
                _controlSsl = null;
                _controlClient = null;
                _clientAuthenticated = false;
            }
            try { if (ssl != null) ssl.Dispose(); } catch { }
            try { if (client != null) client.Close(); } catch { }
        }

        public void Stop()
        {
            if (_cancel != null) _cancel.Cancel();
            try { if (_listener != null) _listener.Stop(); } catch { }
            CloseControlChannel(null);
            _listener = null;
            if (_certificate != null) _certificate.Dispose();
            _certificate = null;
            Report("Приём остановлен.", false);
        }

        public void Dispose() { Stop(); }
    }

    internal sealed class ControllerClient : IDisposable
    {
        private readonly Action<string, bool> _status;
        private readonly Action _returnControl;
        private readonly Action<string> _clipboardReceived;
        private readonly object _writeLock = new object();
        private readonly BlockingCollection<InputPacket> _queue = new BlockingCollection<InputPacket>();
        private int _pendingMouseX;
        private int _pendingMouseY;
        private int _mousePacketQueued;
        private TcpClient _client;
        private SslStream _ssl;
        private BinaryReader _reader;
        private BinaryWriter _writer;
        private CancellationTokenSource _cancel;
        private Task _sender;
        private Task _receiver;

        public bool IsConnected { get; private set; }

        public ControllerClient(Action<string, bool> status, Action returnControl, Action<string> clipboardReceived)
        {
            _status = status;
            _returnControl = returnControl;
            _clipboardReceived = clipboardReceived;
        }

        public Task ConnectAsync(string host, int port, string pairingCode)
        {
            return Task.Run(delegate()
            {
                try
                {
                    Report("Подключение к " + host + "…", false);
                    _client = new TcpClient();
                    _client.NoDelay = true;
                    _client.Connect(host, port);
                    _ssl = new SslStream(_client.GetStream(), false, delegate { return true; });
                    _ssl.AuthenticateAsClient("LanHandoff", null, SslProtocols.Tls12, false);
                    _reader = new BinaryReader(_ssl, Encoding.UTF8, true);
                    _writer = new BinaryWriter(_ssl, Encoding.UTF8, true);

                    _writer.Write((byte)WireMessage.Auth);
                    _writer.Write(pairingCode);
                    _writer.Flush();

                    WireMessage reply = (WireMessage)_reader.ReadByte();
                    bool accepted = reply == WireMessage.AuthResult && _reader.ReadBoolean();
                    if (!accepted) throw new UnauthorizedAccessException("Неверный код сопряжения.");

                    _cancel = new CancellationTokenSource();
                    IsConnected = true;
                    _sender = Task.Run((Action)SendLoop);
                    _receiver = Task.Run((Action)ReceiveLoop);
                    Report("Подключено: мышь, клавиатура и текстовый буфер доступны.", false);
                }
                catch (Exception ex)
                {
                    DisconnectInternal();
                    Report("Не удалось подключиться: " + ex.Message, true);
                    throw;
                }
            });
        }

        public void Enqueue(InputPacket packet)
        {
            if (!IsConnected) return;

            // High-polling-rate mice can generate hundreds or thousands of events per second.
            // Keep one queue marker and combine its deltas so clicks and keys can never be
            // evicted by a backlog of tiny movements on a slower Wi-Fi connection.
            if (packet.Type == WireMessage.MouseMove)
            {
                Interlocked.Add(ref _pendingMouseX, packet.A);
                Interlocked.Add(ref _pendingMouseY, packet.B);
                QueueMouseMarker();
                return;
            }

            try { _queue.TryAdd(packet); } catch (InvalidOperationException) { }
        }

        private void QueueMouseMarker()
        {
            if (Interlocked.CompareExchange(ref _mousePacketQueued, 1, 0) != 0) return;
            try
            {
                if (!_queue.TryAdd(new InputPacket { Type = WireMessage.MouseMove }))
                    Interlocked.Exchange(ref _mousePacketQueued, 0);
            }
            catch (InvalidOperationException)
            {
                Interlocked.Exchange(ref _mousePacketQueued, 0);
            }
        }

        public void ConfigureReturnEdge(int edge)
        {
            Enqueue(new InputPacket { Type = WireMessage.SetReturnEdge, A = edge });
        }

        public void SendClipboardText(string text)
        {
            Enqueue(new InputPacket { Type = WireMessage.ClipboardText, Text = text });
        }

        private void SendLoop()
        {
            try
            {
                while (_cancel != null && !_cancel.IsCancellationRequested)
                {
                    InputPacket packet;
                    if (!_queue.TryTake(out packet, 100)) continue;
                    if (packet.Type == WireMessage.MouseMove)
                    {
                        // A very small collection window caps network packet rate while keeping
                        // perceived pointer latency below one display frame.
                        Thread.Sleep(2);
                        packet.A = Interlocked.Exchange(ref _pendingMouseX, 0);
                        packet.B = Interlocked.Exchange(ref _pendingMouseY, 0);
                        Interlocked.Exchange(ref _mousePacketQueued, 0);
                        if (Volatile.Read(ref _pendingMouseX) != 0 || Volatile.Read(ref _pendingMouseY) != 0)
                            QueueMouseMarker();
                        if (packet.A == 0 && packet.B == 0) continue;
                    }
                    WritePacket(packet);
                }
            }
            catch (Exception ex)
            {
                if (_cancel != null && !_cancel.IsCancellationRequested)
                    Report("Передача остановлена: " + ex.Message, true);
                DisconnectInternal();
                InvokeReturn();
            }
        }

        private void ReceiveLoop()
        {
            try
            {
                while (_cancel != null && !_cancel.IsCancellationRequested)
                {
                    WireMessage type = (WireMessage)_reader.ReadByte();
                    if (type == WireMessage.ReturnControl)
                    {
                        InvokeReturn();
                    }
                    else if (type == WireMessage.ClipboardText)
                    {
                        string clipboardText = WireProtocol.ReadClipboardText(_reader);
                        if (_clipboardReceived != null) _clipboardReceived(clipboardText);
                    }
                    else
                    {
                        throw new InvalidDataException("Неизвестное сетевое сообщение.");
                    }
                }
            }
            catch (Exception ex)
            {
                if (_cancel != null && !_cancel.IsCancellationRequested)
                    Report("Связь потеряна: " + ex.Message, true);
                DisconnectInternal();
                InvokeReturn();
            }
        }

        private void WritePacket(InputPacket packet)
        {
            lock (_writeLock)
            {
                _writer.Write((byte)packet.Type);
                switch (packet.Type)
                {
                    case WireMessage.MouseMove:
                        _writer.Write(packet.A);
                        _writer.Write(packet.B);
                        break;
                    case WireMessage.MouseButton:
                        _writer.Write(packet.A);
                        _writer.Write(packet.Down);
                        break;
                    case WireMessage.MouseWheel:
                        _writer.Write(packet.A);
                        break;
                    case WireMessage.Key:
                        _writer.Write(packet.A);
                        _writer.Write(packet.Down);
                        break;
                    case WireMessage.SetReturnEdge:
                        _writer.Write(packet.A);
                        break;
                    case WireMessage.ClipboardText:
                        WireProtocol.WriteClipboardText(_writer, packet.Text);
                        break;
                }
                _writer.Flush();
            }
        }

        private void InvokeReturn()
        {
            try { if (_returnControl != null) _returnControl(); } catch { }
        }

        private void Report(string message, bool error)
        {
            if (_status != null) _status(message, error);
        }

        public void Disconnect()
        {
            if (IsConnected)
            {
                try { WritePacket(new InputPacket { Type = WireMessage.ReleaseAll }); } catch { }
            }
            DisconnectInternal();
            Report("Отключено.", false);
        }

        private void DisconnectInternal()
        {
            IsConnected = false;
            if (_cancel != null) _cancel.Cancel();
            try { if (_ssl != null) _ssl.Dispose(); } catch { }
            try { if (_client != null) _client.Close(); } catch { }
            _ssl = null;
            _client = null;
            _reader = null;
            _writer = null;
            Interlocked.Exchange(ref _pendingMouseX, 0);
            Interlocked.Exchange(ref _pendingMouseY, 0);
            Interlocked.Exchange(ref _mousePacketQueued, 0);
            InputPacket discarded;
            while (_queue.TryTake(out discarded)) { }
        }

        public void Dispose()
        {
            Disconnect();
            _queue.Dispose();
        }
    }

    internal sealed class InputHookManager : IDisposable
    {
        private readonly ControllerClient _client;
        private readonly Action<string, bool> _status;
        private readonly PeerPlacement _placement;
        private NativeMethods.HookProc _mouseProc;
        private NativeMethods.HookProc _keyboardProc;
        private IntPtr _mouseHook;
        private IntPtr _keyboardHook;
        private bool _remote;
        private Point _anchor;
        private int _lastX;
        private int _lastY;
        private bool _cursorHidden;

        public bool RemoteActive { get { return _remote; } }

        public InputHookManager(ControllerClient client, PeerPlacement placement, Action<string, bool> status)
        {
            _client = client;
            _placement = placement;
            _status = status;
            _mouseProc = MouseCallback;
            _keyboardProc = KeyboardCallback;
        }

        public void Start()
        {
            if (_mouseHook != IntPtr.Zero) return;
            IntPtr module = NativeMethods.GetModuleHandle(null);
            _mouseHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_MOUSE_LL, _mouseProc, module, 0);
            _keyboardHook = NativeMethods.SetWindowsHookEx(NativeMethods.WH_KEYBOARD_LL, _keyboardProc, module, 0);
            if (_mouseHook == IntPtr.Zero || _keyboardHook == IntPtr.Zero)
                throw new InvalidOperationException("Windows не разрешила установить глобальные перехватчики ввода.");
            NativeMethods.POINT p;
            NativeMethods.GetCursorPos(out p);
            _lastX = p.X;
            _lastY = p.Y;
        }

        public void ActivateRemote()
        {
            if (_remote || !_client.IsConnected) return;
            Rectangle bounds = Screen.FromPoint(Cursor.Position).Bounds;
            _anchor = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            _client.ConfigureReturnEdge(ReturnEdgeForPlacement());
            _remote = true;
            NativeMethods.SetCursorPos(_anchor.X, _anchor.Y);
            if (!_cursorHidden)
            {
                NativeMethods.ShowCursor(false);
                _cursorHidden = true;
            }
            Report("Управление передано на второй ПК. Возврат: противоположный край или Ctrl+Alt+F12.", false);
        }

        private int ReturnEdgeForPlacement()
        {
            if (_placement == PeerPlacement.Right) return 0;
            if (_placement == PeerPlacement.Left) return 1;
            if (_placement == PeerPlacement.Above) return 3;
            return 2;
        }

        public void DeactivateRemote()
        {
            if (!_remote) return;
            _remote = false;
            _client.Enqueue(new InputPacket { Type = WireMessage.ReleaseAll });
            if (_cursorHidden)
            {
                NativeMethods.ShowCursor(true);
                _cursorHidden = false;
            }
            Rectangle bounds = Screen.PrimaryScreen.Bounds;
            int x = bounds.Left + bounds.Width / 2;
            int y = bounds.Top + bounds.Height / 2;
            if (_placement == PeerPlacement.Right) x = bounds.Right - 3;
            if (_placement == PeerPlacement.Left) x = bounds.Left + 2;
            if (_placement == PeerPlacement.Above) y = bounds.Top + 2;
            if (_placement == PeerPlacement.Below) y = bounds.Bottom - 3;
            NativeMethods.SetCursorPos(x, y);
            Report("Управление вернулось на этот ПК.", false);
        }

        private IntPtr MouseCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
            NativeMethods.MSLLHOOKSTRUCT data = (NativeMethods.MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.MSLLHOOKSTRUCT));
            bool injected = (data.flags & NativeMethods.LLMHF_INJECTED) != 0;
            int message = wParam.ToInt32();

            if (!_remote)
            {
                if (!injected && message == NativeMethods.WM_MOUSEMOVE && _client.IsConnected)
                {
                    Point point = new Point(data.pt.X, data.pt.Y);
                    Rectangle bounds = Screen.FromPoint(point).Bounds;
                    bool crossing =
                        (_placement == PeerPlacement.Right && point.X >= bounds.Right - 2 && point.X >= _lastX) ||
                        (_placement == PeerPlacement.Left && point.X <= bounds.Left + 1 && point.X <= _lastX) ||
                        (_placement == PeerPlacement.Above && point.Y <= bounds.Top + 1 && point.Y <= _lastY) ||
                        (_placement == PeerPlacement.Below && point.Y >= bounds.Bottom - 2 && point.Y >= _lastY);
                    if (crossing)
                    {
                        ActivateRemote();
                        return new IntPtr(1);
                    }
                    _lastX = point.X;
                    _lastY = point.Y;
                }
                return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            if (injected) return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);

            if (message == NativeMethods.WM_MOUSEMOVE)
            {
                int dx = data.pt.X - _anchor.X;
                int dy = data.pt.Y - _anchor.Y;
                if (dx != 0 || dy != 0)
                    _client.Enqueue(new InputPacket { Type = WireMessage.MouseMove, A = dx, B = dy });
                NativeMethods.SetCursorPos(_anchor.X, _anchor.Y);
                return new IntPtr(1);
            }

            if (message == NativeMethods.WM_LBUTTONDOWN || message == NativeMethods.WM_LBUTTONUP)
                SendMouseButton(1, message == NativeMethods.WM_LBUTTONDOWN);
            else if (message == NativeMethods.WM_RBUTTONDOWN || message == NativeMethods.WM_RBUTTONUP)
                SendMouseButton(2, message == NativeMethods.WM_RBUTTONDOWN);
            else if (message == NativeMethods.WM_MBUTTONDOWN || message == NativeMethods.WM_MBUTTONUP)
                SendMouseButton(3, message == NativeMethods.WM_MBUTTONDOWN);
            else if (message == NativeMethods.WM_MOUSEWHEEL)
                _client.Enqueue(new InputPacket { Type = WireMessage.MouseWheel, A = (short)((data.mouseData >> 16) & 0xffff) });

            return new IntPtr(1);
        }

        private void SendMouseButton(int button, bool down)
        {
            _client.Enqueue(new InputPacket { Type = WireMessage.MouseButton, A = button, Down = down });
        }

        private IntPtr KeyboardCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            if (code < 0) return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);
            NativeMethods.KBDLLHOOKSTRUCT data = (NativeMethods.KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(NativeMethods.KBDLLHOOKSTRUCT));
            bool injected = (data.flags & NativeMethods.LLKHF_INJECTED) != 0;
            int message = wParam.ToInt32();
            bool down = message == NativeMethods.WM_KEYDOWN || message == NativeMethods.WM_SYSKEYDOWN;
            bool up = message == NativeMethods.WM_KEYUP || message == NativeMethods.WM_SYSKEYUP;

            if (_remote && down && data.vkCode == NativeMethods.VK_F12 &&
                NativeMethods.IsKeyDown(NativeMethods.VK_CONTROL) && NativeMethods.IsKeyDown(NativeMethods.VK_MENU))
            {
                DeactivateRemote();
                return new IntPtr(1);
            }

            if (!_remote || injected || (!down && !up))
                return NativeMethods.CallNextHookEx(_keyboardHook, code, wParam, lParam);

            _client.Enqueue(new InputPacket { Type = WireMessage.Key, A = (int)data.vkCode, Down = down });
            return new IntPtr(1);
        }

        private void Report(string message, bool error)
        {
            if (_status != null) _status(message, error);
        }

        public void Dispose()
        {
            DeactivateRemote();
            if (_mouseHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_mouseHook);
            if (_keyboardHook != IntPtr.Zero) NativeMethods.UnhookWindowsHookEx(_keyboardHook);
            _mouseHook = IntPtr.Zero;
            _keyboardHook = IntPtr.Zero;
        }
    }


    internal sealed partial class MainForm : Form
    {
        private NotifyIcon _trayIcon;
        private bool _allowExit;
        private bool _trayHintShown;
        private System.Windows.Forms.Timer _clipboardTimer;
        private uint _lastClipboardSequence;
        private string _lastClipboardText;
        private TargetServer _server;
        private ControllerClient _controller;
        private InputHookManager _hooks;

        public MainForm(bool startHidden)
        {
            Text = "LanHandoff";
            StartPosition = FormStartPosition.CenterScreen;
            BuildInterface();
            _clipboardTimer = new System.Windows.Forms.Timer();
            _clipboardTimer.Interval = 500;
            _clipboardTimer.Tick += ClipboardTimerTick;
            _clipboardTimer.Tick += delegate { UpdateTrayStatus(); };
            _clipboardTimer.Start();
            CaptureClipboardBaseline();
            BuildTrayIcon();
            if (startHidden) Shown += delegate { BeginInvoke((Action)HideToTray); };
            FormClosing += OnClosing;
            Resize += delegate { if (WindowState == FormWindowState.Minimized) HideToTray(); };
        }

        private async void ConnectClicked(object sender, EventArgs e)
        {
            if (_controller != null && _controller.IsConnected)
            {
                StopController();
                SetStatus("Соединение закрыто. Можно подключиться снова.", false);
                return;
            }

            IPAddress parsed;
            if (!IPAddress.TryParse(_ipBox.Text.Trim(), out parsed))
            {
                SetStatus("Введите IPv4-адрес второго ПК, например 192.168.1.24.", true);
                return;
            }
            if (_codeBox.Text.Trim().Length != 6)
            {
                SetStatus("Введите шестизначный код со второго ПК.", true);
                return;
            }

            _connectButton.Enabled = false;
            _connecting = true;
            _controllerMode.Enabled = false;
            _targetMode.Enabled = false;
            SetStatus("Устанавливается соединение…", false);
            _controller = new ControllerClient(SetStatus, ReturnFromRemoteThread, ReceiveClipboardText);
            try
            {
                await _controller.ConnectAsync(_ipBox.Text.Trim(), (int)_portBox.Value, _codeBox.Text.Trim());
                PeerPlacement placement = SelectedPlacement();
                _controller.ConfigureReturnEdge(GetReturnEdge(placement));
                _hooks = new InputHookManager(_controller, placement, SetStatus);
                _hooks.Start();
                SendCurrentClipboard(true);
                _connectButton.Text = "Отключить";
                _controllerMode.Enabled = false;
                _targetMode.Enabled = false;
                UpdateTrayStatus();
            }
            catch { }
            finally
            {
                _connecting = false;
                _connectButton.Enabled = true;
                if (_controller == null || !_controller.IsConnected)
                {
                    _controllerMode.Enabled = true;
                    _targetMode.Enabled = true;
                }
                UpdateTrayStatus();
            }
        }

        private void StartTargetClicked(object sender, EventArgs e)
        {
            if (_server != null && _server.IsRunning)
            {
                _server.Stop();
                _server = null;
                _pairingCode.Text = NoCode;
                _startButton.Text = "Начать приём";
                _controllerMode.Enabled = true;
                _targetMode.Enabled = true;
                UpdateTrayStatus();
                return;
            }

            try
            {
                _server = new TargetServer(SetStatus, ReceiveClipboardText);
                _server.Start((int)_portBox.Value);
                _pairingCode.Text = _server.PairingCode;
                _startButton.Text = "Остановить";
                _controllerMode.Enabled = false;
                _targetMode.Enabled = false;
                UpdateTrayStatus();
            }
            catch (Exception ex)
            {
                if (_server != null) _server.Dispose();
                _server = null;
                SetStatus("Не удалось запустить приём: " + ex.Message, true);
            }
        }

        private void ReturnFromRemoteThread()
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (_hooks != null) _hooks.DeactivateRemote();
                });
            }
            catch { }
        }

        private void StopController()
        {
            if (_hooks != null) _hooks.Dispose();
            _hooks = null;
            if (_controller != null) _controller.Dispose();
            _controller = null;
            _connectButton.Text = "Подключить";
            _controllerMode.Enabled = true;
            _targetMode.Enabled = true;
            UpdateTrayStatus();
        }

        private void SetStatus(string message, bool error)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke((Action<string, bool>)SetStatus, message, error); } catch { }
                return;
            }
            _statusLabel.Text = message;
            _statusLabel.ForeColor = error ? ErrorInk : Muted;
            _statusError = error;
            _toolTips.SetToolTip(_statusLabel, message);
            UpdateTrayStatus();
        }

        private void UpdateTrayStatus()
        {
            UpdateDashboard();
            if (_trayIcon == null) return;
            bool connected = (_controller != null && _controller.IsConnected) ||
                (_server != null && _server.IsClientConnected);
            string hint = connected ? "LanHandoff — устройство подключено" : "LanHandoff — нет подключения";
            if (_trayIcon.Text != hint) _trayIcon.Text = hint;
        }

        private void BuildTrayIcon()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem open = new ToolStripMenuItem("Открыть LanHandoff");
            open.Font = new Font(open.Font, FontStyle.Bold);
            open.Click += delegate { ShowFromTray(); };
            ToolStripMenuItem exit = new ToolStripMenuItem("Выйти");
            exit.Click += delegate
            {
                _allowExit = true;
                Close();
            };
            menu.Items.Add(open);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exit);

            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _brandIcon;
            _trayIcon.Text = "LanHandoff — нет подключения";
            _trayIcon.ContextMenuStrip = menu;
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { ShowFromTray(); };
        }

        private void HideToTray()
        {
            Hide();
            ShowInTaskbar = false;
            if (!_trayHintShown && _trayIcon != null)
            {
                _trayHintShown = true;
                _trayIcon.BalloonTipTitle = "LanHandoff продолжает работать";
                _trayIcon.BalloonTipText = "Соединение и общий текстовый буфер продолжают работать в системном трее.";
                _trayIcon.ShowBalloonTip(3500);
            }
        }

        private void ShowFromTray()
        {
            ShowInTaskbar = true;
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }


        private void ClipboardTimerTick(object sender, EventArgs e)
        {
            if (!_clipboardCheck.Checked) return;
            uint sequence = NativeMethods.GetClipboardSequenceNumber();
            if (sequence == _lastClipboardSequence) return;
            _lastClipboardSequence = sequence;
            SendCurrentClipboard(false);
        }

        private void CaptureClipboardBaseline()
        {
            _lastClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
            try
            {
                _lastClipboardText = Clipboard.ContainsText(TextDataFormat.UnicodeText)
                    ? Clipboard.GetText(TextDataFormat.UnicodeText)
                    : null;
            }
            catch { }
        }

        private void SendCurrentClipboard(bool force)
        {
            if (!_clipboardCheck.Checked) return;
            try
            {
                if (!Clipboard.ContainsText(TextDataFormat.UnicodeText)) return;
                string text = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (!force && text == _lastClipboardText) return;
                if (Encoding.UTF8.GetByteCount(text) > WireProtocol.MaxClipboardBytes)
                {
                    SetStatus("Буфер обмена не передан: текст превышает 512 КБ.", true);
                    return;
                }
                _lastClipboardText = text;
                if (_controller != null && _controller.IsConnected)
                    _controller.SendClipboardText(text);
                else if (_server != null && _server.IsClientConnected)
                    _server.SendClipboardText(text);
            }
            catch (ExternalException)
            {
                // Clipboard can be temporarily locked by another application.
            }
        }

        private void ReceiveClipboardText(string text)
        {
            if (IsDisposed) return;
            try
            {
                BeginInvoke((Action)delegate
                {
                    if (!_clipboardCheck.Checked) return;
                    try
                    {
                        _lastClipboardText = text;
                        if (string.IsNullOrEmpty(text)) Clipboard.Clear();
                        else Clipboard.SetText(text, TextDataFormat.UnicodeText);
                        _lastClipboardSequence = NativeMethods.GetClipboardSequenceNumber();
                    }
                    catch (ExternalException)
                    {
                        SetStatus("Буфер обмена занят другим приложением; текст не применён.", true);
                    }
                });
            }
            catch { }
        }

        private static int GetReturnEdge(PeerPlacement placement)
        {
            if (placement == PeerPlacement.Right) return 0;
            if (placement == PeerPlacement.Left) return 1;
            if (placement == PeerPlacement.Above) return 3;
            return 2;
        }

        private static string GetPreferredLocalIPv4()
        {
            try
            {
                string best = null;
                int bestScore = int.MinValue;
                foreach (NetworkInterface network in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (network.OperationalStatus != OperationalStatus.Up || network.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                    string identity = (network.Name + " " + network.Description).ToLowerInvariant();
                    bool virtualAdapter = identity.Contains("virtual") || identity.Contains("vpn") || identity.Contains("radmin") ||
                        identity.Contains("tailscale") || identity.Contains("hyper-v") || identity.Contains("vmware") ||
                        identity.Contains("virtualbox") || identity.Contains("wsl") || identity.Contains("docker");
                    IPInterfaceProperties properties = network.GetIPProperties();
                    bool hasGateway = false;
                    foreach (GatewayIPAddressInformation gateway in properties.GatewayAddresses)
                    {
                        if (gateway.Address.AddressFamily == AddressFamily.InterNetwork && !gateway.Address.Equals(IPAddress.Any))
                            hasGateway = true;
                    }
                    foreach (UnicastIPAddressInformation address in properties.UnicastAddresses)
                    {
                        if (address.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                        string value = address.Address.ToString();
                        if (value.StartsWith("169.254.")) continue;
                        byte[] bytes = address.Address.GetAddressBytes();
                        bool privateAddress = bytes[0] == 10 ||
                            (bytes[0] == 192 && bytes[1] == 168) ||
                            (bytes[0] == 172 && bytes[1] >= 16 && bytes[1] <= 31);
                        int score = 0;
                        if (privateAddress) score += 100;
                        if (hasGateway) score += 80;
                        if (network.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 || network.NetworkInterfaceType == NetworkInterfaceType.Ethernet) score += 30;
                        if (virtualAdapter) score -= 200;
                        if (score > bestScore)
                        {
                            bestScore = score;
                            best = value;
                        }
                    }
                }
                return best ?? "IPv4 не найден";
            }
            catch { return "Не удалось определить IPv4"; }
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.UserClosing && !_allowExit)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            if (_clipboardTimer != null) _clipboardTimer.Stop();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
                _trayIcon = null;
            }
            StopController();
            if (_server != null) _server.Dispose();
            _server = null;
            ReleaseDesignResources();
        }
    }

    internal static class NativeMethods
    {
        public const int SW_RESTORE = 9;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern IntPtr FindWindow(string className, string windowName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ShowWindow(IntPtr window, int command);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern uint GetClipboardSequenceNumber();

        public const int WH_KEYBOARD_LL = 13;
        public const int WH_MOUSE_LL = 14;
        public const int WM_KEYDOWN = 0x0100;
        public const int WM_KEYUP = 0x0101;
        public const int WM_SYSKEYDOWN = 0x0104;
        public const int WM_SYSKEYUP = 0x0105;
        public const int WM_MOUSEMOVE = 0x0200;
        public const int WM_LBUTTONDOWN = 0x0201;
        public const int WM_LBUTTONUP = 0x0202;
        public const int WM_RBUTTONDOWN = 0x0204;
        public const int WM_RBUTTONUP = 0x0205;
        public const int WM_MBUTTONDOWN = 0x0207;
        public const int WM_MBUTTONUP = 0x0208;
        public const int WM_MOUSEWHEEL = 0x020A;
        public const uint LLMHF_INJECTED = 0x00000001;
        public const uint LLKHF_INJECTED = 0x00000010;
        public const int VK_CONTROL = 0x11;
        public const int VK_MENU = 0x12;
        public const int VK_F12 = 0x7B;
        public const uint INPUT_MOUSE = 0;
        public const uint INPUT_KEYBOARD = 1;
        public const uint MOUSEEVENTF_MOVE = 0x0001;
        public const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
        public const uint MOUSEEVENTF_LEFTUP = 0x0004;
        public const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
        public const uint MOUSEEVENTF_RIGHTUP = 0x0010;
        public const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
        public const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
        public const uint MOUSEEVENTF_WHEEL = 0x0800;
        public const uint KEYEVENTF_KEYUP = 0x0002;

        public delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT { public int X; public int Y; }

        [StructLayout(LayoutKind.Sequential)]
        public struct MSLLHOOKSTRUCT
        {
            public POINT pt;
            public uint mouseData;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KBDLLHOOKSTRUCT
        {
            public uint vkCode;
            public uint scanCode;
            public uint flags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int dx;
            public int dy;
            public uint mouseData;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct HARDWAREINPUT
        {
            public uint uMsg;
            public ushort wParamL;
            public ushort wParamH;
        }

        [StructLayout(LayoutKind.Explicit)]
        public struct INPUTUNION
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint type;
            public INPUTUNION U;
        }

        public static INPUT NewMouseInput(uint flags, int data)
        {
            INPUT input = new INPUT();
            input.type = INPUT_MOUSE;
            input.U.mi = new MOUSEINPUT { dwFlags = flags, mouseData = unchecked((uint)data) };
            return input;
        }

        public static INPUT NewKeyboardInput(ushort key, bool down)
        {
            INPUT input = new INPUT();
            input.type = INPUT_KEYBOARD;
            input.U.ki = new KEYBDINPUT { wVk = key, dwFlags = down ? 0U : KEYEVENTF_KEYUP };
            return input;
        }

        public static bool IsKeyDown(int virtualKey)
        {
            return (GetAsyncKeyState(virtualKey) & 0x8000) != 0;
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetWindowsHookEx(int idHook, HookProc callback, IntPtr module, uint threadId);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool UnhookWindowsHookEx(IntPtr hook);

        [DllImport("user32.dll")]
        public static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern IntPtr GetModuleHandle(string moduleName);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetCursorPos(int x, int y);

        [DllImport("user32.dll")]
        public static extern int ShowCursor(bool show);

        [DllImport("user32.dll")]
        public static extern short GetAsyncKeyState(int key);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint count, INPUT[] inputs, int size);
    }
}
