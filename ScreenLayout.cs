using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace LanHandoff
{
    internal static class GameGuard
    {
        [StructLayout(LayoutKind.Sequential)]
        private struct Bounds { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr handle, out Bounds bounds);
        [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr handle, ref Point point);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int length);

        public static bool CoversMonitor(IntPtr own)
        {
            IntPtr handle = GetForegroundWindow();
            Bounds bounds;
            Point origin = Point.Empty;
            if (handle == IntPtr.Zero || handle == own || !GetClientRect(handle, out bounds) ||
                !ClientToScreen(handle, ref origin)) return false;
            var name = new StringBuilder(128);
            if (GetClassName(handle, name, name.Capacity) == 0) return false;
            var client = new Rectangle(origin, new Size(bounds.Right, bounds.Bottom));
            return IsFullscreen(Screen.FromHandle(handle).Bounds, client, name.ToString());
        }

        internal static bool IsFullscreen(Rectangle screen, Rectangle client, string windowClass)
        {
            // Maximized windows can extend beyond the monitor, but their client area excludes the title bar.
            return client.Contains(screen) && windowClass != "Progman" && windowClass != "WorkerW" &&
                windowClass != "Shell_TrayWnd" && windowClass != "Shell_SecondaryTrayWnd";
        }
    }

    internal sealed partial class MainForm
    {
        private MonitorLayout _map;
        private CheckBox _game, _fullGuard;
        private ToolStripMenuItem _trayGame;
        private bool _loading;
        private Label _guardHint;

        private void GuardChanged(object sender, EventArgs e)
        {
            if (_loading || _game == null || _fullGuard == null) return;
            if (_store != null)
            {
                _store.Game = _game.Checked;
                _store.Fullscreen = _fullGuard.Checked;
                try { _store.Save(); }
                catch (Exception ex) { SetStatus(ex.Message, true); }
            }
            if (_trayGame != null) _trayGame.Checked = _game.Checked;
            RefreshGuard();
        }

        private void RefreshGuard()
        {
            if (_game == null || _guardHint == null) return;
            var profile = _hooks == null || _store == null ? null : GameProfile.Active(_store.Games);
            bool held = _game.Checked || (profile != null ? profile.Pause :
                _fullGuard.Checked && IsHandleCreated && GameGuard.CoversMonitor(Handle));
            _guardHint.Text = _targetMode.Checked ? "На основном компьютере" : held ? "Переходы приостановлены" : "Переходы разрешены";
            if (profile != null) _guardHint.Text = profile.Name + (held ? " · Пауза" : " · " + profile.Speed + " %");
            _guardHint.ForeColor = held ? Accent : Muted;
            if (_hooks != null)
            {
                if(_store!=null) _hooks.Preferences=_store.Prefs;
                _hooks.TogglePause=delegate { Post(delegate { _game.Checked=!_game.Checked; }); };
                _hooks.MatchPointer = _store == null || _store.MatchPointer;
                _hooks.Speed = profile == null ? 100 : profile.Speed;
                _hooks.Paused = held;
            }
        }

        private Placement _draft=new Placement();
        private PeerPlacement _draftSide=PeerPlacement.Right;
        private Rectangle[] _monitors=Placement.Monitors();
        private LinkedScreen Current { get { return _screens.Find(_controller); } }
        private Placement Plan { get { return Current==null?_draft:Current.Device.Layout; } }
        private PeerPlacement SelectedPlacement() { return Current==null?_draftSide:Current.Side; }
        private Size[] Destinations(LinkedScreen peer)
        {
            if (peer!=null && peer.Client.Displays!=null) return peer.Client.Displays;
            Size local=LocalSize(_draft);
            return new[] { new Size(local.Width*3/4,local.Height*3/4) };
        }
        private Size LocalSize(Placement p) { return _monitors[Placement.Index(p.Source,_monitors.Length)].Size; }
        private Size RemoteSize(Placement p,LinkedScreen peer)
        {
            Size[] sizes=Destinations(peer);
            return sizes[Placement.Index(p.Destination,sizes.Length)];
        }
        private static string Dimensions(Size s) { return s.Width+" × "+s.Height; }
        private void RefreshInspector()
        {
            var p=Plan;
            var peer=Current;
            int local=Placement.Index(p.Source,_monitors.Length);
            int remote=Placement.Index(p.Destination,Destinations(peer).Length);
            bool edit=!_targetMode.Checked && !_connecting && (_hooks==null || !_hooks.RemoteActive);
            _inspectTitle.Text=_targetMode.Checked?"Этот компьютер":"Экран "+(peer==null?2:peer.Number);
            _source.Text="№ "+(local+1)+"    ·    "+Dimensions(LocalSize(p));
            _destinationDisplay.Text=peer==null?"После подключения":"№ "+(remote+1)+"    ·    "+Dimensions(RemoteSize(p,peer));
            _side.Text=Directions[(int)SelectedPlacement()];
            _scale.Text=p.Scale+" %";
            var joint=p.Seam(LocalSize(p),RemoteSize(p,peer),SelectedPlacement());
            int shift=(int)Math.Round(joint.Offset*joint.Local/1000);
            _shift.Text=shift==0?"По центру":((int)SelectedPlacement()<2?(shift<0?"Вверх":"Вниз"):(shift<0?"Влево":"Вправо"))+"   "+Math.Abs(shift)+" пикс.";
            if(p.Free) _shift.Text=p.X+" × "+p.Y+" пикс.";
            _side.Enabled=_scale.Enabled=_shift.Enabled=_reset.Enabled=edit;
            _source.Enabled=!_connecting;
            _destinationDisplay.Enabled=edit && peer!=null;
            _mapHint.Text=_mapHint.Width<Px(175)?"":peer==null?"Предпросмотр":"Буфер · экран "+peer.Number;
        }

        private void CommitPosition(PeerPlacement side,int offset,Rectangle? snap=null)
        {
            if (_hooks!=null && _hooks.RemoteActive) return;
            var peer=Current;
            var p=Plan;
            _map.BeginMotion();
            if(peer!=null && p.Free && !snap.HasValue && side==peer.Side && offset!=0 && offset!=p.Offset)
            {
                var boxes=_screens.Boxes(LocalSize(p),p.Source);
                int index=_screens.Index(peer)+1;
                var moved=boxes[index];
                bool vertical=(int)side<2;
                int delta=(int)Math.Round((offset-p.Offset)*(vertical?boxes[0].Height:boxes[0].Width)/1000.0);
                moved.Offset(vertical?0:delta,vertical?delta:0);
                snap=Topology.Snap(moved,boxes,index,0);
            }
            if (peer!=null) _screens.Move(peer,side);
            _draftSide=side;
            p.Free=false;
            p.Offset=offset;
            p.Offset=p.Seam(LocalSize(p),RemoteSize(p,peer),side).Offset;
            if(snap.HasValue) { p.Free=true; p.X=snap.Value.X; p.Y=snap.Value.Y; }
            _draft=p.Copy();
            if (peer!=null && _store!=null && _store.Devices.Contains(peer.Device))
                try { _store.Save(); } catch(Exception ex) { SetStatus("Не удалось сохранить схему. "+ex.Message,true); }
            RefreshInspector();
            _map.Invalidate();
        }

        private void ResetPlacement()
        {
            _map.Zoom(0);
            Placement p=Plan;
            p.Source=p.Destination=0;
            p.Scale=100;
            CommitPosition(SelectedPlacement(),0);
        }

        private void Choose(AppButton button,string[] labels,int current,Action<int> apply)
        {
            var menu=new ContextMenuStrip { Font=Face(10), BackColor=PanelInk, ForeColor=Ink };
            for(int i=0;i<labels.Length;i++)
            {
                int index=i;
                var row=new ToolStripMenuItem(labels[i]){ Checked=i==current, Height=32 };
                row.Click+=delegate { apply(index); };
                menu.Items.Add(row);
            }
            menu.Closed+=delegate { menu.Dispose(); };
            menu.Show(button,0,button.Height);
        }

        private void SourceMenu()
        {
            _monitors=Placement.Monitors();
            int i=0;
            Choose(_source,Array.ConvertAll(_monitors,r=>"№ "+(++i)+"    "+Dimensions(r.Size)),Plan.Source,
                n=>{ Plan.Source=n; CommitPosition(SelectedPlacement(),Plan.Offset); });
        }
        private void RemoteMenu()
        {
            int i=0;
            Choose(_destinationDisplay,Array.ConvertAll(Destinations(Current),s=>"№ "+(++i)+"    "+Dimensions(s)),Plan.Destination,
                n=>{ Plan.Destination=n; CommitPosition(SelectedPlacement(),Plan.Offset); });
        }
        private void SideMenu()
        {
            Choose(_side,Directions,(int)SelectedPlacement(),n=>CommitPosition((PeerPlacement)n,0));
        }
        private void ScaleMenu()
        {
            int[] steps={25,50,65,75,90,100,110,125,150,175,200};
            Choose(_scale,Array.ConvertAll(steps,n=>n+" %"),Array.IndexOf(steps,Plan.Scale),
                n=>{ Plan.Scale=steps[n]; CommitPosition(SelectedPlacement(),Plan.Offset); });
        }
        private void ShiftMenu()
        {
            PeerPlacement side=SelectedPlacement();
            Joint j=Plan.Seam(LocalSize(Plan),RemoteSize(Plan,Current),side);
            int end=(int)Math.Round((j.Local-j.Remote)*500/j.Local);
            Choose(_shift,new[]{(int)side<2?"По верхнему краю":"По левому краю","По центру",
                (int)side<2?"По нижнему краю":"По правому краю","Сдвинуть на −5 %","Сдвинуть на +5 %"},-1,
                i=>CommitPosition(side,new[]{-end,0,end,j.Offset-50,j.Offset+50}[i]));
        }

        private DateTime _lastIdentify;
        private void IdentifyMonitor(int index,int number)
        {
            if ((DateTime.UtcNow-_lastIdentify).TotalSeconds<1.5) return;
            _lastIdentify=DateTime.UtcNow;
            Rectangle[] screens=Placement.Monitors();
            for (int i=0;i<screens.Length;i++)
                ShowNumber(screens[i], i, number, i==Placement.Index(index,screens.Length));
        }

        private static void ShowNumber(Rectangle screen,int index,int number,bool selected)
        {
            var badge=new Badge { Bounds=new Rectangle(screen.Left+42,screen.Top+42,214,126) };
            if (!selected) badge.BackColor=Muted;
            badge.Controls.Add(new Label { Dock=DockStyle.Fill,TextAlign=ContentAlignment.MiddleCenter,
                Text=selected?number.ToString():"№ "+(index+1),ForeColor=DarkText,Font=Face(50,true) });
            badge.Controls.Add(new Label { Dock=DockStyle.Bottom,Height=33,TextAlign=ContentAlignment.MiddleCenter,
                Text="LanHandoff   ·   Монитор "+(index+1),ForeColor=DarkText,Font=Face(10,true) });
            var timer=new Timer { Interval=2400 };
            timer.Tick+=delegate { timer.Dispose(); badge.Dispose(); };
            badge.Show();
            timer.Start();
        }

        private sealed class Badge : Form
        {
            public Badge()
            {
                FormBorderStyle=FormBorderStyle.None; TopMost=true; ShowInTaskbar=false;
                StartPosition=FormStartPosition.Manual; BackColor=Accent;
            }
            protected override bool ShowWithoutActivation { get { return true; } }
        }

        private void IdentifyDisplays()
        {
            IdentifyMonitor(Plan.Source,1);
            if (_targetMode.Checked) return;
            for(int i=0;i<4;i++)
            {
                LinkedScreen s=_screens[i];
                if (s!=null) s.Client.Enqueue(new InputPacket { Type=WireMessage.Identify,
                    A=s.Device.Layout.Destination, B=s.Number });
            }
        }

        private sealed class MonitorLayout : Control
        {
            private readonly MainForm _owner;
            private readonly RectangleF[] _frames=new RectangleF[5];
            private readonly Timer _motionTimer = new Timer { Interval = 15 };
            private readonly System.Diagnostics.Stopwatch _elapsed = new System.Diagnostics.Stopwatch();
            private readonly RectangleF[] _from = new RectangleF[6];
            private Point _start;

            private int Id(int index)
            {
                if (index == 0) return 1;
                LinkedScreen peer = _owner._screens[index-1];
                return peer == null ? 2 : peer.Number;
            }

            public void BeginMotion()
            {
                if (!Visible || !SystemInformation.IsMenuAnimationEnabled || SystemInformation.TerminalServerSession) return;
                Array.Clear(_from,0,_from.Length);
                for (int i=0;i<5;i++)
                    if (_frames[i].Width>0) _from[Id(i)] = _frames[i];
                _elapsed.Restart();
                _motionTimer.Start();
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) _motionTimer.Dispose();
                base.Dispose(disposing);
            }

            private RectangleF Animated(int index, RectangleF end)
            {
                if (!_motionTimer.Enabled || end.Width<=0) return end;
                RectangleF start = _from[Id(index)];
                if (start.Width<=0) return end;
                float t = (float)Math.Min(1,_elapsed.Elapsed.TotalMilliseconds/185.0);
                float f = (1-t)*(1-t)*(1-t);
                return new RectangleF(end.X+(start.X-end.X)*f, end.Y+(start.Y-end.Y)*f,
                    end.Width+(start.Width-end.Width)*f, end.Height+(start.Height-end.Height)*f);
            }
            private bool _drag, _moved, _inverse;
            private float _factor;
            private int _zoomPercent=100;
            private PeerPlacement _pending;
            private int _offset;
            private RectangleF _ghost;
            private Rectangle _snap;
            private int Selected { get { return _owner.Current==null ? 1+(int)_owner.SelectedPlacement() : 1+_owner._screens.Index(_owner.Current); } }

            public MonitorLayout(MainForm owner)
            {
                _owner=owner;
                _motionTimer.Tick+=delegate
                {
                    if (_elapsed.ElapsedMilliseconds>=185 || !Visible) _motionTimer.Stop();
                    Invalidate();
                };
                DoubleBuffered=true;
                SetStyle(ControlStyles.ResizeRedraw|ControlStyles.Selectable,true);
                BackColor=PanelInk;
                TabStop=true;
                AccessibleName="Схема экранов. Стрелки для сдвига, Ctrl и стрелки для смены стороны.";
            }
            public void Zoom(int step)
            {
                BeginMotion();
                _zoomPercent=step==0?100:Math.Max(50,Math.Min(175,_zoomPercent+step*10));
                _owner._zoom.Text=_zoomPercent+"%";
                Invalidate();
            }
            protected override void OnMouseWheel(MouseEventArgs e) { Zoom(Math.Sign(e.Delta)); }
            protected override bool IsInputKey(Keys key)
            {
                Keys code=key&Keys.KeyCode;
                return code>=Keys.Left && code<=Keys.Down || base.IsInputKey(key);
            }
            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode==Keys.Escape) { Capture=false; return; }
                if (e.KeyCode<Keys.Left || e.KeyCode>Keys.Down) return;
                var side=_owner.SelectedPlacement();
                bool along=(int)side<2;
                bool vertical=e.KeyCode==Keys.Up || e.KeyCode==Keys.Down;
                if (e.Control)
                {
                    side=e.KeyCode==Keys.Up?PeerPlacement.Above:e.KeyCode==Keys.Down?PeerPlacement.Below:
                        e.KeyCode==Keys.Left?PeerPlacement.Left:PeerPlacement.Right;
                    _owner.CommitPosition(side,0);
                }
                else if (along==vertical)
                {
                    int sign=e.KeyCode==Keys.Left||e.KeyCode==Keys.Up?-1:1;
                    _owner.CommitPosition(side,_owner.Plan.Offset+sign*(e.Shift?50:5));
                }
                e.Handled=true;
            }
            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button!=MouseButtons.Left) return;
                _motionTimer.Stop();
                Fit();
                Focus();
                for(int n=4;n>=0;n--)
                {
                    if (!_frames[n].Contains(e.Location)) continue;
                    if (n>0 && _owner._screens[n-1]!=null) _owner.SelectScreen(_owner._screens[n-1]);
                    _inverse=n==0; _start=e.Location; _moved=false; _drag=true; Capture=true;
                    _pending=_owner.SelectedPlacement(); _offset=_owner.Plan.Offset;
                    break;
                }
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!_drag)
                {
                    Cursor=Array.Exists(_frames,r=>r.Contains(e.Location))?Cursors.SizeAll:Cursors.Default;
                    return;
                }
                if (_factor<=0) return;
                float dx=(e.X-_start.X)*(_inverse?-1:1), dy=(e.Y-_start.Y)*(_inverse?-1:1);
                if (!_moved && Math.Abs(dx)+Math.Abs(dy)<4) return;
                _moved=true;
                var home=_frames[0];
                var current=_frames[Selected];
                float cx=current.Left+current.Width/2+dx-home.Left-home.Width/2;
                float cy=current.Top+current.Height/2+dy-home.Top-home.Height/2;
                bool vertical=Math.Abs(cx)/(home.Width+current.Width)>=Math.Abs(cy)/(home.Height+current.Height);
                _pending=vertical?(cx>0?PeerPlacement.Right:PeerPlacement.Left):(cy>0?PeerPlacement.Below:PeerPlacement.Above);
                float shift=vertical?cy:cx;
                float span=vertical?home.Height:home.Width;
                float other=vertical?current.Height:current.Width;
                foreach (float stop in new[]{0f,(span-other)/2,(other-span)/2})
                    if (Math.Abs(shift-stop)<5) {shift=stop; break;}
                _offset=(int)Math.Round(1000*shift/span);
                Placement draft=_owner.Plan.Copy();
                draft.Offset=_offset;
                var snap=draft.Place(_owner.LocalSize(draft),_owner.RemoteSize(draft,_owner.Current),_pending);
                if (_owner.Current!=null)
                {
                    var boxes=_owner._screens.Boxes(_owner.LocalSize(draft),draft.Source);
                    var wanted=boxes[Selected];
                    wanted.Offset((int)Math.Round(dx/_factor),(int)Math.Round(dy/_factor));
                    snap=_snap=Topology.Snap(wanted,boxes,Selected,(int)(9/_factor));
                }
                _ghost=Project(snap,home.Location,_factor);
                Invalidate();
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if (!Capture) { _drag=_moved=false; Invalidate(); }
                base.OnMouseCaptureChanged(e);
            }
            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (!_drag) return;
                bool commit=_moved;
                Capture=false;
                if (commit)
                {
                    _frames[Selected] = _ghost;
                    _owner.CommitPosition(_pending,_offset,_owner.Current==null?(Rectangle?)null:_snap);
                }
                Invalidate();
            }

            private static RectangleF Project(Rectangle r,PointF origin,float scale)
            {
                return new RectangleF(origin.X+r.Left*scale,origin.Y+r.Top*scale,r.Width*scale,r.Height*scale);
            }

            private void Fit()
            {
                Rectangle[] boxes=new Rectangle[5];
                Size home=_owner.LocalSize(_owner.Plan);
                if(_owner.Current!=null) boxes=_owner._screens.Boxes(home,_owner.Plan.Source);
                var union=boxes[0]=new Rectangle(Point.Empty,home);
                for(int i=0;i<4;i++)
                {
                    var linked=_owner._screens[i];
                    if (linked==null && (_owner._screens.Count>0 || i!=(int)_owner.SelectedPlacement())) continue;
                    var p=linked==null?_owner.Plan:linked.Device.Layout;
                    if(linked!=null && boxes[i+1].IsEmpty) continue;
                    if(linked==null) boxes[i+1]=p.Place(home,_owner.RemoteSize(p,linked),(PeerPlacement)i);
                    union=Rectangle.Union(union,boxes[i+1]);
                }
                _factor=Math.Min(Width*.79f/union.Width,Height*.66f/union.Height)*_zoomPercent/100f;
                var origin=new PointF(Width*.5f-(union.Left+union.Width/2f)*_factor,
                    Height*.50f-(union.Top+union.Height/2f)*_factor);
                for (int i=0;i<5;i++) _frames[i]=Animated(i,Project(boxes[i],origin,_factor));
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                if (Width<10 || Height<10) return;
                Graphics g=e.Graphics;
                g.SmoothingMode=SmoothingMode.AntiAlias;
                g.Clear(PanelInk);
                using (var grid=new SolidBrush(Mix(PanelInk,Muted,20)))
                    for(int x=12;x<Width;x+=18)
                        for(int y=12;y<Height-5;y+=18) g.FillEllipse(grid,x,y,1.6f,1.6f);
                using (Pen line=new Pen(Line)) g.DrawLine(line,0,Height-1,Width,Height-1);
                if (!_drag) Fit();
                int selected=Selected;
                for(int n=0;n<5;n++)
                {
                    if (_frames[n].Width<=0 || n==selected) continue;
                    DrawDisplay(g,_frames[n],n,false);
                }
                if (_moved && _drag)
                {
                    using(var p=new Pen(Accent,1.5f){DashStyle=DashStyle.Dash})
                        g.DrawRectangle(p,Rectangle.Round(_frames[selected]));
                    DrawDisplay(g,_ghost,selected,true);
                }
                else DrawDisplay(g,_frames[selected],selected,true);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-5,-5));
            }

            private void DrawDisplay(Graphics g, RectangleF frame, int index, bool selected)
            {
                var linked=index==0?null:_owner._screens[index-1];
                int number=index==0?1:linked==null?2:linked.Number;
                float gap=Math.Min(4,Math.Min(frame.Width,frame.Height)*.03f);
                frame.Inflate(-gap,-gap);
                if (frame.Width<3 || frame.Height<3) return;
                float radius=Math.Min(11,frame.Height/6);
                if (selected)
                {
                    for(int i=4;i>0;i--)
                    {
                        var glow=frame;
                        glow.Inflate(i*2,i*2);
                        Tile(g,glow,radius+i,Color.FromArgb(6,Accent),Color.Transparent);
                    }
                }
                using(var path=BrandArtwork.Rounded(frame,radius))
                using(var fill=new LinearGradientBrush(frame,selected?Mix(Accent,Ink,9):Mix(PanelInk,Muted,LightMode?13:32),
                    selected?Mix(Accent,Color.Black,12):Mix(PanelInk,Muted,LightMode?24:17),55f))
                using(var stroke=new Pen(selected?Mix(Accent,Ink,30):Mix(PanelInk,Muted,55),1.2f))
                {
                    g.FillPath(fill,path);
                    var picture=_owner.Wallpaper(index==0?(_owner._store==null?"":_owner._store.Prefs.Wallpaper):
                        linked==null?"":linked.Device.Options.Wallpaper);
                    if(picture!=null)
                    {
                        var state=g.Save();
                        g.SetClip(path); g.DrawImage(picture,frame);
                        using(var tint=new SolidBrush(Color.FromArgb(162,selected?Accent:PanelInk))) g.FillPath(tint,path);
                        g.Restore(state);
                    }
                    if(_owner._screens.Count>0 && (index==0?_owner._highlight==null:linked!=null && linked.Client==_owner._highlight))
                    {
                        stroke.Width=3;stroke.Color=selected?DarkText:Accent;
                        using(var live=new SolidBrush(stroke.Color))g.FillEllipse(live,frame.Left+10,frame.Top+10,8,8);
                    }
                    g.DrawPath(stroke,path);
                }
                Color fg=selected?DarkText:Ink;
                float fontSize=Math.Min(53,Math.Min(frame.Width*.34f,frame.Height*.38f));
                bool label=frame.Width>100 && frame.Height>84;
                if (fontSize<8) return;
                var rect=Rectangle.Round(frame);
                if (label) rect.Y-=11;
                using (var font=new Font("Segoe UI Semibold",fontSize,GraphicsUnit.Pixel))
                    TextRenderer.DrawText(g,number.ToString(),font,rect,fg,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
                if (label)
                {
                    string caption=index==0?"Этот ПК":linked==null?"Второй ПК":linked.Device.Caption;
                    rect.Y=rect.Y+rect.Height/2+(int)(fontSize*.49f);
                    rect.Height=22;
                    using(var f=new Font("Segoe UI Semibold",13,GraphicsUnit.Pixel))
                        TextRenderer.DrawText(g,caption,f,rect,fg,TextFormatFlags.HorizontalCenter|TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.SingleLine);
                }
            }
        }
    }
}
