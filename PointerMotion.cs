using System;
using System.Drawing;

namespace LanHandoff
{
    // Equal fractions of the source and target desktop, including fractional deltas.
    internal sealed class PointerMotion
    {
        private double _sx = 1, _sy = 1, _rx, _ry;
        public void Configure(Size local, Size remote, bool match, int speed)
        {
            double gain = Math.Max(25, Math.Min(300, speed)) / 100.0;
            _sx = gain * (match ? remote.Width / (double)Math.Max(1, local.Width) : 1);
            _sy = gain * (match ? remote.Height / (double)Math.Max(1, local.Height) : 1);
            _rx = _ry = 0;
        }

        private static int Scale(int delta, double ratio, ref double remainder)
        {
            double exact = delta * ratio + remainder;
            int pixels = (int)Math.Round(exact);
            remainder = exact - pixels;
            return pixels;
        }

        public Point Convert(int dx, int dy)
        {
            return new Point(Scale(dx, _sx, ref _rx), Scale(dy, _sy, ref _ry));
        }
    }
}
