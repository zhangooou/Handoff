using System;
using System.Drawing;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace LanHandoff
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            if (args != null && args.Length == 1 &&
                (args[0] == "--self-test-local" || args[0] == "--self-test-control-channel" || args[0] == "--self-test-dual-channel"))
            {
                Environment.ExitCode = ControlChannelSelfTest.Run(args[0] == "--self-test-local") ? 0 : 1;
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
        Bundle=30, PullFile=31, FileBytes=32, FileDone=33, CancelFile=34, DropPoint=35,
        Pair = 36, Resume = 37, Identify = 22, Pong = 25,
        AuthResult = 2,
        MouseMove = 3,
        MouseButton = 4,
        MouseWheel = 5,
        Key = 6,
        ReturnControl = 7,
        ReleaseAll = 8,
        Ping = 9,
        SetReturnEdge = 10,
        ClipboardText = 11,
        ClipboardEnabled = 13,
        Offer = 16, Decision = 17, Block = 18, Receipt = 19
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
        public long Stamp;
        public int A;
        public int B;
        public int Display, First, Last;
        public bool Down;
        public string Text;
        public object Consent;
        public Attachment Attachment;
        public FileJob Job;
        public byte[] Bytes;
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
        public static X509Certificate2 CreateEphemeral(int days = 30)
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
                DateTimeOffset end = start.AddDays(days);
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

    internal sealed class InputHookManager : IDisposable
    {
        private ControllerClient _client;
        private readonly ScreenGroup _screens;
        private readonly Action<string, bool> _status;
        private PeerPlacement _placement;
        private NativeMethods.HookProc _mouseProc;
        private NativeMethods.HookProc _keyboardProc;
        private IntPtr _mouseHook;
        private IntPtr _keyboardHook;
        private bool _remote;
        private Point _anchor;
        private Rectangle _sourceBounds;
        private int _entryPosition;
        private int _sourceIndex;
        private Rectangle _cachedBounds;
        private int _lastX;
        private int _lastY;
        private bool _cursorHidden;

        public bool MatchPointer = true;
        public int Speed = 100;
        private readonly PointerMotion _motion = new PointerMotion();
        private readonly System.Windows.Forms.Timer _switchTimer = new System.Windows.Forms.Timer { Interval = 25 };
        public Preferences Preferences=new Preferences();
        public Action TogglePause;
        private int _lastPause;
        private readonly System.Windows.Forms.Timer _edgeTimer=new System.Windows.Forms.Timer();
        private LinkedScreen _waiting;
        private int _waitingEdge;
        public ControllerClient Active {get {return _remote?_client:null;}}
        private bool ModifierDown()
        {
            int m=Preferences.Modifier;
            return m==0 || NativeMethods.IsKeyDown(m==1?16:m==2?17:18);
        }

        private void EdgeReady(object sender,EventArgs args)
        {
            _edgeTimer.Stop();
            var next=_waiting; _waiting=null;
            if(next==null || _paused || _remote || _screens.Find(next.Client)!=next || !ModifierDown() || Control.MouseButtons!=MouseButtons.None) return;
            Point point=Cursor.Position;
            var bounds=Screen.FromPoint(point).Bounds;
            int edge=_waitingEdge;
            if((edge==0?point.X-bounds.Left:edge==1?bounds.Right-1-point.X:edge==2?point.Y-bounds.Top:bounds.Bottom-1-point.Y)>1 ||
                !EdgeGuard.CanCross(bounds,point,edge,Preferences.Corner)) return;
            var sources=Placement.Monitors();
            _placement=SideFor(edge);
            if(bounds!=sources[Placement.Index(next.Device.Layout.Source,sources.Length)] || !IsOuterEdge(bounds,point)) return;
            _client=next.Client;
            ActivateRemote(point,bounds,next);
        }
        private int _heldFunction;
        private readonly bool[] _physical=new bool[256], _localDown=new bool[256];
        public bool EditingShortcuts;
        private Keys Modifiers()
        {
            Keys mods=Keys.None;
            if(_physical[16] || _physical[160] || _physical[161]) mods|=Keys.Shift;
            if(_physical[17] || _physical[162] || _physical[163]) mods|=Keys.Control;
            if(_physical[18] || _physical[164] || _physical[165]) mods|=Keys.Alt;
            return mods;
        }
        private LinkedScreen _pendingSwitch;
        private DateTime _switchDeadline;
        private bool _paused;
        public bool Paused
        {
            get { return _paused; }
            set { _paused = value; if (value && _remote) DeactivateRemote(); }
        }

        public bool RemoteActive { get { return _remote; } }

        public void DisplayChanged() { _cachedBounds=Rectangle.Empty; _edgeTimer.Stop(); _switchTimer.Stop(); DeactivateRemote(); }

        public void ReturnFrom(ControllerClient client, int position)
        {
            if(client!=_client || !_remote) return;
            var current=_screens.Find(client);
            if(position<0 || current==null){ DeactivateRemote(); return; }
            int edge=position>>16, mapped;
            var boxes=_screens.Boxes(_sourceBounds.Size,_sourceIndex);
            int id=Topology.Neighbor(boxes,_screens.Index(current)+1,edge,position&65535,out mapped);
            if(id<0) return;
            if(id==0)
            {
                _placement=SideFor(edge^1);
                DeactivateRemote(mapped);
                return;
            }
            var peer=_screens[id-1];
            if(!peer.Client.IsConnected || !peer.Device.Options.Mouse) return;
            _client.Enqueue(new InputPacket {Type=WireMessage.ReleaseAll});
            _client=peer.Client;
            EnterScreen(peer,edge^1,mapped);
        }

        private static PeerPlacement SideFor(int edge)
        {
            return (PeerPlacement)(edge<2?edge^1:edge);
        }

        public InputHookManager(ScreenGroup screens, Action<string, bool> status)
        {
            _screens = screens;
            _status = status;
            _switchTimer.Tick += SwitchWhenReleased;
            _edgeTimer.Tick+=EdgeReady;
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

        private void SwitchWhenReleased(object sender, EventArgs args)
        {
            if (DateTime.UtcNow > _switchDeadline) { _switchTimer.Stop(); return; }
            if (_heldFunction != 0 || Modifiers()!=Keys.None) return;
            _switchTimer.Stop();
            LinkedScreen screen = _pendingSwitch;
            _pendingSwitch = null;
            if (screen == null) { DeactivateRemote(); return; }
            if(!screen.Device.Options.Mouse && !screen.Device.Options.Keyboard) return;
            if (_paused || !screen.Client.IsConnected || _screens.Find(screen.Client) != screen) return;
            if (_remote && _client == screen.Client) return;
            DeactivateRemote();
            var screens = Placement.Monitors();
            var plan = screen.Device.Layout;
            Rectangle source = screens[Placement.Index(plan.Source, screens.Length)];
            _placement = screen.Side;
            _client = screen.Client;
            Point point = ScreenEdge.Entry(source, ScreenEdge.Local(screen.Side), 32768);
            ActivateRemote(point, source, screen, true);
        }

        private void ActivateRemote(Point point, Rectangle bounds, LinkedScreen screen, bool direct=false)
        {
            if (_remote || !_client.IsConnected) return;
            _sourceBounds = bounds;
            _anchor = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            int edge = ScreenEdge.Local(_placement);
            _entryPosition = ScreenEdge.Position(bounds, edge, point);
            _sourceIndex=screen.Device.Layout.Source;
            int mapped=32768;
            if(!direct && Topology.Neighbor(_screens.Boxes(bounds.Size,_sourceIndex),0,edge,_entryPosition,out mapped)!=_screens.Index(screen)+1) return;
            EnterScreen(screen,edge^1,mapped);
            _remote = true;
            NativeMethods.SetCursorPos(_anchor.X, _anchor.Y);
            if (!_cursorHidden)
            {
                NativeMethods.ShowCursor(false);
                _cursorHidden = true;
            }
            Report("Возврат через противоположный край или Ctrl+Alt+F12.", false);
        }

        private void EnterScreen(LinkedScreen screen,int edge,int mapped)
        {
            int display=Placement.Index(screen.Device.Layout.Destination,_client.Displays.Length);
            _client.Enqueue(new InputPacket { Type=WireMessage.SetReturnEdge,A=edge,B=mapped,Display=display,First=0,Last=65535 });
            _motion.Configure(_sourceBounds.Size,_client.Displays[display],MatchPointer,Speed*screen.Device.Options.Speed/100);
        }

        private bool IsOuterEdge(Rectangle bounds, Point point)
        {
            return ScreenEdge.IsExterior(bounds, ScreenEdge.Local(_placement), point,
                Array.ConvertAll(Screen.AllScreens, screen => screen.Bounds));
        }

        public void DeactivateRemote(int position = -1)
        {
            if (!_remote) return;
            _remote = false;
            _client.Enqueue(new InputPacket { Type = WireMessage.ReleaseAll });
            if (_cursorHidden)
            {
                NativeMethods.ShowCursor(true);
                _cursorHidden = false;
            }
            Point entry = ScreenEdge.Entry(_sourceBounds, ScreenEdge.Local(_placement),
                position < 0 ? _entryPosition : position);
            _lastX = entry.X;
            _lastY = entry.Y;
            NativeMethods.SetCursorPos(entry.X, entry.Y);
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
                if (!EditingShortcuts && !_paused && !injected && message == NativeMethods.WM_MOUSEMOVE)
                {
                    Point point = new Point(data.pt.X, data.pt.Y);
                    if(!_cachedBounds.Contains(point)) _cachedBounds=Screen.FromPoint(point).Bounds;
                    Rectangle bounds=_cachedBounds;
                    if(point.X>bounds.Left+1 && point.X<bounds.Right-2 && point.Y>bounds.Top+1 && point.Y<bounds.Bottom-2)
                    {
                        if(_edgeTimer.Enabled){_edgeTimer.Stop();_waiting=null;}
                        _lastX=point.X; _lastY=point.Y;
                        return NativeMethods.CallNextHookEx(_mouseHook,code,wParam,lParam);
                    }
                    Rectangle[] sources = Placement.Monitors();
                    LinkedScreen next = _screens.Crossing(bounds, point, _lastX, _lastY,Array.IndexOf(sources,bounds));
                    if (next != null && next.Device.Options.Mouse && next.Client.IsConnected &&
                        (Control.MouseButtons & (MouseButtons.Left | MouseButtons.Right | MouseButtons.Middle)) == 0)
                    {
                        _placement=SideFor(point.X>=bounds.Right-2 && point.X>_lastX?1:point.X<=bounds.Left+1 && point.X<_lastX?0:point.Y<=bounds.Top+1?2:3);
                        _client = next.Client;
                        if (bounds == sources[Placement.Index(next.Device.Layout.Source, sources.Length)] && IsOuterEdge(bounds, point))
                        {
                            int edge=ScreenEdge.Local(_placement);
                            if(ModifierDown() && EdgeGuard.CanCross(bounds,point,edge,Preferences.Corner))
                            {
                                if(Preferences.Delay==0) ActivateRemote(point,bounds,next);
                                else if(!_edgeTimer.Enabled || _waiting!=next)
                                {
                                    _waiting=next; _waitingEdge=edge;
                                    _edgeTimer.Interval=Preferences.Delay; _edgeTimer.Start();
                                }
                            }
                            if (_remote) return new IntPtr(1);
                        }
                    }
                    _lastX = point.X;
                    _lastY = point.Y;
                }
                return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);
            }

            if (injected) return NativeMethods.CallNextHookEx(_mouseHook, code, wParam, lParam);

            if (message == NativeMethods.WM_MOUSEMOVE)
            {
                Point move = _motion.Convert(data.pt.X - _anchor.X, data.pt.Y - _anchor.Y);
                if (move.X != 0 || move.Y != 0)
                    _client.Enqueue(new InputPacket { Type = WireMessage.MouseMove, A = move.X, B = move.Y });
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

            // Finish the modifier releases on the same PC that received their key-down events.
            int key = (int)data.vkCode;
            if (!injected && key == _heldFunction && key>0 && key<_physical.Length)
            {
                if (up) { _heldFunction = 0; _physical[key]=_localDown[key]=false; }
                return new IntPtr(1);
            }
            if(!injected && key>=0 && key<_physical.Length && (down || up))
            {
                _physical[key]=down;
                if(up && _localDown[key])
                {
                    _localDown[key]=false;
                    return NativeMethods.CallNextHookEx(_keyboardHook,code,wParam,lParam);
                }
                if(down && !_remote) _localDown[key]=true;
            }
            if(EditingShortcuts && !_remote) return NativeMethods.CallNextHookEx(_keyboardHook,code,wParam,lParam);
            Keys mods=Modifiers();
            if(!injected && down && EdgeGuard.Matches(Preferences.PauseKey,key,mods))
            {
                _heldFunction=key;
                int now=Environment.TickCount;
                if(_lastPause!=0 && unchecked((uint)(now-_lastPause))<=480)
                {
                    if(TogglePause!=null) TogglePause();
                    _lastPause=0;
                }
                else _lastPause=now;
                return new IntPtr(1);
            }
            int number=0;
            if(!injected && down)
                for(int i=0;i<5;i++)
                    if(EdgeGuard.Matches(Preferences.KeysForScreen[i]|Preferences.ShortcutModifiers,key,mods)) number=i+1;
            if (number>0)
            {
                LinkedScreen target = _screens.ByNumber(number);
                if ((number == 1 && _remote) || (!_paused && target != null))
                {
                    _heldFunction = key;
                    _pendingSwitch = target;
                    _switchDeadline = DateTime.UtcNow.AddSeconds(4);
                    _switchTimer.Start();
                    return new IntPtr(1);
                }
            }

            if (_remote && down && data.vkCode == NativeMethods.VK_F12 &&
                (mods & (Keys.Control|Keys.Alt))==(Keys.Control|Keys.Alt))
            {
                _switchTimer.Stop();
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
            _edgeTimer.Dispose();
            _switchTimer.Dispose();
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
        private TargetServer _server;
        private ControllerClient _controller;
        private InputHookManager _hooks;

        private FormWindowState _restoreState = FormWindowState.Normal;

        private MainForm()
        {
            FormClosing += OnClosing;
        }

        public MainForm(bool startHidden) : this()
        {
            Text = "LanHandoff";
            StartPosition = FormStartPosition.CenterScreen;
            BuildInterface();
            SetupTransfers();
            _clipboardTimer = new System.Windows.Forms.Timer();
            _clipboardTimer.Interval = 500;
            _clipboardTimer.Tick += delegate
            {
                if (!_listening || _clipboardRetry) CheckClipboard();
            };
            _clipboardTimer.Tick += delegate { UpdateTrayStatus(); };
            _clipboardTimer.Start();
            BuildTrayIcon();
            Shown += delegate { LoadProfile(); };
            _clipboardTimer.Tick += delegate { AutoTick(); RefreshGuard(); };
            if (startHidden) Shown += delegate { BeginInvoke((Action)HideToTray); };
        }

        private async void ConnectClicked(object sender, EventArgs e)
        {
            if (_connecting) return;
            if (_controller != null)
            {
                _retry = false;
                if(_store!=null) foreach(Device d in _store.Devices) if(d.Options.Restore) _pausedPeers.Add(d);
                LogEvent("Группа отключена");
                StopController();
                SetStatus("Соединение закрыто. Можно подключиться снова.", false);
                return;
            }

            IPAddress parsed;
            if (!IPAddress.TryParse(_ipBox.Text.Trim(), out parsed) || parsed.AddressFamily != AddressFamily.InterNetwork)
            {
                SetStatus("Введите IPv4-адрес второго ПК, например 192.168.1.24.", true);
                return;
            }
            string code = _codeBox.Text.Trim();
            Device saved = SavedDevice();
            if (saved == null && !PairingWindow.ValidCode(code))
            {
                SetStatus("Введите шестизначный код со второго ПК.", true);
                return;
            }

            _connecting = true;
            _connectButton.Enabled = _controllerMode.Enabled = _targetMode.Enabled = false;
            SetStatus("Подключение. Сверьте отпечатки на обоих ПК.", false);
            ControllerClient client = NewController();
            _controller = client;
            try
            {
                await client.ConnectAsync(parsed.ToString(), (int)_portBox.Value, code, ConfirmFingerprint, _remember.Checked, saved);
                if (_controller != client || !client.IsConnected) return;
                Device connected = client.Paired ?? saved ?? new Device { Host = parsed.ToString(), Port = (int)_portBox.Value };
                connected.Layout = _draft.Copy();
                _screens.Add(new LinkedScreen(client, connected, SelectedPlacement()),_store==null?null:_store.Devices);
                _map.Invalidate();
                _hooks = new InputHookManager(_screens, SetStatus);
                _hooks.Start();
                RefreshGuard();
                _activeDevice = client.Paired ?? saved;
                if (_activeDevice != null && _store != null)
                {
                    _activeDevice.Side = SelectedPlacement();
                    _store.Receiver = false;
                    _pausedPeers.Remove(_activeDevice);
                    _activeDevice.Options.Connected();
                    if(saved==null) _activeDevice.Options.Restore=true;
                    _store.Remember(_activeDevice);
                    _retry = _store.Automatic;
                }
                else _retry = false;
                LogEvent("Подключён · "+connected.Caption);
                _codeBox.Clear();
                _connectButton.Text = "Отключить";
                SetStatus("На связи. Переведите курсор через выбранный край.", false);
            }
            catch (Exception ex)
            {
                if (_controller != client) return;
                StopController();
                SetStatus("Не удалось подключиться. " + ex.Message, true);
            }
            finally
            {
                _connecting = false;
                if (!IsDisposed)
                {
                    _connectButton.Enabled = true;
                    _controllerMode.Enabled = _targetMode.Enabled = _controller == null;
                    UpdateTrayStatus();
                }
            }
        }

        private bool ConfirmFingerprint(string fingerprint)
        {
            if (IsDisposed || !IsHandleCreated) return false;
            return (bool)Invoke((Func<bool>)delegate
            {
                if (!_connecting || _controller == null) return false;
                return MessageBox.Show(this,
                    "Сравните все группы с отпечатком на втором ПК.\n\n" + fingerprint +
                    "\n\nОба отпечатка совпадают? При несовпадении нажмите «Нет».",
                    "LanHandoff — проверка второго ПК", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            });
        }

        private void Post(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try { BeginInvoke(action); }
            catch (InvalidOperationException) { /* Window closed during dispatch. */ }
        }

        private void StartTargetClicked(object sender, EventArgs e)
        {
            if (_server != null)
            {
                _server.Dispose();
                _server = null;
                UpdateDiscovery();
                _startButton.Text = "Начать приём";
                _controllerMode.Enabled = _targetMode.Enabled = true;
                SetStatus("Приём остановлен.", false);
                return;
            }

            TargetServer server = null;
            server = new TargetServer(
                (message, error) => Post(delegate { if (_server == server)
                {
                    SetStatus(message,error);
                    if(!error) server.Access.Connected();
                    else if(message.StartsWith("Основной ПК отключился")) server.Access.Lost();
                    if(!error || message.StartsWith("Основной ПК отключился")) LogEvent(message);
                } }),
                text => ReceiveClipboardText(server.Clipboard, text));
            try
            {
                server.Identify = (index, id) => Post(delegate { if (_server == server && server.Access.Mouse) IdentifyMonitor(index, id); });
                if(_store!=null) server.Access=_store.Prefs.Controller;
                server.Start((int)_portBox.Value, false, _remember.Checked ? _store : null);
                if (_store != null)
                {
                    _store.Receiver = _remember.Checked;
                    _store.ListenPort = (int)_portBox.Value;
                    _store.Save();
                }
                _server = server;
                UpdateDiscovery();
                _startButton.Text = "Остановить";
                _controllerMode.Enabled = _targetMode.Enabled = false;
                SetStatus(server.TrustedOnly ? "Ожидание сохранённого ПК." : "Ожидание подключения. Код действует 5 минут.", false);
            }
            catch (Exception ex)
            {
                server.Dispose();
                _server = null;
                SetStatus("Не удалось запустить приём. " + ex.Message, true);
            }
        }


        private void StopController()
        {
            if(_clipboardCheck.Checked) _clipboardCheck.Checked=false;
            if (_hooks != null) _hooks.Dispose();
            _hooks = null;
            if (_screens.Find(_controller) != null) _draft = _screens.Find(_controller).Device.Layout.Copy();
            CloseGroup();
            if (_controller != null) _controller.Dispose();
            _controller = null;
            _activeDevice = null;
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
                Post(delegate { SetStatus(message, error); });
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
            ClipboardSession session = CurrentClipboard;
            if (session != null) session.SetLocal(_clipboardCheck.Checked && CanClipboard());
            BindTransfers();
            UpdateDashboard();
            if (_trayIcon == null) return;
            bool connected = (_controller != null && _controller.IsConnected) ||
                (_server != null && _server.IsClientConnected);
            string hint = connected ? "LanHandoff — устройство подключено" : "LanHandoff — нет подключения";
            if (_trayIcon.Text != hint) _trayIcon.Text = hint;
        }

        private ContextMenuStrip NewPopupMenu()
        {
            var menu = new ContextMenuStrip();
            // Closed fires inside SetVisibleCore, before WinForms finishes reparenting
            // the dropdown. Dispose on the next turn of the main window's message loop.
            menu.Closed += delegate
            {
                Post(delegate { if (!menu.IsDisposed && !menu.Visible) menu.Dispose(); });
            };
            return menu;
        }

        private ContextMenuStrip CreateTrayMenu()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            ToolStripMenuItem open = new ToolStripMenuItem("Открыть LanHandoff");
            open.Font = new Font(open.Font, FontStyle.Bold);
            open.Click += delegate { Post(ShowFromTray); };
            ToolStripMenuItem exit = new ToolStripMenuItem("Выйти");
            exit.Click += delegate
            {
                Post(delegate
                {
                    _allowExit = true;
                    Close();
                });
            };
            menu.Items.Add(open);
            _trayGame = new ToolStripMenuItem("Приостановить переходы");
            _trayGame.Click += delegate { _game.Checked = !_game.Checked; };
            menu.Items.Add(_trayGame);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(exit);
            return menu;
        }

        private void BuildTrayIcon()
        {
            _trayIcon = new NotifyIcon();
            _trayIcon.Icon = _brandIcon;
            _trayIcon.Text = "LanHandoff — нет подключения";
            _trayIcon.ContextMenuStrip = CreateTrayMenu();
            _trayIcon.Visible = true;
            _trayIcon.DoubleClick += delegate { Post(ShowFromTray); };
        }

        private void OnWindowSize(int state)
        {
            const int Restored = 0, Minimized = 1, Maximized = 2;
            if (_allowExit || !Visible || Disposing || IsDisposed) return;
            if (state == Restored) _restoreState = FormWindowState.Normal;
            if (state == Maximized) _restoreState = FormWindowState.Maximized;
            if (state != Minimized) return;

            // Let WinForms finish processing WM_SIZE. A quick restore can supersede this request.
            Post(delegate
            {
                if (WindowState == FormWindowState.Minimized) HideToTray();
            });
        }

        private void HideToTray()
        {
            if (_allowExit || !Visible || Disposing || IsDisposed) return;
            // Hide already removes the taskbar button. Changing ShowInTaskbar here
            // would recreate the native window and can re-enter Resize during WM_CREATE.
            Hide();
            if (!_trayHintShown && _trayIcon != null)
            {
                _trayHintShown = true;
                _trayIcon.BalloonTipTitle = "LanHandoff продолжает работать";
                _trayIcon.BalloonTipText = "Чтобы завершить работу, выберите «Выйти» в меню значка.";
                _trayIcon.ShowBalloonTip(3500);
            }
        }

        private void ShowFromTray()
        {
            if (_allowExit || Disposing || IsDisposed) return;
            if (_small != null && !_small.IsDisposed)
            {
                _small.Close(); // FormClosed restores the main window.
                return;
            }
            // A hidden WinForms window may still be iconic in Windows after setting
            // WindowState. Show the existing handle first, then restore its saved state.
            var state = _restoreState;
            if (!Visible) Show();
            if (WindowState == FormWindowState.Minimized) WindowState = state;
            Activate();
        }


        private ClipboardSession CurrentClipboard
        {
            get
            {
                if (_controller != null) return _controller.Clipboard;
                return _server == null ? null : _server.Clipboard;
            }
        }

        private bool _listening, _clipboardRetry;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark=LightMode?0:1;
            NativeMethods.DwmSetWindowAttribute(Handle,20,ref dark,sizeof(int));
            _listening = NativeMethods.AddClipboardFormatListener(Handle);
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            if (_listening) NativeMethods.RemoveClipboardFormatListener(Handle);
            _listening = false;
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message message)
        {
            const int WM_SIZE = 0x0005, WM_CLIPBOARDUPDATE = 0x031D;
            const int WM_SYSCOMMAND = 0x0112, SC_MINIMIZE = 0xF020;
            // The title-bar command can go straight to the tray without animating
            // through an iconic window. WM_SIZE still covers a system-initiated minimize.
            if (message.Msg == WM_SYSCOMMAND && (message.WParam.ToInt64() & 0xfff0) == SC_MINIMIZE)
            {
                HideToTray();
                message.Result = IntPtr.Zero;
                return;
            }
            if (message.Msg == WM_CLIPBOARDUPDATE && _clipboardCheck != null) Post(CheckClipboard);
            base.WndProc(ref message);
            if (message.Msg == WM_SIZE) OnWindowSize(message.WParam.ToInt32());
            if(message.Msg==0x218 && message.WParam.ToInt32()==4)
            {
                if(_hooks!=null) _hooks.DeactivateRemote();
                if(_server!=null) _server.ResetInput();
            }
            if(_store!=null && (message.Msg==0x7E || (message.Msg==0x218 && (message.WParam.ToInt32()==18 || message.WParam.ToInt32()==7))))
                Post(NetworkChanged);
        }

        private void CheckClipboard()
        {
            _clipboardRetry = false;
            if(!CanClipboard() || (!_clipboardCheck.Checked && !_offerOnCopy)) return;
            if(PrivateClipboard())
            {
                _lastOffer=NativeMethods.GetClipboardSequenceNumber();
                if(CurrentClipboard!=null) CurrentClipboard.MarkHandled(_lastOffer);
                return;
            }
            if (OfferClipboard(false)) return;
            if (!_clipboardCheck.Checked) return;
            ClipboardSession session = CurrentClipboard;
            if (session == null) return;
            uint sequence = NativeMethods.GetClipboardSequenceNumber();
            if (!session.HasChange(sequence)) return;
            try
            {
                if (!Clipboard.ContainsText(TextDataFormat.UnicodeText))
                {
                    session.MarkHandled(sequence);
                    return;
                }
                string text = Clipboard.GetText(TextDataFormat.UnicodeText);
                if (sequence != NativeMethods.GetClipboardSequenceNumber() || session != CurrentClipboard) return;
                if (Encoding.UTF8.GetByteCount(text) > WireProtocol.MaxClipboardBytes)
                    SetStatus("Буфер обмена не передан. Текст превышает 512 КБ.", true);
                else if (_controller != null) _controller.SendClipboardText(text);
                else if (_server != null) _server.SendClipboardText(text, session);
                session.MarkHandled(sequence);
            }
            catch (ExternalException)
            {
                _clipboardRetry = true;
            }
        }

        private void ReceiveClipboardText(ClipboardSession source, string text)
        {
            object consent = source == null ? null : source.Consent;
            if (consent == null) return;
            Post(delegate
            {
                if (!CanClipboard() || PrivateClipboard() || !_clipboardCheck.Checked || source != CurrentClipboard || source.Consent != consent) return;
                try
                {
                    if (string.IsNullOrEmpty(text)) Clipboard.Clear();
                    else Clipboard.SetText(text, TextDataFormat.UnicodeText);
                    source.MarkHandled(NativeMethods.GetClipboardSequenceNumber());
                }
                catch (ExternalException)
                {
                    SetStatus("Буфер обмена занят другим приложением. Текст не применён.", true);
                }
            });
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

            if (_beacon != null) _beacon.Dispose();
            DisposeDrop();
            if (_clipboardTimer != null) _clipboardTimer.Stop();
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                var menu = _trayIcon.ContextMenuStrip;
                _trayIcon.ContextMenuStrip = null;
                _trayIcon.Dispose();
                if (menu != null) menu.Dispose();
                _trayIcon = null;
            }
            StopController();
            if (_server != null) _server.Dispose();
            _server = null;
            if(_store!=null)
            {
                _store.Prefs.Controller.Resume.Clear(true);
                foreach(Device peer in _store.Devices) peer.Options.Resume.Clear(true);
            }
            ReleaseDesignResources();
            ApplyUpdateOnExit();
        }
    }

    internal static class NativeMethods
    {
        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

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

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool AddClipboardFormatListener(IntPtr window);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RemoveClipboardFormatListener(IntPtr window);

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
