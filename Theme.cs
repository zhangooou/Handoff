using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private static readonly Color Canvas = Hex(0x0D1119), PanelInk = Hex(0x161C27), Line = Hex(0x2A3241),
            InputFill = Hex(0x101620), Ink = Hex(0xF2F5FA), Muted = Hex(0xA2AEC1), Accent = Hex(0x63F2CE),
            AccentTint = Hex(0x213D3F), LiveInk = Accent, ErrorInk = Hex(0xFF968D), DarkText = Hex(0x082E2A);
        private sealed class MenuPalette : ProfessionalColorTable
        {
            public override Color ToolStripDropDownBackground { get { return PanelInk; } }
            public override Color ImageMarginGradientBegin { get { return PanelInk; } }
            public override Color ImageMarginGradientMiddle { get { return PanelInk; } }
            public override Color ImageMarginGradientEnd { get { return PanelInk; } }
            public override Color MenuItemSelected { get { return AccentTint; } }
            public override Color MenuItemSelectedGradientBegin { get { return AccentTint; } }
            public override Color MenuItemSelectedGradientEnd { get { return AccentTint; } }
            public override Color MenuItemBorder { get { return AccentTint; } }
            public override Color MenuBorder { get { return Line; } }
            public override Color SeparatorDark { get { return Line; } }
            public override Color SeparatorLight { get { return Line; } }
            public override Color CheckBackground { get { return AccentTint; } }
        }
        private sealed class MenuPainter : ToolStripProfessionalRenderer
        {
            public MenuPainter():base(new MenuPalette()) { }
            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
            {
                e.TextColor=!e.Item.Enabled ? Muted : e.Item.Selected ? Accent : Ink;
                base.OnRenderItemText(e);
            }
            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
            {
                e.ArrowColor=Ink;
                base.OnRenderArrow(e);
            }
        }

        private static Color Hex(int color) { return Color.FromArgb(255,Color.FromArgb(color)); }
        private static Font Face(float size, bool bold = false)
        {
            return new Font(bold ? "Segoe UI Semibold" : "Segoe UI", size, FontStyle.Regular, GraphicsUnit.Point);
        }

        private static void Tile(Graphics g, RectangleF bounds, float radius, Color fill, Color stroke)
        {
            if (bounds.Width < 2 || bounds.Height < 2) return;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = BrandArtwork.Rounded(bounds, radius))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(stroke))
            {
                g.FillPath(brush, path);
                if (stroke.A != 0) g.DrawPath(pen, path);
            }
        }

        private class Sheet : Panel
        {
            public Color Border = Line;
            public int Radius = 15;
            public Sheet(Color fill)
            {
                DoubleBuffered = true;
                BackColor = fill;
                SetStyle(ControlStyles.ResizeRedraw, true);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Parent == null ? Canvas : Parent.BackColor);
                Tile(e.Graphics,new RectangleF(0.5f,0.5f,Width-1.1f,Height-1.1f),Radius,BackColor,Border);
                base.OnPaint(e);
            }
        }

        private static void Glyph(Graphics g, string kind, int x, int y, float size, Color color)
        {
            GraphicsState state = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TranslateTransform(x-size/2, y-size/2);
            g.ScaleTransform(size/24f, size/24f);
            using (Pen pen = new Pen(color, 1.8f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            {
                if (kind == "zoom" || kind == "minus")
                {
                    g.DrawLine(pen,5,12,19,12);
                    if (kind == "zoom") g.DrawLine(pen,12,5,12,19);
                }
                else if (kind == "screen" || kind == "identify")
                {
                    using (var path = BrandArtwork.Rounded(new RectangleF(2,3,20,14),2)) g.DrawPath(pen,path);
                    g.DrawLine(pen,12,17,12,21); g.DrawLine(pen,7,21,17,21);
                    if (kind == "identify") { g.DrawLine(pen,11,8,13,7); g.DrawLine(pen,13,7,13,13); }
                }
                else if (kind == "reset")
                {
                    g.DrawArc(pen,4,4,16,16,211,280);
                    g.DrawLines(pen,new[]{new Point(4,3),new Point(4,9),new Point(10,9)});
                }
                else if (kind == "search")
                {
                    g.DrawEllipse(pen,3,3,13,13); g.DrawLine(pen,15,15,21,21);
                }
                else if (kind == "gear")
                {
                    for(int n=0;n<3;n++)
                    {
                        int yy=5+n*7, xx=n==1?15:9;
                        g.DrawLine(pen,3,yy,xx-3,yy);g.DrawLine(pen,xx+3,yy,21,yy);
                        g.DrawEllipse(pen,xx-2.5f,yy-2.5f,5,5);
                    }
                }
                else if (kind == "expand")
                {
                    for(int i=0;i<4;i++)
                    {
                        g.DrawLines(pen,new[]{new Point(4,9),new Point(4,4),new Point(9,4)});
                        g.TranslateTransform(12,12); g.RotateTransform(90);g.TranslateTransform(-12,-12);
                    }
                }
                else if (kind == "send")
                {
                    g.DrawLines(pen,new[]{new Point(3,10),new Point(21,3),new Point(14,21),new Point(10,14),new Point(3,10)});
                    g.DrawLine(pen,10,14,21,3);
                }
                else if (kind == "receive")
                {
                    g.DrawLine(pen,12,3,12,15);
                    g.DrawLines(pen,new[]{new Point(7,10),new Point(12,15),new Point(17,10)});
                    g.DrawLines(pen,new[]{new Point(4,15),new Point(4,20),new Point(20,20),new Point(20,15)});
                }
                else if (kind == "down") g.DrawLines(pen,new[]{new Point(6,10),new Point(12,16),new Point(18,10)});
            }
            g.Restore(state);
        }

        private sealed class AppButton : Button
        {
            public bool Primary, Quiet, Drop;
            public string Symbol;
            private bool _hover;
            public AppButton(string text, string symbol = null)
            {
                Text = text;
                Symbol = symbol;
                Cursor = Cursors.Hand;
                Font = Face(10,true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
                SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            }
            protected override void OnMouseEnter(EventArgs e) { _hover=true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { _hover=false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                Color bg = Parent == null ? Canvas : Parent.BackColor;
                g.Clear(bg);
                bool active = _hover && Enabled;
                Color fg = !Enabled ? Hex(0x758399) : Primary ? DarkText : Quiet ? Accent : Ink;
                Color fill = Primary && Enabled ? (active ? Hex(0x9BFFE2) : Accent) :
                    active ? Hex(0x2A3747) : Quiet ? bg : Drop ? InputFill : Hex(0x202836);
                Tile(g,new RectangleF(.5f,.5f,Width-1.1f,Height-1.1f),9,fill,
                    Focused && ShowFocusCues ? Accent : Primary || Quiet ? fill : Hex(0x313C4E));
                int sz = (int)(Font.Height*1.05);
                int text = Text.Length == 0 ? 0 : TextRenderer.MeasureText(g,Text,Font,Size.Empty,TextFormatFlags.NoPadding).Width;
                int left = Drop ? 12 : (Width - text - (Symbol == null ? 0 : sz + (text == 0 ? 0 : 8)))/2;
                if (Symbol != null)
                {
                    Glyph(g,Symbol,Math.Max(sz/2+2,left+sz/2),Height/2,sz,fg);
                    left+=sz+8;
                }
                if (Drop) Glyph(g,"down",Width-18,Height/2,16,Muted);
                if (text > 0) TextRenderer.DrawText(g,Text,Font,new Rectangle(Math.Max(4,left),0,Width-Math.Max(4,left)-(Drop ? 30 : 3),Height),fg,
                    TextFormatFlags.NoPadding | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }
        }

        private sealed class ModeButton : RadioButton
        {
            public ModeButton(string text) { Text=text; Font=Face(10,true); Cursor=Cursors.Hand; DoubleBuffered=true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                g.Clear(Parent.BackColor);
                Color color = Checked ? Accent : Muted;
                if (Checked) Tile(g,new RectangleF(.5f,.5f,Width-1,Height-1),8,AccentTint,Hex(0x335555));
                int w = TextRenderer.MeasureText(g,Text,Font).Width, x=(Width-w-23)/2;
                Glyph(g,Text=="Приём" ? "receive" : "screen",x+9,Height/2,18,color);
                TextRenderer.DrawText(g,Text,Font,new Rectangle(x+23,0,w+4,Height),color,TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,Rectangle.Inflate(ClientRectangle,-3,-3));
            }
        }

        private sealed class Switch : CheckBox
        {
            public Switch(string caption)
            {
                Text=caption; Cursor=Cursors.Hand; DoubleBuffered=true; Font=Face(10);
            }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g=e.Graphics;
                g.Clear(Parent.BackColor);
                int w=(int)(Font.Height*2.1), h=w/2+2, y=(Height-h)/2, x=Width-w-1;
                Color fill=!Enabled ? Line : Checked ? Accent : Hex(0x394455);
                Tile(g,new Rectangle(x,y,w,h),h/2f,fill,fill);
                using(var b=new SolidBrush(!Enabled ? Muted : Checked ? DarkText : Ink))
                    g.FillEllipse(b,Checked?x+w-h+3:x+3,y+3,h-6,h-6);
                TextRenderer.DrawText(g,Text,Font,new Rectangle(0,0,x-5,Height),Enabled ? Ink : Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
                if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g,ClientRectangle);
            }
        }
    }
}
