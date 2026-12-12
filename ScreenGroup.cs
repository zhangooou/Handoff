using System;
using System.Drawing;
using System.Collections.Generic;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed class LinkedScreen
    {
        public readonly ControllerClient Client;
        public readonly Device Device;
        public PeerPlacement Side;
        public int Number;
        public LinkedScreen(ControllerClient client, Device device, PeerPlacement side)
        {
            Client = client;
            Device = device;
            Side = side;
        }
    }

    // Owned by the UI thread, which also runs the two input callbacks.
    internal sealed partial class ScreenGroup
    {
        private readonly LinkedScreen[] _slots = new LinkedScreen[4];
        public int Count { get; private set; }
        public LinkedScreen this[int index] { get { return _slots[index]; } }
        public LinkedScreen Find(ControllerClient client)
        {
            return Array.Find(_slots, s => s != null && s.Client == client);
        }

        public LinkedScreen ByNumber(int number)
        {
            return Array.Find(_slots, s => s != null && s.Number == number);
        }

        public bool Contains(Device device)
        {
            return Array.Exists(_slots, s => s != null &&
                (device.Pin!=null && s.Device.Pin!=null ? device.Pin==s.Device.Pin :
                    device.Host==s.Device.Host && device.Port==s.Device.Port));
        }

        public void Add(LinkedScreen screen, List<Device> saved=null)
        {
            int index = (int)screen.Side;
            if (index>=0 && index<4 && _slots[index]!=null) index=Array.IndexOf(_slots,null);
            if (index < 0 || index >= 4 || Contains(screen.Device) || Find(screen.Client) != null)
                throw new InvalidOperationException("ПК уже добавлен или достигнут лимит подключений.");
            screen.Device.Side = screen.Side;
            int number=screen.Device.Options.Number;
            if(number<2 || number>5 || ByNumber(number)!=null)
            {
                // Keep a slot for a saved member that has not reconnected yet.
                int fallback=0;
                for(int n=2;n<=5;n++)
                {
                    if(ByNumber(n)!=null) continue;
                    if(fallback==0) fallback=n;
                    if(saved!=null && saved.Exists(d=>d!=screen.Device && d.Options.Restore && d.Options.Number==n)) continue;
                    fallback=n;
                    break;
                }
                number=fallback;
            }
            screen.Number=screen.Device.Options.Number=number;
            _slots[index] = screen;
            Count++;
        }

        public void Move(LinkedScreen screen, PeerPlacement side)
        {
            if (Find(screen.Client) == screen) screen.Device.Side = screen.Side = side;
        }

        public void Remove(ControllerClient client)
        {
            LinkedScreen screen = Find(client);
            if (screen == null) return;
            _slots[Index(screen)] = null;
            Count--;
        }

    }

    internal sealed partial class MainForm
    {
        private readonly ScreenGroup _screens = new ScreenGroup();
        private static readonly string[] Directions = { "Справа", "Слева", "Сверху", "Снизу" };
        private ControllerClient _joining;
        private readonly HashSet<Device> _pausedPeers=new HashSet<Device>();

        private ControllerClient NewController()
        {
            ControllerClient client = null;
            client = new ControllerClient(
                position => Post(delegate { if (_hooks != null) _hooks.ReturnFrom(client, position); }),
                text => ReceiveClipboardText(client.Clipboard, text),
                reason => Post(delegate { RemoveScreen(client, reason, true); }));
            return client;
        }

        private void SelectScreen(LinkedScreen screen)
        {
            if (screen == null || screen.Client == _controller || !screen.Client.IsConnected ||
                _screens.Find(screen.Client) != screen) return;
            // Never silently redirect a live clipboard to a different computer.
            _clipboardCheck.Checked = false;
            _controller = screen.Client;
            _activeDevice = screen.Device;
            _ipBox.Text = screen.Device.Host;
            _portBox.Value = screen.Device.Port;
            _draft = screen.Device.Layout.Copy();
            _draftSide = screen.Side;
            _map.Invalidate();
            SetStatus("Выбран " + screen.Device.Caption + ". Буфер выключен.", false);
        }

        private void RemoveScreen(ControllerClient client, string reason, bool error)
        {
            if (client == null || (_screens.Find(client) == null && client != _controller)) return;
            if (_hooks != null) _hooks.ReturnFrom(client, -1);
            var removed=_screens.Find(client);
            if(removed!=null)
            {
                if(error) removed.Device.Options.Lost();
                else if(removed.Device.Pin!=null) _pausedPeers.Add(removed.Device);
                LogEvent((error?"Потеря связи · ":"Отключён · ")+removed.Device.Caption);
            }
            _screens.Remove(client);
            client.Dispose();
            if (_screens.Count == 0) StopController();
            else if (_controller == client)
            {
                for (int i = 0; i < 4; i++)
                    if (_screens[i] != null && _screens[i].Client.IsConnected)
                    {
                        SelectScreen(_screens[i]);
                        break;
                    }
            }
            _map.Invalidate();
            SetStatus(reason, error);
        }

        private void CloseGroup()
        {
            if (_joining != null) _joining.Dispose();
            _joining = null;
            for (int i = 0; i < 4; i++)
            {
                LinkedScreen screen = _screens[i];
                if (screen == null) continue;
                _screens.Remove(screen.Client);
                screen.Client.Dispose();
            }
            _map.Invalidate();
        }

        private async void JoinScreen(Device d, PeerPlacement side, string restoreHost=null)
        {
            if (_joining != null || (_hooks == null && restoreHost==null) || _screens.Contains(d) || _screens.Count>=4) return;
            ControllerClient client = NewController();
            _joining = client;
            bool first=_hooks==null;
            if(first) { _connecting=true; _controllerMode.Enabled=_targetMode.Enabled=_connectButton.Enabled=false; }
            SetStatus("Подключение " + d.Host + "…", false);
            try
            {
                await client.ConnectAsync(restoreHost??d.Host, d.Port, null, fp => false, true, d);
                if (_joining != client || !client.IsConnected || IsDisposed || !_store.Devices.Contains(d) ||
                    (restoreHost!=null && (!_retry || !_store.Automatic || !d.Options.Restore))) return;
                if(first)
                {
                    _hooks=new InputHookManager(_screens,SetStatus);
                    _hooks.Start();
                    RefreshGuard();
                }
                if(restoreHost!=null) d.Host=restoreHost;
                if(restoreHost==null) { d.Options.Restore=true; _pausedPeers.Remove(d); }
                if(side!=d.Side) d.Layout.Free=false;
                _screens.Add(new LinkedScreen(client, d, side),_store.Devices);
                d.Options.Connected();
                d.Side = side;
                if(first) { _controllerMode.Enabled=false; SelectScreen(_screens.Find(client)); _connectButton.Text="Отключить"; }
                LogEvent((restoreHost==null?"Подключён · ":"Восстановлен · ")+d.Caption);
                _map.Invalidate();
                SetStatus("Подключён " + d.Caption + " · " + Directions[(int)side], false);
                _store.Save();
            }
            catch (Exception ex)
            {
                if (_joining == client)
                {
                    if(first && _screens.Count==0 && _hooks!=null) { _hooks.Dispose(); _hooks=null; }
                    SetStatus(ex.Message,true);
                }
            }
            finally
            {
                if (_screens.Find(client) == null) client.Dispose();
                if (_joining == client) _joining = null;
                if(first) { _connecting=false; if(!IsDisposed){ _controllerMode.Enabled=_targetMode.Enabled=_controller==null; _connectButton.Enabled=true; } }
                if (!IsDisposed) UpdateTrayStatus();
            }
        }

        private void ScreenMenu()
        {
            var menu = new ContextMenuStrip();
            for (int i = 0; i < 4; i++)
            {
                LinkedScreen screen = _screens[i];
                if (screen == null) continue;
                var row = new ToolStripMenuItem(Directions[(int)screen.Side] + "  ·  " + screen.Device + "  ·  " + screen.Client.Quality) { Checked = screen.Client == _controller };
                if (screen.Client != _controller)
                    row.DropDownItems.Add("Выбрать для буфера и файлов", null, delegate { SelectScreen(screen); });
                row.DropDownItems.Add("Отключить до перезапуска", null, delegate
                {
                    if (_screens.Count == 1) _retry = false;
                    RemoveScreen(screen.Client, "Отключён " + screen.Device.Host, false);
                });
                menu.Items.Add(row);
            }
            menu.Items.Add(new ToolStripSeparator());
            bool any = false;
            if (_store != null && _screens.Count < 4)
                foreach (Device device in _store.Devices)
                {
                    if (_screens.Contains(device)) continue;
                    Device d = device;
                    var add = new ToolStripMenuItem("Добавить  ·  " + d);
                    for (int i = 0; i < 4; i++)
                    {
                        PeerPlacement side = (PeerPlacement)i;
                        add.DropDownItems.Add(Directions[i], null, delegate { JoinScreen(d, side); });
                    }
                    menu.Items.Add(add);
                    any = true;
                }
            if (!any) menu.Items.Add(_screens.Count == 4 ? "Подключено четыре ПК" : "Сначала сохраните ещё одну пару").Enabled = false;
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(_find, 0, _find.Height);
        }
    }
}
