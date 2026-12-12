using System;
using System.Drawing;
using System.Windows.Forms;

namespace LanHandoff
{
    // An ordinary Windows OLE drop target. Never report Move to the source.
    internal sealed class DesktopDrop : Form
    {
        private readonly Action<Transfers, string, string[],Point?,int> _send;
        private Transfers _target;
        private string _name;
        private bool _validDrag;
        public bool Targeting {get;private set;}
        private Point _projected;
        private int _display, _lastPoint;

        public DesktopDrop(Action<Transfers, string, string[],Point?,int> send)
        {
            _send = send;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            TopMost = true;
            AllowDrop = true;
            DoubleBuffered = true;
            Font = new Font("Segoe UI", 10f, FontStyle.Bold);
            ForeColor = Color.White;
            DragEnter += Inspect;
            DragOver += Inspect;
            DragLeave += delegate { if(Targeting) Dismiss(); else { _validDrag = false; Invalidate(); } };
            DragDrop += Dropped;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        private void Inspect(object sender, DragEventArgs e)
        {
            bool allowed = _target != null && (e.AllowedEffect & DragDropEffects.Copy) != 0 &&
                e.Data.GetDataPresent(DataFormats.FileDrop, false);
            e.Effect = allowed ? DragDropEffects.Copy : DragDropEffects.None;
            if(allowed && !Targeting && (e.KeyState&4)!=0)
            {
                Targeting=true;
                Bounds=Screen.FromPoint(new Point(e.X,e.Y)).Bounds;
                Opacity=0.55;
            }
            if(allowed && Targeting)
            {
                _projected=new Point(ScreenEdge.Position(Bounds,2,new Point(e.X,e.Y)),ScreenEdge.Position(Bounds,0,new Point(e.X,e.Y)));
                if(unchecked(Environment.TickCount-_lastPoint)>=32)
                {
                    _lastPoint=Environment.TickCount;
                    _target.Files.Preview(_projected.X,_projected.Y,_display);
                }
            }
            if (allowed != _validDrag) { _validDrag = allowed; Invalidate(); }
        }

        internal static string[] Files(IDataObject data,DragDropEffects allowed)
        {
            if(data==null || (allowed&DragDropEffects.Copy)==0 || !data.GetDataPresent(DataFormats.FileDrop,false)) return null;
            var paths=data.GetData(DataFormats.FileDrop,false) as string[];
            return paths!=null && paths.Length>0?paths:null;
        }

        internal static string SingleFile(IDataObject data, DragDropEffects allowed)
        {
            if (data == null || (allowed & DragDropEffects.Copy) == 0 ||
                !data.GetDataPresent(DataFormats.FileDrop, false)) return null;
            var paths = data.GetData(DataFormats.FileDrop, false) as string[];
            return paths != null && paths.Length == 1 ? paths[0] : null;
        }

        private void Dropped(object sender, DragEventArgs e)
        {
            Inspect(sender, e);
            if (!_validDrag) return;
            string[] path = Files(e.Data, e.AllowedEffect);
            if (path==null) { e.Effect = DragDropEffects.None; return; }
            Transfers target = _target;
            string name = _name;
            Point? point=Targeting?(Point?)_projected:null;
            int display=_display;
            e.Effect = DragDropEffects.Copy;
            Dismiss();
            // Return to Explorer before asking for confirmation.
            BeginInvoke((Action)delegate { _send(target,name,path,point,display); });
        }

        public void Dismiss()
        {
            Targeting=false;
            if (Visible) Hide();
            Opacity=1;
            _validDrag = false;
            _target = null;
        }

        public static Rectangle Zone(Rectangle area, int side)
        {
            int w = Math.Min(214, area.Width);
            int h = Math.Min(84, area.Height);
            int x = area.Left + (area.Width - w) / 2;
            int y = area.Top + (area.Height - h) / 2;
            if (side == 0) x = area.Right - w;
            if (side == 1) x = area.Left;
            if (side == 2) y = area.Top;
            if (side == 3) y = area.Bottom - h;
            return new Rectangle(x, y, w, h);
        }

        public void Present(Transfers target, string name, Rectangle zone,int display)
        {
            if (Visible && _target == target && zone == Bounds) return;
            _target = target;
            _name = name;
            _display=display;
            Bounds = zone;
            if (!Visible) Show();
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(_validDrag ? Color.FromArgb(0, 109, 92) : Color.FromArgb(19, 78, 83));
            TextRenderer.DrawText(e.Graphics, Targeting?"Наведите маркер на окно Проводника и отпустите кнопку":_name+"\nShift · выбрать окно", Font, ClientRectangle,
                Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
        }
    }

    internal sealed partial class MainForm
    {
        private DesktopDrop _drop;
        private Timer _dropTimer;
        private bool _edgeDrop;

        private void ToggleDrop(bool enabled)
        {
            _edgeDrop = enabled;
            if (!enabled)
            {
                if (_dropTimer != null) _dropTimer.Stop();
                if (_drop != null) _drop.Dismiss();
                return;
            }
            if (_drop == null)
            {
                _drop = new DesktopDrop((target,name,path,point,display)=>OfferFiles(path,target,name,point,display));
                _dropTimer = new Timer { Interval = 50 };
                _dropTimer.Tick += delegate { UpdateDrop(); };
            }
            _dropTimer.Start();
            SetStatus("Перетащите файл к середине края подключённого экрана.", false);
        }

        private void UpdateDrop()
        {
            if ((Control.MouseButtons & MouseButtons.Left) == 0 || !Enabled ||
                (_hooks != null && (_hooks.RemoteActive || _hooks.Paused)))
            {
                _drop.Dismiss();
                return;
            }
            if(_drop.Targeting) return;
            Point p = Cursor.Position;
            Rectangle bounds = Screen.FromPoint(p).Bounds;
            for (int i = 0; i < 4; i++)
            {
                LinkedScreen screen = _screens[i];
                if (screen == null && (i != 1 || _server == null)) continue;
                Transfers target = screen == null ? _server.Transfers : screen.Client.Transfers;
                if (target == null) continue;
                int side=screen==null?1:(int)screen.Side;
                Rectangle zone=DesktopDrop.Zone(bounds,side);
                if (!zone.Contains(p)) continue;
                if (screen != null)
                {
                    var plan = screen.Device.Layout;
                    var monitors = Placement.Monitors();
                    if (bounds != monitors[Placement.Index(plan.Source, monitors.Length)]) continue;
                }
                if (!ScreenEdge.IsExterior(bounds, ScreenEdge.Local((PeerPlacement)side), p,
                    Array.ConvertAll(Screen.AllScreens, s => s.Bounds))) continue;
                _drop.Present(target, screen == null ? "Основной ПК" : screen.Device.Caption,zone,screen==null?0:screen.Device.Layout.Destination);
                return;
            }
            _drop.Dismiss();
        }

        private void DisposeDrop()
        {
            if(_markerTimer!=null) _markerTimer.Dispose();
            if(_marker!=null) _marker.Dispose();
            if (_dropTimer != null) _dropTimer.Dispose();
            if (_drop != null) _drop.Dispose();
        }
    }
}
