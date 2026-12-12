using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Net;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private DeviceStore _store;
        private LocalDiscovery _beacon;
        private CheckBox _remember;
        private AppButton _find, _options;
        private bool _retry;
        private DateTime _next;
        private Device _activeDevice;

        private static Button ToolButton(string caption, int width)
        {
            return new AppButton(caption) { Width = width, Height = 36 };
        }

        private void LoadProfile()
        {
            try
            {
                _store = new DeviceStore(Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "LanHandoff"));
                ApplyPalette(_store.Light, _store.AccentIndex);
                _loading = true;
                _game.Checked = _store.Game;
                _fullGuard.Checked = _store.Fullscreen;
                _loading = false;
                _trayGame.Checked = _game.Checked;
                _remember.Checked = _store.HasController || _store.Devices.Count > 0;
                _portBox.Value = _store.ListenPort;
                if (_store.Receiver) _targetMode.Checked = true;
                else SelectDevice(_store.Devices.Find(x => x.Pin == _store.Preferred));
                _retry = _store.Automatic;
                UpdateTrayStatus();
                if (_store.AutoUpdate) CheckUpdates(null);
                if(!_store.Devices.Exists(x=>x.Options.Restore))
                {
                    var previous=_store.Devices.Find(x=>x.Pin==_store.Preferred);
                    if(previous!=null) previous.Options.Restore=true;
                }
                if (_retry && _store.Receiver && _store.HasController)
                {
                    _retry = false;
                    StartTargetClicked(this, EventArgs.Empty);
                }
            }
            catch (Exception ex)
            {
                _store = null;
                _remember.Enabled = _options.Enabled = false;
                SetStatus("Профиль недоступен. " + ex.Message, true);
            }
        }

        private void SelectDevice(Device device)
        {
            if (device == null || _connecting || _controller != null || _server != null) return;
            _controllerMode.Checked = true;
            _ipBox.Text = device.Host;
            _portBox.Value = device.Port;
            _codeBox.Clear();
            _remember.Checked = device.Secret != null;
            if (device.Secret != null)
            {
                _draft = device.Layout.Copy();
                _draftSide = device.Side;
                _map.Invalidate();
            }
            SetStatus(device.Secret == null ? "Введите код со второго ПК." : "Пара сохранена. Код не нужен.", false);
        }

        private Device SavedDevice()
        {
            if (_store == null || !_remember.Checked || _codeBox.Text.Trim().Length > 0) return null;
            return _store.Devices.Find(x => x.Host == _ipBox.Text.Trim() && x.Port == _portBox.Value);
        }

        private void ShowDevices()
        {
            ContextMenuStrip menu = new ContextMenuStrip();
            if (_store != null)
                foreach (Device device in _store.Devices)
                {
                    Device item = device;
                    menu.Items.Add("Сохранён  ·  " + item, null, delegate { SelectDevice(item); });
                }
            menu.Items.Add("Поиск в локальной сети", null, async delegate
            {
                _find.Enabled = false;
                _find.Text = "Ищем…";
                try
                {
                    List<Device> list = await LocalDiscovery.Find();
                    if (IsDisposed || _controller != null || _server != null || _connecting) return;
                    if (list.Count == 0)
                    {
                        SetStatus("Нет объявлений. Введите IP или включите обнаружение на втором ПК.", true);
                        return;
                    }
                    ContextMenuStrip results = new ContextMenuStrip();
                    foreach (Device d in list)
                    {
                        Device item = d;
                        results.Items.Add(item.ToString(), null, delegate
                        {
                            Device existing = _store == null ? null : _store.Devices.Find(x => x.Host == item.Host && x.Port == item.Port);
                            SelectDevice(existing ?? item);
                        });
                    }
                    results.Closed += delegate { results.Dispose(); };
                    results.Show(_find, 0, _find.Height);
                }
                catch (Exception ex) { SetStatus("Ошибка поиска. " + ex.Message, true); }
                finally { if (!IsDisposed) { _find.Text = "Найти ПК"; UpdateDashboard(); } }
            });
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(_find, 0, _find.Height);
        }

        private int _retryIndex;
        private DateTime _addressCheck;
        private bool _discovering;
        private readonly List<Device> _hints=new List<Device>();

        private void NetworkChanged()
        {
            _next=_addressCheck=DateTime.MinValue;
            _monitors=Placement.Monitors();
            if(_hooks!=null) _hooks.DeactivateRemote();
            _map.Invalidate();
            UpdateDiscovery();
        }

        protected override void OnSystemColorsChanged(EventArgs e)
        {
            base.OnSystemColorsChanged(e);
            _addressCheck=DateTime.MinValue;
        }

        private async void AutoTick()
        {
            if(_store==null) return;
            if(DateTime.UtcNow>=_addressCheck)
            {
                _addressCheck=DateTime.UtcNow.AddSeconds(8);
                string ip=GetPreferredLocalIPv4();
                if(_localIp.Text!=ip) { _localIp.Text=ip; UpdateDiscovery(); }
            }
            if (!_retry || !_store.Automatic || _store.Receiver || _connecting || _joining!=null ||
                _server!=null || !_controllerMode.Checked || _screens.Count>=4 || DateTime.UtcNow<_next || _discovering) return;
            var missing=_store.Devices.FindAll(d=>d.Options.Restore && !_screens.Contains(d));
            if(missing.Count==0) return;
            _next=DateTime.UtcNow.AddSeconds(4);
            Device peer=missing[(_retryIndex++ & int.MaxValue)%missing.Count];
            Device hint=_hints.Find(d=>d.Pin==peer.Pin && d.Port==peer.Port);
            JoinScreen(peer,peer.Side,hint==null?peer.Host:hint.Host);
            _discovering=true;
            try
            {
                var hints=await LocalDiscovery.Find();
                _hints.Clear(); _hints.AddRange(hints);
            }
            catch(System.Net.Sockets.SocketException) { _hints.Clear(); }
            finally { _discovering=false; }
        }

        private void LogEvent(string message)
        {
            if(_store==null) return;
            lock(_store)
            {
                var events=_store.Prefs.Events;
                events.Insert(0,DateTime.Now.ToString("dd.MM HH:mm:ss")+"    "+message);
                if(events.Count>100) events.RemoveAt(100);
                try { _store.Save(); } catch(System.IO.IOException) { }
                catch(UnauthorizedAccessException) { }
            }
        }

        private static string Shortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup), "LanHandoff.lnk"); }
        }

        private static void SetStartup(bool enabled)
        {
            if (File.Exists(Shortcut) == enabled) return;
            if (!enabled) { File.Delete(Shortcut); return; }
            Type shellType = Type.GetTypeFromProgID("WScript.Shell", true);
            object shell = Activator.CreateInstance(shellType);
            object link = shellType.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod,
                null, shell, new object[] { Shortcut });
            link.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.SetProperty, null, link,
                new object[] { Application.ExecutablePath });
            link.GetType().InvokeMember("Save", System.Reflection.BindingFlags.InvokeMethod, null, link, null);
        }

        private static CheckBox Option(string text, bool value)
        {
            var toggle = new Switch(text) { Checked = value, Height=32, Margin = new Padding(0, 4, 0, 7) };
            toggle.Width = TextRenderer.MeasureText(text, toggle.Font).Width + 85;
            return toggle;
        }

        private void SettingsDialog()
        {
            if (_store == null) return;
            using (Form box = new Form { Text = "Настройки LanHandoff", StartPosition = FormStartPosition.CenterParent,
                Font = new Font("Segoe UI", 10), FormBorderStyle = FormBorderStyle.FixedDialog,
                BackColor = PanelInk, ForeColor = Ink, MinimizeBox = false, MaximizeBox = false,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ShowInTaskbar = false })
            {
                var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown,
                    WrapContents = false, Padding = new Padding(22), Dock = DockStyle.Fill };
                var draftGames = _store.Games.ConvertAll(p => p.Copy());
                var games = ToolButton("Профили игр", 155);
                games.Click += delegate { ProfileDialog(box, draftGames); };
                var light = Option("Светлая тема", _store.Light);
                int accentIndex = _store.AccentIndex;
                var accent = new AppButton("Акцент · " + AccentNames[accentIndex]) { Drop = true, Width=190, Height=34 };
                accent.Click += delegate
                {
                    Choose(accent, AccentNames, accentIndex, i => { accentIndex=i; accent.Text="Акцент · " + AccentNames[i]; });
                };
                var appearance = new FlowLayoutPanel { AutoSize=true, WrapContents=false };
                appearance.Controls.AddRange(new Control[] { light, accent });
                var pointer = Option("Выравнивать скорость мыши по разрешению экранов", _store.MatchPointer);
                var discover = Option("Объявлять адрес в локальной сети при приёме", _store.Discoverable);
                var automatic = Option("Восстанавливать сохранённую пару при запуске и обрыве", _store.Automatic);
                var startup = Option("Открывать LanHandoff при входе в Windows", File.Exists(Shortcut));
                var updates = Option("Обновлять EXE через GitHub", _store.AutoUpdate);
                var check = ToolButton("Проверить · " + Updates.Current.ToString(3), 180);
                check.Click += delegate { CheckUpdates(box); };
                var updateRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
                updateRow.Controls.AddRange(new Control[] { updates, check });
                var forget = Option("Забыть все пары и отключить восстановление", false);
                forget.Enabled = _controller == null && _server == null && !_connecting;
                int rowWidth = Math.Max(492, Math.Max(automatic.Width, pointer.Width));
                pointer.Width = discover.Width = automatic.Width = startup.Width = forget.Width = rowWidth;
                appearance.Margin = updateRow.Margin = Padding.Empty;
                light.Width = updates.Width = rowWidth - 214;
                accent.Margin = check.Margin = new Padding(24, 3, 0, 3);
                check.Width = accent.Width;
                var ok = ToolButton("Сохранить", 125);
                ((AppButton)ok).Primary=true;
                ok.DialogResult = DialogResult.OK;
                var cancel = ToolButton("Отмена", 100);
                cancel.DialogResult = DialogResult.Cancel;
                var actions = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0,10,0,0) };
                ok.Margin = new Padding(rowWidth - 395, 3, 3, 3);
                actions.Controls.AddRange(new Control[]{ games, ok, cancel });
                layout.Controls.AddRange(new Control[] { appearance, pointer, discover, automatic, startup, updateRow, forget, actions });
                box.Controls.Add(layout);
                box.CancelButton = cancel;
                if (box.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SetStartup(startup.Checked);
                    bool enableUpdates = updates.Checked && !_store.AutoUpdate;
                    _store.AutoUpdate = updates.Checked;
                    if (!_manualUpdate && !updates.Checked) _pendingUpdate = null;
                    _store.Light = light.Checked;
                    _store.AccentIndex = accentIndex;
                    ApplyPalette(_store.Light, _store.AccentIndex);
                    _store.Games = draftGames;
                    _store.MatchPointer = pointer.Checked;
                    _store.Discoverable = discover.Checked;
                    _store.Automatic = automatic.Checked;
                    if (forget.Checked && _server == null && _controller == null)
                    {
                        _store.Forget();
                        _remember.Checked = false;
                        _codeBox.Clear();
                    }
                    _store.Save();
                    _retry = _store.Automatic;
                    UpdateDiscovery();
                    SetStatus("Настройки сохранены.", false);
                    if (enableUpdates) CheckUpdates(null);
                }
                catch (Exception ex) { SetStatus("Ошибка сохранения. " + ex.Message, true); }
            }
        }

        private void UpdateDiscovery()
        {
            if (_beacon != null) _beacon.Dispose();
            _beacon = null;
            IPAddress address;
            if (_store != null && _store.Discoverable && _server != null && _server.IsRunning &&
                IPAddress.TryParse(_localIp.Text, out address))
                _beacon = new LocalDiscovery(address, (int)_portBox.Value, _server.Fingerprint);
        }
    }
}
