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
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr handle, out Bounds bounds);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr window, StringBuilder name, int length);

        public static bool CoversMonitor(IntPtr own)
        {
            IntPtr handle = GetForegroundWindow();
            Bounds bounds;
            if (handle == IntPtr.Zero || handle == own || !GetWindowRect(handle, out bounds)) return false;
            Rectangle screen = Screen.FromHandle(handle).Bounds;
            if (bounds.Left > screen.Left || bounds.Top > screen.Top ||
                bounds.Right < screen.Right || bounds.Bottom < screen.Bottom) return false;
            StringBuilder name = new StringBuilder(128);
            GetClassName(handle, name, name.Capacity);
            return name.ToString() != "Progman" && name.ToString() != "WorkerW" && name.ToString() != "Shell_TrayWnd";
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
            bool held = _game.Checked || (_fullGuard.Checked && IsHandleCreated && GameGuard.CoversMonitor(Handle));
            _guardHint.Text = _targetMode.Checked ? "На основном компьютере" : held ? "Переходы приостановлены" : "Переходы разрешены";
            _guardHint.ForeColor = held ? Accent : Muted;
            if (_hooks != null) _hooks.Paused = held;
        }

        private sealed class MonitorLayout : Control
        {
            public ScreenGroup Group;
            public Action<LinkedScreen> SelectPeer;
            private readonly Rectangle[] _frames = new Rectangle[4];
            public PeerPlacement Side;
            public Action<PeerPlacement> Choose;
            private bool _drag;
            private Point _pointer;
            public MonitorLayout()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
                BackColor = InputFill;
                Cursor = Cursors.Hand;
                Dock = DockStyle.Fill;
                Margin = new Padding(0, 5, 0, 5);
                AccessibleName = "Расположение второго монитора";
                TabStop = false;
            }

            internal static PeerPlacement Direction(float x, float y)
            {
                if (Math.Abs(x) > Math.Abs(y)) return x > 0 ? PeerPlacement.Right : PeerPlacement.Left;
                return y > 0 ? PeerPlacement.Below : PeerPlacement.Above;
            }

            private PeerPlacement At(Point p)
            {
                return Direction(p.X - Width / 2f, (p.Y - Height / 2f) * 2.6f);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || !Enabled) return;
                if (Group.Count > 0)
                {
                    for (int i = 0; i < 4; i++)
                        if (Group[i] != null && _frames[i].Contains(e.Location)) SelectPeer(Group[i]);
                    return;
                }
                _drag = Capture = true;
                _pointer = e.Location;
                Invalidate();
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                if (!_drag) return;
                _pointer = e.Location;
                Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                if (!_drag) return;
                _drag = Capture = false;
                if (Math.Abs(e.X - Width / 2) > 18 || Math.Abs(e.Y - Height / 2) > 10) Choose(At(e.Location));
                Invalidate();
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if (!Capture) { _drag = false; Invalidate(); }
                base.OnMouseCaptureChanged(e);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float k = Height / 120f;
                if (k <= 0) return;
                int x = Width / 2, y = Height / 2;
                int dx = (int)(111 * k), dy = (int)(39 * k);
                int w = (int)(90 * k), h = (int)(31 * k);
                using (var dots = new SolidBrush(Color.FromArgb(211,219,238)))
                    for (int i = 8; i < Width; i += 14)
                        for (int j = 8; j < Height; j += 14) g.FillEllipse(dots, i, j, 1.6f, 1.6f);
                PeerPlacement current = _drag ? At(_pointer) : Side;
                using (Font font = new Font("Segoe UI", Math.Max(8f, 11.5f * k), FontStyle.Bold, GraphicsUnit.Pixel))
                {
                    for (int i = -1; i < 4; i++)
                    {
                        bool local = i == -1, selected = (int)current == i;
                        LinkedScreen linked = local ? null : Group[i];
                        bool occupied = linked != null;
                        int cx = x + (i == 0 ? dx : i == 1 ? -dx : 0);
                        int cy = y + (i == 2 ? -dy : i == 3 ? dy : 0);
                        Rectangle frame = new Rectangle(cx - w / 2, cy - h / 2, w, h);
                        if (!local) _frames[i] = frame;
                        using (Brush fill = new SolidBrush(local ? Ink : selected ? Accent : occupied ? LiveInk : Color.White))
                        using (Pen outline = new Pen(local ? Ink : selected ? Accent : Color.FromArgb(193,203,229), 1.5f))
                        {
                            if (!selected && !local && !occupied) outline.DashStyle = DashStyle.Dash;
                            g.FillRectangle(fill, frame);
                            g.DrawRectangle(outline, frame);
                            if (local || selected || occupied) g.FillRectangle(fill, cx - w/7, frame.Bottom, w*2/7, Math.Max(2, (int)(3*k)));
                        }
                        string caption = local ? "Этот ПК" : occupied ? linked.Device.Host : selected ? "Второй ПК" : new[] { "→", "←", "↑", "↓" }[i];
                        TextRenderer.DrawText(g, caption, font, frame, local || selected || occupied ? Color.White : Muted,
                            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                    }
                }
            }
        }
    }
}
