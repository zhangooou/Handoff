using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private const string NoCode = "— — —";
        private ToolTip _toolTips;
        private Icon _brandIcon;
        private Panel _viewport, _page;
        private Sheet _nav, _canvasCard, _network, _inspector, _quick;
        private ModeButton _controllerMode, _targetMode;
        private Switch _clipboardCheck;
        private TextBox _ipBox, _codeBox;
        private NumericUpDown _portBox;
        private AppButton _connectButton, _startButton, _expand, _locate, _reset, _minus, _plus;
        private AppButton _source, _destinationDisplay, _side, _scale, _shift;
        private Label _heading, _help, _stateLabel, _statusLabel, _localIp, _pairingCode, _receiveHint,
            _networkTitle, _ipTitle, _codeTitle, _portTitle, _inspectTitle, _sourceTitle, _destinationTitle,
            _sideTitle, _scaleTitle, _shiftTitle, _quickTitle, _shortcut, _clipboardHint, _mapHint, _zoom;
        private Sheet _address, _pin, _port;
        private Label _selectedHost, _selectedInfo, _selectedNote;
        private bool _connectedView;
        private bool _connecting, _statusError, _fullscreen, _arranging;
        private Rectangle _windowBounds;
        private FormWindowState _windowState;
        private float _unit;

        private static T Add<T>(Control host, T control) where T : Control
        {
            host.Controls.Add(control);
            return control;
        }

        private static Label Caption(Control host, string text, float size, Color color, bool bold = false)
        {
            return Add(host,new Label { Text=text, ForeColor=color, Font=Face(size,bold),
                TextAlign=ContentAlignment.MiddleLeft, AutoEllipsis=true, UseMnemonic=false, BackColor=host.BackColor });
        }

        private AppButton Command(Control host,string text,string symbol,Action action,string hint=null)
        {
            var b=Add(host,new AppButton(text,symbol));
            b.Click+=delegate { action(); };
            b.AccessibleName=hint ?? text;
            if (hint!=null) _toolTips.SetToolTip(b,hint);
            return b;
        }

        private static Sheet Field(Control host,Control entry)
        {
            var field=Add(host,new Sheet(InputFill) { Radius=8 });
            entry.BackColor=InputFill; entry.ForeColor=Ink; entry.Font=Face(11);
            entry.Enter+=delegate { field.Border=Accent; field.Invalidate(); };
            entry.Leave+=delegate { field.Border=Line; field.Invalidate(); };
            field.Controls.Add(entry);
            field.Layout+=delegate { entry.SetBounds(11,(field.Height-entry.Height)/2,Math.Max(1,field.Width-20),entry.Height); };
            field.Click+=delegate { entry.Focus(); };
            return field;
        }

        private static void Placeholder(Sheet field,TextBox entry,string text)
        {
            var cue=Caption(field,text,10,Hex(0x728299));
            cue.Click+=delegate { entry.Focus(); };
            field.Layout+=delegate { cue.SetBounds(11,4,Math.Max(1,field.Width-19),field.Height-8); };
            cue.BringToFront();
            EventHandler refresh=delegate { cue.Visible=entry.TextLength==0 && !entry.Focused; };
            entry.Enter+=refresh; entry.Leave+=refresh; entry.TextChanged+=refresh;
        }

        private void BuildInterface()
        {
            AutoScaleMode=AutoScaleMode.None;
            using (var g=CreateGraphics()) _unit=Math.Max(1,g.DpiX/96f);
            BackColor=Canvas; ForeColor=Ink; Font=Face(10);
            _brandIcon=CreateBrandIcon(); Icon=_brandIcon;
            _toolTips=new ToolTip();
            ToolStripManager.Renderer=new MenuPainter();
            _viewport=Add(this,new Panel { Dock=DockStyle.Fill,AutoScroll=true });
            _page=Add(_viewport,new Panel { BackColor=Canvas,Margin=Padding.Empty });
            _page.Paint+=PaintHeader;
            Sidebar();
            _nav=Add(_page,new Sheet(PanelInk){Radius=10});
            _controllerMode=Add(_nav,new ModeButton("Управление"){Checked=true});
            _targetMode=Add(_nav,new ModeButton("Приём"));
            _options=Command(_page,"Настройки","gear",SettingsDialog);
            _share=Command(_page,"Передать","send",ShareMenu,"Файлы и изображения");
            _expand=Command(_page,"","expand",ToggleFullscreen,"Полный экран · F11");
            _heading=Caption(_page,"Расположение экранов",21,Ink,true);
            _help=Caption(_page,"Перетащите экран к нужному краю или выберите его для настройки.",10,Muted);
            _stateLabel=Caption(_page,"",10,Muted,true);
            _stateLabel.TextAlign=ContentAlignment.MiddleRight;

            _canvasCard=Add(_page,new Sheet(PanelInk));
            _map=Add(_canvasCard,new MonitorLayout(this));
            _locate=Command(_canvasCard,"Определить","identify",IdentifyDisplays);
            _reset=Command(_canvasCard,"Сбросить","reset",ResetPlacement);
            _minus=Command(_canvasCard,"","minus",delegate { _map.Zoom(-1); },"Уменьшить");
            _plus=Command(_canvasCard,"","zoom",delegate { _map.Zoom(1); },"Увеличить");
            _zoom=Caption(_canvasCard,"100%",10,Muted,true); _zoom.TextAlign=ContentAlignment.MiddleCenter;
            _zoom.Cursor=Cursors.Hand; _zoom.Click+=delegate { _map.Zoom(0); };
            _mapHint=Caption(_canvasCard,"",9,Muted);

            _network=Add(_page,new Sheet(PanelInk));
            _networkTitle=Caption(_network,"Подключение",13,Ink,true);
            _selectedHost=Caption(_network,"",16,Accent,true);
            _selectedInfo=Caption(_network,"",10,Ink);
            _selectedNote=Caption(_network,"",9,Muted);
            _ipTitle=Caption(_network,"IP-адрес",9,Muted);
            _codeTitle=Caption(_network,"Код",9,Muted);
            _portTitle=Caption(_network,"Порт",9,Muted);
            _ipBox=new TextBox { BorderStyle=BorderStyle.None, AccessibleName="IPv4-адрес" };
            _codeBox=new TextBox { BorderStyle=BorderStyle.None, MaxLength=6, AccessibleName="Код сопряжения" };
            _portBox=new NumericUpDown { BorderStyle=BorderStyle.None,Minimum=1024,Maximum=65535,Value=24800,AccessibleName="Порт" };
            _portBox.Controls[0].Visible=false;
            _address=Field(_network,_ipBox); _pin=Field(_network,_codeBox); _port=Field(_network,_portBox);
            Placeholder(_address,_ipBox,"192.168.1.24");
            Placeholder(_pin,_codeBox,"6 цифр");
            _localIp=Caption(_network,GetPreferredLocalIPv4(),11,Ink,true);
            _pairingCode=Caption(_network,NoCode,13,Accent,true);
            _receiveHint=Caption(_canvasCard,"",12,Ink,true);
            _receiveHint.TextAlign=ContentAlignment.MiddleCenter;
            _connectButton=Add(_network,new AppButton("Подключить"){Primary=true});
            _connectButton.Click+=ConnectClicked;
            _startButton=Add(_network,new AppButton("Начать приём"){Primary=true});
            _startButton.Click+=StartTargetClicked;
            _remember=Add(_network,new Switch("Запомнить пару"));
            _toolTips.SetToolTip(_remember,"Отметьте на обоих ПК до начала приёма.");
            _find=Command(_network,"Найти ПК","search",delegate { if (_screens.Count>0) ScreenMenu(); else ShowDevices(); });
            _find.Quiet=true;
            _inspector=Add(_page,new Sheet(PanelInk));
            _inspectTitle=Caption(_inspector,"Экран 2",14,Ink,true);
            _sourceTitle=Caption(_inspector,"Монитор этого ПК",9,Muted);
            _destinationTitle=Caption(_inspector,"Удалённый монитор",9,Muted);
            _sideTitle=Caption(_inspector,"Сторона",9,Muted);
            _scaleTitle=Caption(_inspector,"Размер на схеме",9,Muted);
            _shiftTitle=Caption(_inspector,"Смещение",9,Muted);
            _source=Picker("Монитор этого ПК",SourceMenu);
            _destinationDisplay=Picker("Удалённый монитор",RemoteMenu);
            _side=Picker("Сторона",SideMenu);
            _scale=Picker("Размер на схеме",ScaleMenu);
            _shift=Picker("Смещение",ShiftMenu);
            _quick=Add(_page,new Sheet(PanelInk));
            _quickTitle=Caption(_quick,"Управление",13,Ink,true);
            _clipboardCheck=Add(_quick,new Switch("Общий буфер"));
            _clipboardCheck.CheckedChanged+=delegate { UpdateTrayStatus(); };
            _clipboardHint=Caption(_quick,"",9,Muted);
            _game=Add(_quick,new Switch("Пауза переходов"));
            _fullGuard=Add(_quick,new Switch("В полном экране"));
            _game.CheckedChanged+=GuardChanged; _fullGuard.CheckedChanged+=GuardChanged;
            _guardHint=Caption(_quick,"",9,Muted);
            _statusLabel=Caption(_page,"",9.5f,Muted);
            _shortcut=Caption(_page,"Возврат    Ctrl + Alt + F12",9.5f,Muted,true);
            _shortcut.TextAlign=ContentAlignment.MiddleRight;
            _toolTips.SetToolTip(_shortcut,"Настройте переходы в разделе «Клавиши и игры».");

            _controllerMode.CheckedChanged+=delegate { UpdateMode(); };
            _targetMode.CheckedChanged+=delegate { UpdateMode(); };
            _viewport.SizeChanged+=delegate { ArrangeDashboard(); };
            MinimumSize=new Size(Px(590),Px(480));
            ClientSize=new Size(Math.Min(Px(1320),Screen.PrimaryScreen.WorkingArea.Width-32),
                Math.Min(Px(782),Screen.PrimaryScreen.WorkingArea.Height-60));
            UpdateMode();
            ArrangeDashboard();
        }

        private AppButton Picker(string name,Action action)
        {
            var button=Command(_inspector,"",null,action);
            button.AccessibleName=name;
            button.Drop=true;
            return button;
        }

        private void PaintHeader(object sender,PaintEventArgs e)
        {
            var g=e.Graphics;
            int bottom=_share==null?Px(74):_share.Bottom+Px(16);
            using(var border=new Pen(Line)) g.DrawLine(border,0,bottom,_page.Width,bottom);
        }

        private int Px(int value) { return (int)Math.Round(value*_unit); }
        private void At(Control control,int x,int y,int w,int h)
        {
            control.SetBounds(Px(x),Px(y),Px(w),Px(h));
        }

        private void ArrangeDashboard()
        {
            if (_arranging || _page==null || _shortcut==null) return;
            _arranging=true;
            _page.SuspendLayout();
            try
            {
                int vw=(int)(_viewport.Width/_unit), vh=(int)(_viewport.Height/_unit);
                int rail=vw>=1110?190:60;
                vw-=rail;
                bool narrow=vw<905;
                int margin=narrow?16:24;
                int extra=narrow?0:Math.Max(-72,Math.Min(300,vh-784));
                int mapH=364+extra;
                int navH=vw<655?118:74;
                int y=navH+100;
                int height=y+mapH+244+(narrow?568:0);
                bool scroll=height>vh;
                if (_viewport.AutoScroll!=scroll) _viewport.AutoScroll=scroll;
                if (!scroll) _page.Top=0;
                int width=Math.Min(1480,vw-(scroll?24:2));
                width=Math.Max(510,width);
                int body=width-2*margin;
                int left=narrow?body:body-325;
                int right=narrow?body:305;
                LayoutRail(rail,height);
                width+=rail; margin+=rail;
                int rx=narrow?margin:margin+left+20;
                int ry=narrow?y+mapH+208:y;
                _page.Size=new Size(Px(width),Px(height));
                _page.Left=Math.Max(0,(_viewport.ClientSize.Width-_page.Width)/2);
                At(_nav,margin,15,254,44);
                At(_controllerMode,4,4,143,36);At(_targetMode,148,4,102,36);
                int end=width-margin+rail;
                At(_expand,end-40,17,40,40);
                At(_options,end-190,17,140,40);
                At(_share,vw<655?margin:end-332,vw<655?72:17,132,40);
                At(_heading,margin,navH+15,body-183,40);
                At(_help,margin,navH+57,body,26);
                At(_stateLabel,end-175,navH+18,175,34);
                At(_canvasCard,margin,y,left,mapH);
                At(_map,9,10,left-18,mapH-78);
                At(_receiveHint,20,12,left-40,mapH-90);
                At(_locate,17,mapH-53,145,37); At(_reset,170,mapH-53,126,37);
                At(_minus,left-154,mapH-52,36,35); At(_plus,left-53,mapH-52,36,35);
                At(_zoom,left-117,mapH-52,64,35);
                At(_mapHint,306,mapH-53,Math.Max(1,left-462),37);
                At(_network,margin,y+mapH+16,left,184);
                At(_networkTitle,22,13,left-200,33); At(_find,left-153,10,135,38);
                int address=left-44-146-108-148-30;
                int code=146, port=108, button=148;
                if (left<630) {code=98;port=86;button=126;address=left-44-code-port-button-30;}
                int cx=22+address+10, px=cx+code+10, bx=px+port+10;
                At(_ipTitle,22,53,address,22); At(_codeTitle,cx,53,code,22); At(_portTitle,px,53,port,22);
                At(_address,22,79,address,42); At(_pin,cx,79,code,42); At(_port,px,79,port,42);
                At(_localIp,22,79,address,42); At(_pairingCode,cx,79,code,42);
                At(_connectButton,bx,79,button,42); At(_startButton,bx,79,button,42);
                At(_remember,22,131,177,36);
                At(_selectedHost,22,56,left-button-58,34);
                At(_selectedInfo,22,94,left-button-58,25);
                At(_selectedNote,22,133,left-46,29);
                At(_inspector,rx,ry,right,352+Math.Min(0,extra/2));
                At(_inspectTitle,21,13,right-42,34);
                int full=right-42, half=(full-10)/2;
                int trim=Math.Max(0,-extra/8);
                At(_sourceTitle,21,55-trim*1,full,20);At(_source,21,79-trim*1,full,37);
                At(_destinationTitle,21,125-trim*2,full,20);At(_destinationDisplay,21,149-trim*2,full,37);
                At(_sideTitle,21,195-trim*3,half,20);At(_side,21,219-trim*3,half,37);
                At(_scaleTitle,31+half,195-trim*3,half,20);At(_scale,31+half,219-trim*3,half,37);
                At(_shiftTitle,21,265-trim*4,full,20);At(_shift,21,289-trim*4,full,39);
                At(_quick,rx,ry+368+Math.Min(0,extra/2),right,196+Math.Min(0,extra/2));
                At(_quickTitle,21,11,full,32); At(_clipboardCheck,21,48,full,28);
                At(_clipboardHint,21,76,full,21); At(_game,21,99,full,28); At(_fullGuard,21,130,full,28);
                At(_guardHint,21,158,full,23);
                _guardHint.Visible=extra>=-28;
                At(_statusLabel,margin,height-40,body-205,35); At(_shortcut,end-197,height-40,197,35);
                _page.Invalidate();
            }
            finally { _page.ResumeLayout(true); _arranging=false; }
        }

        private void UpdateMode()
        {
            if (!_controllerMode.Checked && !_targetMode.Checked) return;
            bool receiver=_targetMode.Checked;
            _map.Visible=_connectButton.Visible=_address.Visible=_pin.Visible=_find.Visible=
                _reset.Visible=_plus.Visible=_minus.Visible=_zoom.Visible=_mapHint.Visible=!receiver;
            _startButton.Visible=_localIp.Visible=_pairingCode.Visible=_receiveHint.Visible=receiver;
            _heading.Text=receiver?"Приём управления":"Расположение экранов";
            _help.Text=receiver?"Откройте LanHandoff на основном ПК и сверьте отпечаток.":"Перетащите экран к нужному краю. Для точной настройки используйте стрелки.";
            _ipTitle.Text=receiver?"Адрес этого ПК":"IP-адрес";
            _codeTitle.Text=receiver?"Ваш код":"Код";
            AcceptButton=receiver?_startButton:_connectButton;
            SetStatus(receiver?"Запустите приём в доверенной сети.":"Введите IP и код или выберите сохранённый ПК.",false);
        }

        private void UpdateDashboard()
        {
            var active=_hooks==null?null:_hooks.Active;
            if(active!=_highlight){ _highlight=active;_map.Invalidate(); }
            bool live=_controller!=null && _controller.IsConnected;
            bool listener=_server!=null && _server.IsRunning;
            bool linked=live || (listener && _server.IsClientConnected);
            bool receiver=_targetMode.Checked;
            _stateLabel.Text=linked ? (live?"●  На связи   ·   "+_screens.Count:"●  На связи") :
                _connecting?"●  Подключение…":listener?"●  Ожидаем ПК":"○  Нет соединения";
            _stateLabel.ForeColor=linked?Accent:_statusError?ErrorInk:Muted;
            _portBox.Enabled=!_connecting && !live && !listener;
            _ipBox.ReadOnly=_codeBox.ReadOnly=_connecting || live;
            _game.Enabled=_fullGuard.Enabled=!receiver;
            _clipboardCheck.Enabled=CanClipboard();
            _map.Enabled=!_connecting;
            if (_connectedView!=live || _selectedHost.Text=="")
            {
                _connectedView=live;
                _selectedHost.Visible=_selectedInfo.Visible=_selectedNote.Visible=live;
                _ipTitle.Visible=_codeTitle.Visible=_portTitle.Visible=_port.Visible=_remember.Visible=!live;
                _address.Visible=_pin.Visible=!live && !receiver;
            }
            if (live)
            {
                _selectedHost.Text="Экран "+(Current==null?2:Current.Number)+"   ·   "+(Current==null?_ipBox.Text:Current.Device.Caption);
                _selectedInfo.Text=Dimensions(RemoteSize(Plan,Current))+"    ·    "+Directions[(int)SelectedPlacement()]+"    ·    "+_controller.Quality;
                var prefs=_store==null?new Preferences():_store.Prefs;
                _selectedNote.Text="Переход    "+Chord(prefs.KeysForScreen[(Current==null?2:Current.Number)-1]|prefs.ShortcutModifiers)+"    ·    Назад    "+Chord(prefs.KeysForScreen[0]|prefs.ShortcutModifiers);
            }
            _networkTitle.Text=receiver?"Данные для подключения":live?"Выбранный компьютер":"Подключение";
            _connectButton.Text=live?(_screens.Count>1?"Отключить все":"Отключить"):"Подключить";
            _connectButton.Primary=!live; _startButton.Primary=!listener;
            if (_find.Text!="Ищем…") _find.Text=live?"Экраны":"Найти ПК";
            _find.Enabled=_find.Text!="Ищем…" && !_connecting && _server==null && _joining==null;
            _remember.Enabled=_store!=null && !_connecting && _server==null && _controller==null;
            _options.Enabled=_store!=null && !_connecting;
            var clip=CurrentClipboard;
            _clipboardHint.Text=!CanClipboard()?"Отключён в правах устройства":!_clipboardCheck.Checked?"Текст до 512 КБ":clip==null?"Ожидание подключения":
                clip.Enabled?"Обмен включён":"Включите на обоих ПК";
            string code=listener?_server.PairingCode:null;
            _pairingCode.Text=code??NoCode;
            _receiveHint.Text=!listener?"Готов к приёму\n\nНажмите «Начать приём», чтобы получить код.":
                _server.IsClientConnected?"Соединение установлено\n\n"+_server.Quality:
                _server.TrustedOnly?"Ожидание сохранённого ПК\n\nДля новой пары остановите приём и удалите прежнюю в настройках.":
                code==null?"Код истёк. Перезапустите приём.":"Сверьте отпечаток на основном ПК\n\n"+_server.Fingerprint;
            RefreshInspector();
        }

        private void ToggleFullscreen()
        {
            if (!_fullscreen)
            {
                _windowBounds=WindowState==FormWindowState.Normal?Bounds:RestoreBounds;
                _windowState=WindowState;
                Rectangle screen=Screen.FromControl(this).Bounds;
                WindowState=FormWindowState.Normal;
                FormBorderStyle=FormBorderStyle.None;
                Bounds=screen;
            }
            else
            {
                FormBorderStyle=FormBorderStyle.Sizable;
                Bounds=_windowBounds;
                WindowState=_windowState;
            }
            _fullscreen=!_fullscreen;
        }

        protected override bool ProcessCmdKey(ref Message msg,Keys keyData)
        {
            if (keyData==(Keys.Control|Keys.V) && _transfers!=null && !_ipBox.Focused && !_codeBox.Focused)
                return OfferClipboard(true);
            if (keyData==Keys.F11 || (keyData==Keys.Escape && _fullscreen))
            {
                if ((msg.LParam.ToInt64() & (1L<<30))==0) ToggleFullscreen();
                return true;
            }
            return base.ProcessCmdKey(ref msg,keyData);
        }

        private void ReleaseDesignResources() { if(_small!=null) _small.Dispose(); foreach(var pic in _wallpapers.Values) pic.Dispose(); _toolTips.Dispose(); Icon=null; _brandIcon.Dispose(); }
        [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);
        private static Icon CreateBrandIcon()
        {
            using (Bitmap bitmap=new Bitmap(32,32))
            {
                using (Graphics g=Graphics.FromImage(bitmap)) BrandArtwork.DrawMark(g,new RectangleF(0,0,32,32),false);
                IntPtr handle=bitmap.GetHicon();
                try { using (Icon icon=Icon.FromHandle(handle)) return (Icon)icon.Clone(); }
                finally { DestroyIcon(handle); }
            }
        }
    }
}
