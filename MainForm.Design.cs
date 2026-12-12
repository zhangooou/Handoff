using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private static readonly Color Canvas = Color.FromArgb(239, 243, 251);
        private static readonly Color Ink = Color.FromArgb(24, 33, 61);
        private static readonly Color Muted = Color.FromArgb(84, 96, 124);
        private static readonly Color Line = Color.FromArgb(217, 225, 241);
        private static readonly Color InputFill = Color.FromArgb(246, 248, 253);
        private static readonly Color Accent = Color.FromArgb(53, 73, 200);
        private static readonly Color AccentTint = Color.FromArgb(235, 239, 255);
        private static readonly Color ErrorInk = Color.FromArgb(162, 45, 65);
        private static readonly Color LiveInk = Color.FromArgb(0, 109, 92);
        private const string NoCode = "— — —";

        private RadioButton _controllerMode, _targetMode;
        private Panel _controllerGroup, _targetGroup, _viewport, _page;
        private TableLayoutPanel _layout, _sidebar;
        private Panel _body;
        private Button _fullscreenButton;
        private bool _fullscreen, _arranging;
        private Rectangle _windowBounds;
        private FormWindowState _windowState;
        private FormBorderStyle _windowBorder;
        private Surface _workspace;
        private TextBox _ipBox, _codeBox;
        private NumericUpDown _portBox, _receivePortBox;
        private readonly RadioButton[] _placementButtons = new RadioButton[4];
        private Label _placementHint, _receiveHint, _controllerFooter, _targetFooter;
        private MotionTitle _controllerTitle, _targetTitle;
        private Label _connectionHelp;
        private ActionButton _connectButton, _startButton;
        private Label _localIp, _pairingCode, _statusLabel, _stateLabel;
        private CheckBox _clipboardCheck;
        private Label _clipboardHint;
        private ToolTip _toolTips;
        private Icon _brandIcon;
        private bool _connecting, _statusError;
        private bool? _compactLayout, _displayedTarget;

        private void BuildInterface()
        {
            AutoScaleDimensions = new SizeF(96F, 96F);
            AutoScaleMode = AutoScaleMode.Dpi;
            BackColor = Canvas;
            Font = SystemFonts.MessageBoxFont;
            _brandIcon = CreateBrandIcon();
            Icon = _brandIcon;
            _toolTips = new ToolTip();

            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            _viewport = new BufferedPanel { Dock = DockStyle.Fill, AutoScroll = true };
            Controls.Add(_viewport);
            _page = new BufferedPanel { Dock = DockStyle.Top };
            _viewport.Controls.Add(_page);
            _layout = Grid();
            _layout.Dock = DockStyle.None;
            _layout.Padding = new Padding(22, 20, 22, 12);
            Heights(_layout, 102, 78, 466, 48, 28);
            _page.Controls.Add(_layout);
            _layout.Controls.Add(BuildHero(), 0, 0);
            _layout.Controls.Add(BuildRolePicker(), 0, 1);

            _body = new BufferedPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            _layout.Controls.Add(_body, 0, 2);
            _workspace = new Surface(Color.White, Line, 18);
            _body.Controls.Add(_workspace);
            _controllerGroup = BuildControllerView();
            _targetGroup = BuildTargetView();
            _workspace.Controls.AddRange(new Control[] { _controllerGroup, _targetGroup });
            _sidebar = BuildSidebar();
            _sidebar.Dock = DockStyle.None;
            _body.Controls.Add(_sidebar);
            UpdatePlacementHint();
            _portBox.ValueChanged += delegate { _receivePortBox.Value = _portBox.Value; };
            _receivePortBox.ValueChanged += delegate { _portBox.Value = _receivePortBox.Value; };

            Label footer = Copy("TLS 1.2  ·  Используйте только доверенную локальную сеть", 8.5f, Muted);
            footer.TextAlign = ContentAlignment.BottomLeft;
            _layout.Controls.Add(DeviceBar(), 0, 3);
            _layout.Controls.Add(footer, 0, 4);
            _controllerMode.CheckedChanged += delegate { UpdateMode(); };
            _targetMode.CheckedChanged += delegate { UpdateMode(); };
            UpdateMode();

            ClientSize = new Size(990, 758);
            MinimumSize = new Size(560, 460);
            _viewport.SizeChanged += delegate { ArrangeDashboard(); };
            _page.SizeChanged += delegate { ArrangeDashboard(); };
            _body.SizeChanged += delegate { ArrangeWorkspace(); };
            ArrangeDashboard();
        }

        private Control BuildHero()
        {
            HeroSurface hero = new HeroSurface { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, 14) };
            TableLayoutPanel copy = Grid();
            copy.BackColor = Color.Transparent;
            copy.Padding = new Padding(68, 9, 20, 8);
            Heights(copy, 40, 25);
            copy.Controls.Add(Copy("LanHandoff", 23f, Color.White, true));
            copy.Controls.Add(Copy("До четырёх удалённых ПК  ·  Версия 2.0", 10f, Color.FromArgb(218, 228, 255)));
            _fullscreenButton = new FullscreenButton();
            _fullscreenButton.Click += delegate { ToggleFullscreen(); };
            hero.Controls.Add(copy);
            hero.Controls.Add(_fullscreenButton);
            _fullscreenButton.BringToFront();
            hero.Layout += delegate
            {
                float scale = hero.Height / 118f;
                int size = Math.Max(24, (int)Math.Round(36 * scale));
                int inset = (int)Math.Round(14 * scale);
                _fullscreenButton.SetBounds(hero.ClientSize.Width - size - inset, inset, size, size);
            };
            UpdateFullscreenButton();
            return hero;
        }

        private Control BuildRolePicker()
        {
            TableLayoutPanel roles = Grid(50, 50);
            roles.Margin = new Padding(0, 0, 0, 14);
            _controllerMode = new ChoiceButton("Основной компьютер", "Управлять вторым ПК", 1) { Checked = true };
            _targetMode = new ChoiceButton("Второй компьютер", "Принимать управление", 2);
            _controllerMode.Margin = new Padding(0, 0, 7, 0);
            _targetMode.Margin = new Padding(7, 0, 0, 0);
            roles.Controls.Add(_controllerMode, 0, 0);
            roles.Controls.Add(_targetMode, 1, 0);
            return roles;
        }

        private Panel BuildControllerView()
        {
            TableLayoutPanel view = WorkspaceGrid("Подключить второй ПК", "Введите адрес и код, которые показывает второй компьютер.", out _controllerTitle);
            _connectionHelp = (Label)view.GetControlFromPosition(0, 1);
            TableLayoutPanel fields = Grid(47, 30, 23);
            _ipBox = NewEntry("IP-адрес второго ПК", "например, 192.168.1.24");
            _codeBox = NewEntry("Код сопряжения", "6 цифр");
            _codeBox.MaxLength = 6;
            _portBox = NewPort();
            fields.Controls.Add(Field("IPv4-АДРЕС", EntrySurface(_ipBox), 12), 0, 0);
            fields.Controls.Add(Field("КОД", EntrySurface(_codeBox), 12), 1, 0);
            fields.Controls.Add(Field("TCP-ПОРТ", EntrySurface(_portBox), 0), 2, 0);
            view.Controls.Add(fields, 0, 3);

            view.Controls.Add(Copy("Расположение экранов", 10f, Ink, true), 0, 5);
            TableLayoutPanel placement = Grid(25, 25, 25, 25);
            string[] directions = { "→ Справа", "← Слева", "↑ Сверху", "↓ Снизу" };
            // The four choices follow PeerPlacement's enum order.
            for (int i = 0; i < directions.Length; i++)
            {
                RadioButton direction = new ChoiceButton(directions[i], null, 0);
                direction.Margin = new Padding(0, 4, i == directions.Length - 1 ? 0 : 6, 0);
                direction.Checked = i == 0;
                direction.CheckedChanged += delegate { UpdatePlacementHint(); };
                _placementButtons[i] = direction;
                placement.Controls.Add(direction, i, 0);
            }
            _map = new MonitorLayout { Group = _screens, SelectPeer = SelectScreen, Choose = side => _placementButtons[(int)side].Checked = true };
            view.Controls.Add(_map, 0, 6);
            view.Controls.Add(placement, 0, 7);
            _placementHint = Copy(string.Empty, 9f, Muted);
            view.Controls.Add(_placementHint, 0, 8);

            _connectButton = new ActionButton("Подключить");
            _connectButton.Click += ConnectClicked;
            view.Controls.Add(ActionRow(_connectButton, out _controllerFooter), 0, 9);
            return view;
        }

        private Panel BuildTargetView()
        {
            TableLayoutPanel view = WorkspaceGrid("Принять управление", "Запустите приём и введите эти данные на основном ПК.", out _targetTitle);
            TableLayoutPanel fields = Grid(47, 30, 23);
            _localIp = Copy(GetPreferredLocalIPv4(), 12f, Ink, true);
            _localIp.AutoEllipsis = true;
            _localIp.TextAlign = ContentAlignment.MiddleLeft;
            _toolTips.SetToolTip(_localIp, _localIp.Text);
            _pairingCode = Copy(NoCode, 14f, Accent, true);
            _receivePortBox = NewPort();
            fields.Controls.Add(Field("IPv4 ЭТОГО ПК", Readout(_localIp, InputFill), 12), 0, 0);
            fields.Controls.Add(Field("КОД", Readout(_pairingCode, AccentTint), 12), 1, 0);
            fields.Controls.Add(Field("TCP-ПОРТ", EntrySurface(_receivePortBox), 0), 2, 0);
            view.Controls.Add(fields, 0, 3);

            Surface note = new Surface(AccentTint, Color.Transparent, 11) { Dock = DockStyle.Fill, Margin = new Padding(0, 3, 0, 6), Padding = new Padding(12, 5, 12, 5) };
            _receiveHint = Copy("Код сопряжения появится после запуска приёма.", 9.5f, Accent);
            note.Controls.Add(_receiveHint);
            view.Controls.Add(note, 0, 5);
            view.SetRowSpan(note, 4);

            _startButton = new ActionButton("Начать приём");
            _startButton.Click += StartTargetClicked;
            view.Controls.Add(ActionRow(_startButton, out _targetFooter), 0, 9);
            return view;
        }

        private TableLayoutPanel BuildSidebar()
        {
            TableLayoutPanel sidebar = Grid();
            Heights(sidebar, 124, 107, 104, 131);

            var state = SidebarCard(sidebar, 0, 12, 19, 29);
            state.Controls.Add(Copy("СОСТОЯНИЕ", 8f, Muted, true));
            _stateLabel = Copy(string.Empty, 13f, Ink, true);
            state.Controls.Add(_stateLabel);
            _statusLabel = Copy(string.Empty, 9f, Muted);
            _statusLabel.AutoEllipsis = true;
            _statusLabel.TextAlign = ContentAlignment.TopLeft;
            state.Controls.Add(_statusLabel);

            var clipboard = SidebarCard(sidebar, 1, 12, 19, 31);
            clipboard.Controls.Add(Copy("БУФЕР ОБМЕНА", 8f, Muted, true));
            _clipboardCheck = new CheckBox
            {
                Text = "Синхронизировать текст", Checked = false, Dock = DockStyle.Fill,
                Margin = Padding.Empty, ForeColor = Ink, Font = new Font("Segoe UI", 9.5f), Cursor = Cursors.Hand
            };
            _clipboardCheck.CheckedChanged += delegate { UpdateTrayStatus(); };
            clipboard.Controls.Add(_clipboardCheck);
            _clipboardHint = Copy("Только новый текст · до 512 КБ", 8.5f, Muted);
            clipboard.Controls.Add(_clipboardHint);

            var shortcut = SidebarCard(sidebar, 2, 10, 19, 35);
            shortcut.Controls.Add(Copy("БЫСТРЫЙ ВОЗВРАТ", 8f, Muted, true));
            FlowLayoutPanel keys = new FlowLayoutPanel { Dock = DockStyle.Fill, Margin = Padding.Empty, WrapContents = false };
            foreach (string key in new[] { "Ctrl", "Alt", "F12" })
            {
                if (keys.Controls.Count != 0)
                    keys.Controls.Add(new Label { Text = "+", AutoSize = true, Margin = new Padding(4, 7, 4, 0), ForeColor = Muted });
                Surface cap = new Surface(InputFill, Line, 6) { Size = new Size(40, 26), Margin = new Padding(0, 4, 0, 0) };
                Label capText = Copy(key, 8.5f, Ink, true);
                capText.TextAlign = ContentAlignment.MiddleCenter;
                cap.Controls.Add(capText);
                keys.Controls.Add(cap);
            }
            shortcut.Controls.Add(keys);
            shortcut.Controls.Add(Copy("На основном компьютере", 8.5f, Muted));
            var game = SidebarCard(sidebar, 3, 0, 19, 29);
            Heights(game, 19, 30, 30, 0);
            game.Controls.Add(Copy("ИГРОВОЙ РЕЖИМ", 8f, Muted, true));
            _game = Option("Остановить переходы", false);
            _fullGuard = Option("В полном экране", false);
            _guardHint = Copy("Переходы разрешены", 8.5f, Muted);
            foreach (var check in new[] { _game, _fullGuard })
            {
                check.Dock = DockStyle.Fill;
                check.Font = new Font("Segoe UI", 9.5f);
                check.Margin = Padding.Empty;
                check.CheckedChanged += GuardChanged;
                game.Controls.Add(check);
            }
            game.Controls.Add(_guardHint);
            return sidebar;
        }

        private void ArrangeDashboard()
        {
            if (_arranging) return;
            _arranging = true;
            _viewport.SuspendLayout();
            _page.SuspendLayout();
            _layout.SuspendLayout();
            try
            {
                float scale = _layout.RowStyles[0].Height / 102f;
                // Measure the outer viewport, not the scrollbar-dependent client width, to
                // keep the breakpoint stable when the vertical scrollbar appears.
                _compactLayout = _viewport.Width < 788 * scale;
                int bodyHeight = Pixels(466, scale);
                _layout.RowStyles[2].Height = _compactLayout == true ? bodyHeight * 2 + Pixels(14, scale) : bodyHeight;
                int height = _layout.Padding.Vertical;
                foreach (RowStyle row in _layout.RowStyles) height += (int)Math.Ceiling(row.Height);
                int spareHeight = Math.Max(0, _viewport.ClientSize.Height - height);
                int top = _fullscreen ? spareHeight / 2 : 0;
                _page.Height = height + top;
                // Reserve the scrollbar gutter before laying out the page, so it does not
                // briefly squeeze or shift the controls during a window state change.
                int width = Math.Max(1, _viewport.Width - (height > _viewport.ClientSize.Height ? SystemInformation.VerticalScrollBarWidth : 0));
                int contentWidth = Math.Min(width, Pixels(1100, scale));
                _layout.SetBounds((width - contentWidth) / 2, top, contentWidth, height);
            }
            finally
            {
                _layout.ResumeLayout(true);
                _page.ResumeLayout(true);
                _viewport.ResumeLayout(true);
                _arranging = false;
            }
            ArrangeWorkspace();
            UpdateActionCaptions();
        }

        private static int Pixels(int logical, float scale) { return (int)Math.Round(logical * scale); }

        private void ArrangeWorkspace()
        {
            float scale = _layout.RowStyles[0].Height / 102f;
            int gap = Pixels(14, scale);
            int height = Pixels(466, scale);
            int width = _body.ClientSize.Width;
            if (_compactLayout == true)
            {
                _workspace.SetBounds(0, 0, width, height);
                _sidebar.SetBounds(0, height + gap, width, height);
            }
            else
            {
                int mainWidth = Math.Max(1, width - Pixels(260, scale));
                _workspace.SetBounds(0, 0, mainWidth, height);
                _sidebar.SetBounds(mainWidth + gap, 0, Math.Max(1, width - mainWidth - gap), height);
            }
        }

        private void ToggleFullscreen()
        {
            SuspendLayout();
            try
            {
                if (!_fullscreen)
                {
                    Rectangle screen = Screen.FromControl(this).Bounds;
                    _windowState = WindowState;
                    _windowBounds = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
                    _windowBorder = FormBorderStyle;
                    _fullscreen = true;
                    WindowState = FormWindowState.Normal;
                    FormBorderStyle = FormBorderStyle.None;
                    Bounds = screen;
                }
                else
                {
                    _fullscreen = false;
                    FormBorderStyle = _windowBorder;
                    Bounds = _windowBounds;
                    WindowState = _windowState;
                }
                UpdateFullscreenButton();
            }
            finally { ResumeLayout(true); }
            ArrangeDashboard();
        }

        private void UpdateFullscreenButton()
        {
            _fullscreenButton.AccessibleName = _fullscreen ? "Выйти из полноэкранного режима" : "Полноэкранный режим";
            _fullscreenButton.Tag = _fullscreen;
            _toolTips.SetToolTip(_fullscreenButton, _fullscreen ? "Выйти из полноэкранного режима (Esc)" : "Полноэкранный режим (F11)");
            _fullscreenButton.Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == (Keys.Control | Keys.V) && _transfers != null && !_ipBox.Focused && !_codeBox.Focused)
                return OfferClipboard(true);
            if (keyData == Keys.F11 || (keyData == Keys.Escape && _fullscreen))
            {
                // Ignore key repeat; holding F11 should not oscillate between modes.
                if ((msg.LParam.ToInt64() & (1L << 30)) == 0) ToggleFullscreen();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void UpdateMode()
        {
            // WinForms raises CheckedChanged for both peers as a radio group changes.
            if (!_controllerMode.Checked && !_targetMode.Checked) return;
            bool target = _targetMode.Checked;
            _controllerGroup.Visible = !target;
            _targetGroup.Visible = target;
            AcceptButton = target ? _startButton : _connectButton;
            if (_displayedTarget != target)
            {
                if (_displayedTarget.HasValue)
                {
                    _workspace.Highlight();
                    (target ? _targetTitle : _controllerTitle).AnimateIn();
                }
                _displayedTarget = target;
                SetStatus(target ? "Включите приём, чтобы получить код сопряжения." : "Введите данные второго ПК, чтобы подключиться.", false);
            }
        }

        private PeerPlacement SelectedPlacement()
        {
            for (int i = 0; i < _placementButtons.Length; i++)
                if (_placementButtons[i] != null && _placementButtons[i].Checked) return (PeerPlacement)i;
            return PeerPlacement.Right;
        }

        private void UpdatePlacementHint()
        {
            if (_placementHint == null) return;
            _map.Side = SelectedPlacement();
            _map.Invalidate();
            string[] edges = { "правый", "левый", "верхний", "нижний" };
            _placementHint.Text = "Для перехода проведите курсор через " + edges[(int)SelectedPlacement()] + " край.";
        }

        private void UpdateDashboard()
        {
            bool controllerLive = _controller != null && _controller.IsConnected;
            bool listenerOn = _server != null && _server.IsRunning;
            bool connected = controllerLive || (_server != null && _server.IsClientConnected);
            _stateLabel.Text = connected ? "●  На связи" : _connecting ? "●  Подключение…" :
                listenerOn ? "●  Ожидает ПК" : _statusError ? "●  Проверьте данные" : "○  Нет соединения";
            _stateLabel.ForeColor = connected ? LiveInk : _connecting || listenerOn ? Accent : _statusError ? ErrorInk : Ink;
            _connectButton.Primary = !controllerLive;
            _startButton.Primary = !listenerOn;
            _portBox.Enabled = !_connecting && !controllerLive && !listenerOn;
            _receivePortBox.Enabled = _portBox.Enabled;
            _ipBox.ReadOnly = _codeBox.ReadOnly = _connecting || controllerLive;
            _game.Enabled = _fullGuard.Enabled = !_targetMode.Checked;
            _map.Enabled = !_connecting;
            _controllerTitle.Text = controllerLive ? "Подключённые компьютеры" : "Подключить второй ПК";
            _connectionHelp.Text = !controllerLive ? "Введите адрес и код или выберите сохранённый ПК." :
                _screens.Count > 1 ? "Нажмите на экран, чтобы выбрать ПК для буфера и файлов." :
                "Добавьте сохранённый ПК через меню «Экраны».";
            foreach (RadioButton option in _placementButtons) option.Enabled = !_connecting && !controllerLive;
            ClipboardSession clipboard = CurrentClipboard;
            _clipboardHint.Text = !_clipboardCheck.Checked ? "Только новый текст · до 512 КБ" :
                clipboard == null ? "Ожидание подключения" :
                clipboard.Enabled ? "Обмен включён · до 512 КБ" : "Включите на обоих ПК";
            if (_find.Text != "Ищем…") _find.Text = controllerLive ? "Экраны" : "Найти ПК";
            _find.Enabled = _find.Text != "Ищем…" && !_connecting && _server == null && _joining == null;
            if (_screens.Count > 1)
            {
                _stateLabel.Text = "●  На связи · " + _screens.Count;
                _connectButton.Text = "Отключить все";
                _placementHint.Text = "Буфер и файлы · " + _ipBox.Text + "    Выбран синий экран.";
            }
            else if (controllerLive) _connectButton.Text = "Отключить";
            if (_screens.Count <= 1 && _placementHint.Text.StartsWith("Буфер и файлы")) UpdatePlacementHint();
            _remember.Enabled = _store != null && !_connecting && _server == null && _controller == null;
            _options.Enabled = _store != null && !_connecting;
            string code = listenerOn ? _server.PairingCode : null;
            _pairingCode.Text = code ?? NoCode;
            if (!listenerOn) _receiveHint.Text = "Код сопряжения появится после запуска приёма.";
            else if (_server.IsClientConnected) _receiveHint.Text = "Управление подключено. Чтобы завершить сеанс, остановите приём.";
            else if (_server.TrustedOnly) _receiveHint.Text = "Приём только для сохранённого ПК. Для новой пары остановите приём и забудьте прежнюю в настройках.";
            else if (code == null)
            {
                _stateLabel.Text = "●  Нужен новый код";
                _stateLabel.ForeColor = ErrorInk;
                _receiveHint.Text = "Код истёк или исчерпаны 5 попыток. Остановите и снова запустите приём.";
            }
            else _receiveHint.Text = "Сверьте отпечаток на основном ПК перед подключением.\n" + _server.Fingerprint;
            UpdateActionCaptions();
        }

        private void UpdateActionCaptions()
        {
            bool compact = _compactLayout == true;
            _controllerFooter.Text = compact ? _statusLabel.Text : "Мышь и клавиатура";
            _targetFooter.Text = compact ? _statusLabel.Text : "Входящее подключение";
            _controllerFooter.ForeColor = _targetFooter.ForeColor = compact ? _statusLabel.ForeColor : Muted;
        }

        private void ReleaseDesignResources()
        {
            _toolTips.Dispose();
            Icon = null;
            _brandIcon.Dispose();
        }

        private static TableLayoutPanel Grid(params float[] columns)
        {
            TableLayoutPanel grid = new BufferedGrid { Dock = DockStyle.Fill, Margin = Padding.Empty, ColumnCount = Math.Max(1, columns.Length), RowCount = 1 };
            if (columns.Length == 0) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            foreach (float column in columns) grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, column));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            return grid;
        }

        private static void Heights(TableLayoutPanel grid, params int[] heights)
        {
            grid.RowStyles.Clear();
            grid.RowCount = heights.Length;
            foreach (int height in heights)
                grid.RowStyles.Add(height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.Absolute, height));
        }

        private static Label Copy(string text, float size, Color color, bool bold = false)
        {
            return new Label
            {
                Text = text, Font = new Font("Segoe UI", size, bold ? FontStyle.Bold : FontStyle.Regular), ForeColor = color,
                BackColor = Color.Transparent, Dock = DockStyle.Fill, Margin = Padding.Empty, TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };
        }

        private static TableLayoutPanel WorkspaceGrid(string title, string description, out MotionTitle titleLabel)
        {
            TableLayoutPanel grid = Grid();
            grid.BackColor = Color.Transparent;
            grid.Padding = new Padding(20, 16, 20, 16);
            Heights(grid, 34, 30, 8, 63, 13, 22, 130, 42, 0, 46);
            titleLabel = new MotionTitle(title);
            grid.Controls.Add(titleLabel, 0, 0);
            grid.Controls.Add(Copy(description, 9.5f, Muted), 0, 1);
            return grid;
        }

        private static TableLayoutPanel SidebarCard(TableLayoutPanel parent, int row, int bottomMargin, int captionHeight, int mainHeight)
        {
            Surface surface = new Surface(Color.White, Line, 15) { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, bottomMargin) };
            TableLayoutPanel grid = Grid();
            grid.BackColor = Color.Transparent;
            grid.Padding = new Padding(15, 10, 15, 8);
            Heights(grid, captionHeight, mainHeight, 0);
            surface.Controls.Add(grid);
            parent.Controls.Add(surface, 0, row);
            return grid;
        }

        private static Control ActionRow(ActionButton button, out Label caption)
        {
            TableLayoutPanel row = Grid();
            row.ColumnCount = 2;
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 156));
            caption = Copy(string.Empty, 8.5f, Muted);
            caption.AutoEllipsis = true;
            caption.Margin = new Padding(0, 0, 10, 0);
            row.Controls.Add(caption, 0, 0);
            row.Controls.Add(button, 1, 0);
            return row;
        }

        private static Control Field(string caption, Control control, int gap)
        {
            TableLayoutPanel field = Grid();
            field.Margin = new Padding(0, 0, gap, 0);
            Heights(field, 21, 0);
            field.Controls.Add(Copy(caption, 8f, Muted, true), 0, 0);
            field.Controls.Add(control, 0, 1);
            return field;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, string text);

        private static TextBox NewEntry(string name, string cue)
        {
            const uint setCueBanner = 0x1501;
            TextBox box = new TextBox { AccessibleName = name, Font = new Font("Segoe UI", 11f), BorderStyle = BorderStyle.None, ForeColor = Ink, BackColor = InputFill };
            box.HandleCreated += delegate { SendMessage(box.Handle, setCueBanner, IntPtr.Zero, cue); };
            return box;
        }

        private static NumericUpDown NewPort()
        {
            return new NumericUpDown
            {
                AccessibleName = "TCP-порт", Font = new Font("Segoe UI", 10.5f), Minimum = 1024, Maximum = 65535, Value = 24800,
                ForeColor = Ink, BackColor = InputFill, BorderStyle = BorderStyle.None, TextAlign = HorizontalAlignment.Left
            };
        }

        private static Control EntrySurface(Control entry)
        {
            Surface field = new Surface(InputFill, Line, 9) { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(10, 0, 7, 0) };
            field.Controls.Add(entry);
            field.Layout += delegate
            {
                entry.SetBounds(field.Padding.Left, (field.ClientSize.Height - entry.Height) / 2,
                    Math.Max(1, field.ClientSize.Width - field.Padding.Horizontal), entry.Height);
            };
            field.Click += delegate { if (entry.CanFocus) entry.Focus(); };
            entry.Enter += delegate { field.Stroke = Accent; };
            entry.Leave += delegate { field.Stroke = Line; };
            return field;
        }

        private static Control Readout(Label value, Color background)
        {
            Surface surface = new Surface(background, Line, 9) { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(10, 0, 7, 0) };
            surface.Controls.Add(value);
            return surface;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyIcon(IntPtr handle);

        private static Icon CreateBrandIcon()
        {
            using (Bitmap bitmap = new Bitmap(32, 32))
            {
                using (Graphics g = Graphics.FromImage(bitmap)) BrandArtwork.DrawMark(g, new RectangleF(0, 0, 32, 32), false);
                IntPtr handle = bitmap.GetHicon();
                try
                {
                    using (Icon icon = Icon.FromHandle(handle)) return (Icon)icon.Clone();
                }
                finally { DestroyIcon(handle); }
            }
        }

        private sealed class BufferedPanel : Panel
        {
            public BufferedPanel() { DoubleBuffered = true; }
        }

        private sealed class BufferedGrid : TableLayoutPanel
        {
            public BufferedGrid() { DoubleBuffered = true; }
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SystemParametersInfo(uint action, uint parameter, out int value, uint flags);

        private static bool AnimationsEnabled()
        {
            const uint getClientAreaAnimation = 0x1042;
            int enabled;
            return !SystemInformation.HighContrast && SystemParametersInfo(getClientAreaAnimation, 0, out enabled, 0) && enabled != 0;
        }

        // Use elapsed time rather than frame counts; no repaint timer runs at rest.
        private sealed class Motion : IDisposable
        {
            private readonly Control _owner;
            private readonly Timer _timer;
            private readonly Stopwatch _clock = new Stopwatch();
            private float _from, _to;
            private int _duration;

            public float Value
            {
                get
                {
                    if (!_clock.IsRunning) return _to;
                    float left = 1f - Math.Min(1f, (float)_clock.Elapsed.TotalMilliseconds / _duration);
                    return _to + (_from - _to) * left * left * left;
                }
            }

            public Motion(Control owner)
            {
                _owner = owner;
                _timer = new Timer { Interval = 16 };
                _timer.Tick += delegate
                {
                    if (_clock.ElapsedMilliseconds >= _duration || !_owner.Visible)
                    {
                        _timer.Stop();
                        _clock.Reset();
                    }
                    _owner.Invalidate();
                };
            }

            public void MoveTo(float target, int duration = 150, float? start = null)
            {
                if (!start.HasValue && _to == target) return;
                _from = start ?? Value;
                _to = target;
                _duration = duration;
                if (_owner.Visible && _owner.IsHandleCreated && AnimationsEnabled())
                {
                    _clock.Restart();
                    _timer.Start();
                }
                else
                {
                    _clock.Reset();
                    _timer.Stop();
                }
                _owner.Invalidate();
            }

            public void Dispose() { _timer.Dispose(); }
        }

        private static Color Blend(Color from, Color to, float amount)
        {
            return Color.FromArgb((int)Math.Round(from.A + (to.A - from.A) * amount),
                (int)Math.Round(from.R + (to.R - from.R) * amount), (int)Math.Round(from.G + (to.G - from.G) * amount),
                (int)Math.Round(from.B + (to.B - from.B) * amount));
        }

        private sealed class MotionTitle : Label
        {
            private readonly Motion _entry;

            public MotionTitle(string text)
            {
                Text = text;
                Font = new Font("Segoe UI", 18f, FontStyle.Bold);
                BackColor = Color.Transparent;
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                _entry = new Motion(this);
                SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
            }

            public void AnimateIn() { _entry.MoveTo(0, 185, 1); }

            protected override void OnPaint(PaintEventArgs e)
            {
                float entry = _entry.Value;
                Rectangle box = ClientRectangle;
                box.Offset(0, (int)Math.Round(5 * entry));
                TextRenderer.DrawText(e.Graphics, Text, Font, box, Blend(Ink, Muted, entry),
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _entry.Dispose();
                base.Dispose(disposing);
            }
        }

        private class Surface : Panel
        {
            private readonly Color _fill;
            private readonly int _radius;
            private Color _stroke;
            private Motion _highlight;

            public void Highlight()
            {
                if (_highlight == null) _highlight = new Motion(this);
                _highlight.MoveTo(0, 260, 1);
            }

            public Color Stroke
            {
                get { return _stroke; }
                set { if (_stroke != value) { _stroke = value; Invalidate(); } }
            }

            public Surface(Color fill, Color stroke, int radius)
            {
                _fill = fill;
                _stroke = stroke;
                _radius = radius;
                BackColor = Color.Transparent;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                PaintTile(e.Graphics, ClientRectangle, _radius, _fill, _fill,
                    _highlight == null ? _stroke : Blend(_stroke, Accent, _highlight.Value));
                base.OnPaint(e);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && _highlight != null) _highlight.Dispose();
                base.Dispose(disposing);
            }
        }

        private sealed class FullscreenButton : Button
        {
            private bool _hover;

            public FullscreenButton()
            {
                FlatStyle = FlatStyle.Flat;
                Cursor = Cursors.Hand;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.FromArgb(47, 61, 148);
                AccessibleRole = AccessibleRole.PushButton;
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Color pane = _hover ? Color.FromArgb(80, 101, 188) : Color.FromArgb(55, 73, 155);
                e.Graphics.Clear(BackColor);
                PaintTile(e.Graphics, ClientRectangle, 8, pane, pane, Color.FromArgb(106, 128, 207));
                float arm = Width * 0.11f;
                float radius = Width * 0.22f;
                bool exit = Equals(Tag, true);
                using (Pen pen = new Pen(Color.White, Math.Max(1.4f, Width * 0.045f)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    foreach (int xDir in new[] { -1, 1 })
                    foreach (int yDir in new[] { -1, 1 })
                    {
                        float x = Width / 2f + xDir * (exit ? radius - arm : radius);
                        float y = Height / 2f + yDir * (exit ? radius - arm : radius);
                        float dx = xDir * (exit ? arm : -arm);
                        float dy = yDir * (exit ? arm : -arm);
                        e.Graphics.DrawLines(pen, new[] { new PointF(x + dx, y), new PointF(x, y), new PointF(x, y + dy) });
                    }
                }
                if (Focused && ShowFocusCues) DrawFocus(e.Graphics, ClientRectangle, Color.White, 6);
            }
        }

        private sealed class HeroSurface : Surface
        {
            public HeroSurface() : base(Color.Transparent, Color.Transparent, 18) { }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                if (Width < 4 || Height < 4) return;
                Color night = Color.FromArgb(23, 31, 72);
                Color iris = Color.FromArgb(48, 63, 153);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                RectangleF bounds = new RectangleF(0, 0, Width - 1, Height - 1);
                GraphicsState state = g.Save();
                using (GraphicsPath shape = BrandArtwork.Rounded(bounds, 18))
                using (Brush fill = new LinearGradientBrush(bounds, night, iris, 12f))
                {
                    g.FillPath(fill, shape);
                    g.SetClip(shape, CombineMode.Intersect);
                    float unit = Height / 118f;
                    g.ScaleTransform(unit, unit);
                    BrandArtwork.DrawMark(g, new RectangleF(22, 32, 46, 46), true);
                    if (Width / unit >= 740) DrawHeroDevices(g, Width / unit - 199);
                }
                g.Restore(state);
            }

            private static void DrawHeroDevices(Graphics g, float center)
            {
                using (Pen grid = new Pen(Color.FromArgb(28, 169, 193, 255)))
                using (Pen orbit = new Pen(Color.FromArgb(65, 181, 200, 255)))
                using (Pen bridge = new Pen(Color.FromArgb(176, 195, 255), 1.8f) { DashStyle = DashStyle.Dot, DashCap = DashCap.Round })
                using (GraphicsPath link = new GraphicsPath())
                {
                    for (int i = -140; i <= 180; i += 16) g.DrawLine(grid, center + i, 0, center + i, 118);
                    for (int i = 11; i < 118; i += 16) g.DrawLine(grid, center - 140, i, center + 180, i);
                    g.DrawEllipse(orbit, center - 53, -27, 137, 172);
                    g.DrawEllipse(orbit, center - 75, -43, 181, 205);
                    link.AddBezier(center - 42, 69, center - 7, 69, center - 10, 42, center + 34, 42);
                    g.DrawPath(bridge, link);
                }
                DrawScreen(g, new RectangleF(center - 112, 42, 77, 49), Color.FromArgb(168, 189, 255), Color.FromArgb(41, 56, 123));
                DrawScreen(g, new RectangleF(center + 28, 22, 79, 49), Color.FromArgb(170, 229, 249), Color.FromArgb(43, 68, 135));
                using (Brush signal = new SolidBrush(Color.FromArgb(191, 239, 255)))
                    g.FillEllipse(signal, center - 5, 51, 7, 7);
            }
        }

        private static void DrawScreen(Graphics g, RectangleF screen, Color edge, Color fill)
        {
            using (GraphicsPath frame = BrandArtwork.Rounded(screen, Math.Min(7, screen.Height / 5)))
            using (Pen outline = new Pen(edge, Math.Max(1.4f, screen.Height / 29f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            using (Brush background = new SolidBrush(fill))
            {
                g.FillPath(background, frame);
                g.DrawPath(outline, frame);
                float x = screen.Left + screen.Width / 2;
                float foot = screen.Height / 8f;
                g.DrawLine(outline, x, screen.Bottom, x, screen.Bottom + foot);
                g.DrawLine(outline, x - foot, screen.Bottom + foot, x + foot, screen.Bottom + foot);
                g.DrawLine(outline, screen.Left + screen.Width / 5f, screen.Top + screen.Height / 3f,
                    screen.Left + screen.Width / 2f, screen.Top + screen.Height / 3f);
            }
        }

        private static void PaintTile(Graphics g, Rectangle bounds, float radius, Color start, Color end, Color stroke)
        {
            if (bounds.Width < 4 || bounds.Height < 4) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF box = new RectangleF(bounds.X + 1, bounds.Y + 1, bounds.Width - 2, bounds.Height - 2);
            using (GraphicsPath shape = BrandArtwork.Rounded(box, radius))
            using (Brush fill = start == end ? (Brush)new SolidBrush(start) : new LinearGradientBrush(box, start, end, 14f))
            {
                g.FillPath(fill, shape);
                if (stroke.A > 0)
                    using (Pen border = new Pen(stroke)) g.DrawPath(border, shape);
            }
        }

        private static void DrawFocus(Graphics g, Rectangle client, Color color, float radius)
        {
            if (client.Width < 10 || client.Height < 10) return;
            RectangleF box = new RectangleF(4, 4, client.Width - 8, client.Height - 8);
            using (GraphicsPath ring = BrandArtwork.Rounded(box, radius))
            using (Pen pen = new Pen(color, 1f) { DashStyle = DashStyle.Dot }) g.DrawPath(pen, ring);
        }

        private sealed class ChoiceButton : RadioButton
        {
            private readonly string _detail;
            private readonly int _device;
            private readonly Font _detailFont;
            private readonly Motion _selection, _hover;

            public ChoiceButton(string title, string detail, int device)
            {
                Text = title;
                AccessibleName = title;
                AccessibleDescription = detail;
                _detail = detail;
                _device = device;
                _detailFont = detail == null ? null : new Font("Segoe UI", 8.5f);
                Appearance = Appearance.Button;
                FlatStyle = FlatStyle.Flat;
                Dock = DockStyle.Fill;
                Cursor = Cursors.Hand;
                Font = new Font("Segoe UI", detail == null ? 9f : 10.5f, FontStyle.Bold);
                BackColor = Canvas;
                _selection = new Motion(this);
                _hover = new Motion(this);
                SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.MoveTo(1); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.MoveTo(0); }
            protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); if (_selection != null) _selection.MoveTo(Checked ? 1 : 0); }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                float selection = _selection.Value;
                float hover = Enabled ? _hover.Value : 0;
                Color plain = _detail == null ? Color.White : Canvas;
                g.Clear(plain);
                Color fill = Blend(Blend(Color.White, InputFill, hover), AccentTint, selection);
                Color border = Blend(Blend(Line, Color.FromArgb(166, 184, 225), hover), Color.FromArgb(153, 170, 247), selection);
                Color fg = !Enabled ? Muted : Blend(Ink, Accent, selection);
                PaintTile(g, ClientRectangle, _detail == null ? 9 : 14, fill, fill, border);
                TextFormatFlags centered = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
                if (_detail == null)
                    TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg, centered);
                else
                {
                    int unit = Math.Min(44, Height * 2 / 3);
                    int top = (Height - unit) / 2;
                    Color tile = Blend(InputFill, Accent, selection);
                    PaintTile(g, new Rectangle(12, top, unit, unit), 11, tile, tile, Color.Transparent);
                    Color deviceInk = selection > 0.5f ? Color.White : Accent;
                    DrawScreen(g, new RectangleF(12 + unit * 0.23f, top + unit * 0.28f, unit * 0.54f, unit * 0.34f), deviceInk, Color.Transparent);
                    if (_device == 1)
                        using (Pen caret = new Pen(deviceInk, 1.4f)) g.DrawLine(caret, 12 + unit * 0.56f, top + unit * 0.43f, 12 + unit * 0.67f, top + unit * 0.43f);
                    int x = 12 + unit + 10;
                    int titleHeight = Font.Height;
                    int detailHeight = _detailFont.Height;
                    int y = (Height - titleHeight - detailHeight - 3) / 2;
                    TextFormatFlags left = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                    TextRenderer.DrawText(g, Text, Font, new Rectangle(x, y, Math.Max(1, Width - x - 14), titleHeight + 1), fg, left);
                    TextRenderer.DrawText(g, _detail, _detailFont, new Rectangle(x, y + titleHeight + 3, Math.Max(1, Width - x - 14), detailHeight + 1), Muted, left);
                }
                if (Focused && ShowFocusCues) DrawFocus(g, ClientRectangle, Accent, _detail == null ? 6 : 10);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    if (_detailFont != null) _detailFont.Dispose();
                    _selection.Dispose();
                    _hover.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        private sealed class ActionButton : Button
        {
            private bool _primary = true;
            private bool _pressed;
            private readonly Motion _hover;

            public bool Primary
            {
                get { return _primary; }
                set { if (_primary != value) { _primary = value; Invalidate(); } }
            }

            public ActionButton(string text)
            {
                Text = text;
                FlatStyle = FlatStyle.Flat;
                Font = new Font("Segoe UI", 10f, FontStyle.Bold);
                Dock = DockStyle.Fill;
                Margin = Padding.Empty;
                Cursor = Cursors.Hand;
                _hover = new Motion(this);
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }

            protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover.MoveTo(1); }
            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover.MoveTo(0); }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); }
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                base.OnMouseCaptureChanged(e);
                if (!Capture && _pressed) { _pressed = false; Invalidate(); }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Color start = !Enabled ? InputFill : _primary ? Blend(Accent, Color.FromArgb(37, 52, 164), _hover.Value) : Blend(InputFill, AccentTint, _hover.Value);
                Color end = Enabled && _primary ? Blend(Color.FromArgb(80, 56, 204), Color.FromArgb(65, 42, 180), _hover.Value) : start;
                Color fg = !Enabled ? Muted : _primary ? Color.White : Accent;
                Rectangle bounds = ClientRectangle;
                if (_pressed && Enabled) bounds.Inflate(-1, -1);
                e.Graphics.Clear(Color.White);
                PaintTile(e.Graphics, bounds, 11, start, end, Enabled && _primary ? Color.Transparent : Line);
                TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, fg,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (Focused && ShowFocusCues) DrawFocus(e.Graphics, ClientRectangle, fg, 8);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _hover.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
