using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace LanHandoff
{
    // The same mark is used in the window, in the notification area and in MSIX tiles.
    public static class BrandArtwork
    {
        public static void DrawMark(Graphics g, RectangleF bounds, bool darkSurface)
        {
            GraphicsState original = g.Save();
            try
            {
                g.TranslateTransform(bounds.X, bounds.Y);
                g.ScaleTransform(bounds.Width / 40f, bounds.Height / 40f);
                g.SmoothingMode = SmoothingMode.AntiAlias;

                Color start = darkSurface ? Color.FromArgb(150, 172, 255) : Color.FromArgb(133, 255, 213);
                Color end = darkSurface ? Color.FromArgb(203, 219, 255) : Color.FromArgb(36, 202, 187);
                using (GraphicsPath tile = Rounded(new RectangleF(0, 0, 40, 40), 11))
                using (Brush fill = new LinearGradientBrush(new Rectangle(0, 0, 40, 40), start, end, 45f))
                    g.FillPath(fill, tile);

                Color ink = darkSurface ? Color.FromArgb(21, 30, 77) : Color.FromArgb(10, 40, 45);
                using (Pen pen = new Pen(ink, 2.4f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    using (GraphicsPath upper = Rounded(new RectangleF(9, 10, 16, 12), 2.5f))
                        g.DrawPath(pen, upper);
                    using (GraphicsPath lower = Rounded(new RectangleF(17, 18, 14, 12), 2.5f))
                    using (Brush overlap = new SolidBrush(end))
                    {
                        g.FillPath(overlap, lower);
                        g.DrawPath(pen, lower);
                    }
                    g.DrawLines(pen, new[] { new PointF(20.5f, 24), new PointF(23, 26.5f), new PointF(27, 22.5f) });
                }
            }
            finally { g.Restore(original); }
        }

        public static void SaveTile(int width, int height, string path)
        {
            using (Bitmap bitmap = new Bitmap(width, height))
            using (Graphics g = Graphics.FromImage(bitmap))
            {
                g.Clear(Color.Transparent);
                float side = Math.Min(width, height) * 0.90f;
                DrawMark(g, new RectangleF((width - side) / 2, (height - side) / 2, side, side), false);
                bitmap.Save(path, ImageFormat.Png);
            }
        }

        internal static GraphicsPath Rounded(RectangleF bounds, float radius)
        {
            float diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            GraphicsPath path = new GraphicsPath();
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
