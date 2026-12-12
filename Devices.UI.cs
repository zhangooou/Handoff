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
        private Button _find, _options;
        private bool _retry;
        private DateTime _next;
        private Device _activeDevice;

        private static Button ToolButton(string caption, int width)
        {
            Button b = new Button { Text = caption, Width = width, Height = 32,
                Margin = new Padding(0, 4, 8, 0), FlatStyle = FlatStyle.Flat,
                Font = new Font("Segoe UI", 9f, FontStyle.Bold), BackColor = Color.White,
                Cursor = Cursors.Hand, ForeColor = Accent, UseVisualStyleBackColor = false };
            b.FlatAppearance.BorderColor = Line;
            b.FlatAppearance.MouseOverBackColor = AccentTint;
            return b;
        }

        private FlowLayoutPanel DeviceBar()
        {
            FlowLayoutPanel bar = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _find = ToolButton("Найти ПК", 100);
            _find.Click += delegate { if (_screens.Count > 0) ScreenMenu(); else ShowDevices(); };
            _options = ToolButton("Настройки", 112);
            _options.Click += delegate { SettingsDialog(); };
            _remember = new CheckBox { Text = "Запомнить пару", AutoSize = true,
                Margin = new Padding(3, 11, 10, 0), Font = new Font("Segoe UI",9f), ForeColor = Ink };
            _toolTips.SetToolTip(_remember, "Включите на обоих ПК до подключения. Повторный вход только для сохранённой пары.");
            _share = ToolButton("Передать", 95);
            _share.Click += delegate { ShareMenu(); };
            _toolTips.SetToolTip(_share, "Файл или изображение до 32 МБ. Можно перетащить файл в окно.");
            bar.Controls.AddRange(new Control[] { _find, _options, _share, _remember });
            return bar;
        }

        private void LoadProfile()
        {
            try
            {
                _store = new DeviceStore(Path.Combine(Environment.GetFolderPath(
                    Environment.SpecialFolder.LocalApplicationData), "LanHandoff"));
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
            if (device.Secret != null) _placementButtons[(int)device.Side].Checked = true;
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

        private void AutoTick()
        {
            if (!_retry || _store == null || !_store.Automatic || _store.Receiver || _connecting ||
                _controller != null || _server != null || !_controllerMode.Checked || DateTime.UtcNow < _next) return;
            Device device = SavedDevice();
            if (device == null || device.Pin != _store.Preferred) return;
            _next = DateTime.UtcNow.AddSeconds(12);
            ConnectClicked(null, EventArgs.Empty);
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
            return new CheckBox { Text = text, Checked = value, AutoSize = true, Margin = new Padding(0, 5, 0, 9) };
        }

        private void SettingsDialog()
        {
            if (_store == null) return;
            using (Form box = new Form { Text = "Настройки LanHandoff", StartPosition = FormStartPosition.CenterParent,
                Font = new Font("Segoe UI", 10), FormBorderStyle = FormBorderStyle.FixedDialog,
                BackColor = Color.White, ForeColor = Ink, MinimizeBox = false, MaximizeBox = false,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ShowInTaskbar = false })
            {
                var layout = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown,
                    WrapContents = false, Padding = new Padding(22), Dock = DockStyle.Fill };
                var discover = Option("Объявлять адрес в локальной сети при приёме", _store.Discoverable);
                var automatic = Option("Восстанавливать сохранённую пару при запуске и обрыве", _store.Automatic);
                var startup = Option("Открывать LanHandoff при входе в Windows", File.Exists(Shortcut));
                var forget = Option("Забыть все пары и отключить восстановление", false);
                forget.Enabled = _controller == null && _server == null && !_connecting;
                var ok = ToolButton("Сохранить", 125);
                ok.DialogResult = DialogResult.OK;
                var cancel = ToolButton("Отмена", 100);
                cancel.DialogResult = DialogResult.Cancel;
                var actions = new FlowLayoutPanel { AutoSize = true, Margin = new Padding(0,10,0,0) };
                actions.Controls.AddRange(new Control[]{ ok, cancel });
                layout.Controls.AddRange(new Control[] { discover, automatic, startup, forget, actions });
                box.Controls.Add(layout);
                box.CancelButton = cancel;
                if (box.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    SetStartup(startup.Checked);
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
                _beacon = new LocalDiscovery(address, (int)_portBox.Value);
        }
    }
}
