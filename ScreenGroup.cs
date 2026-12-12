using System;
using System.Drawing;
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
    internal sealed class ScreenGroup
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
                ((device.Pin != null && device.Pin == s.Device.Pin) ||
                 (device.Host == s.Device.Host && device.Port == s.Device.Port)));
        }

        public void Add(LinkedScreen screen)
        {
            int index = (int)screen.Side;
            if (index < 0 || index >= 4 || _slots[index] != null || Contains(screen.Device) || Find(screen.Client) != null)
                throw new InvalidOperationException("Этот ПК или край уже занят.");
            screen.Number = 2;
            while (Array.Exists(_slots, item => item != null && item.Number == screen.Number)) screen.Number++;
            _slots[index] = screen;
            Count++;
        }

        public void Move(LinkedScreen screen, PeerPlacement side)
        {
            if (screen.Side == side || Find(screen.Client) != screen) return;
            LinkedScreen other = _slots[(int)side];
            _slots[(int)screen.Side] = other;
            if (other != null)
            {
                other.Device.Side = other.Side = screen.Side;
                other.Device.Layout.Offset = 0;
            }
            _slots[(int)side] = screen;
            screen.Device.Side = screen.Side = side;
        }

        public void Remove(ControllerClient client)
        {
            LinkedScreen screen = Find(client);
            if (screen == null) return;
            _slots[(int)screen.Side] = null;
            Count--;
        }

        public LinkedScreen Crossing(Rectangle bounds, Point p, int lastX, int lastY)
        {
            if (p.X >= bounds.Right - 2 && p.X > lastX && _slots[0] != null) return _slots[0];
            if (p.X <= bounds.Left + 1 && p.X < lastX && _slots[1] != null) return _slots[1];
            if (p.Y <= bounds.Top + 1 && p.Y < lastY && _slots[2] != null) return _slots[2];
            if (p.Y >= bounds.Bottom - 2 && p.Y > lastY && _slots[3] != null) return _slots[3];
            return null;
        }
    }

    internal sealed partial class MainForm
    {
        private readonly ScreenGroup _screens = new ScreenGroup();
        private static readonly string[] Directions = { "Справа", "Слева", "Сверху", "Снизу" };
        private ControllerClient _joining;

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
            SetStatus("Выбран " + screen.Device.Host + ". Буфер выключен.", false);
        }

        private void RemoveScreen(ControllerClient client, string reason, bool error)
        {
            if (client == null || (_screens.Find(client) == null && client != _controller)) return;
            if (_hooks != null) _hooks.ReturnFrom(client, -1);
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

        private async void JoinScreen(Device d, PeerPlacement side)
        {
            if (_joining != null || _hooks == null || _screens.Contains(d) || _screens[(int)side] != null) return;
            ControllerClient client = NewController();
            _joining = client;
            SetStatus("Подключение " + d.Host + "…", false);
            try
            {
                await client.ConnectAsync(d.Host, d.Port, null, fp => false, true, d);
                if (_joining != client || _hooks == null || !client.IsConnected) return;
                _screens.Add(new LinkedScreen(client, d, side));
                d.Side = side;
                _map.Invalidate();
                SetStatus("Подключён " + d.Host + " · " + Directions[(int)side], false);
                _store.Save();
            }
            catch (Exception ex)
            {
                if (_joining == client) SetStatus(ex.Message, true);
            }
            finally
            {
                if (_screens.Find(client) == null) client.Dispose();
                if (_joining == client) _joining = null;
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
                var row = new ToolStripMenuItem(Directions[i] + "  ·  " + screen.Device + "  ·  " + screen.Client.Quality) { Checked = screen.Client == _controller };
                if (screen.Client != _controller)
                    row.DropDownItems.Add("Выбрать для буфера и файлов", null, delegate { SelectScreen(screen); });
                row.DropDownItems.Add("Отключить этот ПК", null, delegate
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
                        if (_screens[i] != null) continue;
                        PeerPlacement side = (PeerPlacement)i;
                        add.DropDownItems.Add(Directions[i], null, delegate { JoinScreen(d, side); });
                    }
                    menu.Items.Add(add);
                    any = true;
                }
            if (!any) menu.Items.Add(_screens.Count == 4 ? "Все края заняты" : "Сначала сохраните ещё одну пару").Enabled = false;
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(_find, 0, _find.Height);
        }
    }
}
