using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed class Placement
    {
        public bool Free;
        public int X, Y;
        public int Source, Destination, Offset;
        public int Scale = 100;
        public Placement Copy() { return (Placement)MemberwiseClone(); }

        public static Rectangle[] Monitors()
        {
            Screen[] all = Screen.AllScreens;
            Array.Sort(all, delegate(Screen a, Screen b)
            {
                if (a.Primary != b.Primary) return a.Primary ? -1 : 1;
                return StringComparer.Ordinal.Compare(a.DeviceName, b.DeviceName);
            });
            return Array.ConvertAll(all, s => s.Bounds);
        }

        public static int Index(int index, int count) { return index >= 0 && index < count ? index : 0; }

        public static void SendDisplays(BinaryWriter writer)
        {
            Rectangle[] screens = Monitors();
            writer.Write(screens.Length);
            foreach (Rectangle screen in screens) { writer.Write(screen.Width); writer.Write(screen.Height); }
        }

        public static Size[] ReadDisplays(BinaryReader reader)
        {
            int count = reader.ReadInt32();
            if (count < 1 || count > 64) throw new InvalidDataException("Некорректное число мониторов.");
            Size[] sizes = new Size[count];
            for (int i = 0; i < count; i++)
            {
                int w = reader.ReadInt32(), h = reader.ReadInt32();
                if (w < 1 || w > 65535 || h < 1 || h > 65535) throw new InvalidDataException("Ошибка размера монитора.");
                sizes[i] = new Size(w, h);
            }
            return sizes;
        }

        public Size Scaled(Size remote)
        {
            return new Size(Math.Max(1, remote.Width * Scale / 100), Math.Max(1, remote.Height * Scale / 100));
        }

        public Rectangle Place(Size local, Size remote, PeerPlacement side)
        {
            Size size = Scaled(remote);
            bool vertical = (int)side < 2;
            var joint = new Joint(vertical ? local.Height : local.Width, vertical ? size.Height : size.Width, Offset);
            int start = (int)Math.Round(joint.Start);
            if (vertical) return new Rectangle(side == PeerPlacement.Left ? -size.Width : local.Width, start, size.Width, size.Height);
            return new Rectangle(start, side == PeerPlacement.Above ? -size.Height : local.Height, size.Width, size.Height);
        }

        public Joint Seam(Size local, Size remote, PeerPlacement side)
        {
            Size size = Scaled(remote);
            return (int)side < 2 ? new Joint(local.Height, size.Height, Offset) : new Joint(local.Width, size.Width, Offset);
        }
    }

    // Offset is the distance between the centres in thousandths of the local edge.
    internal struct Joint
    {
        public readonly double Start, Local, Remote;
        public Joint(int local, int remote, int offset)
        {
            Local = Math.Max(1, local);
            Remote = Math.Max(1, remote);
            double overlap = Math.Min(Local, Remote) * 0.1;
            Start = Math.Max(overlap - Remote, Math.Min(Local - overlap,
                (Local - Remote) / 2 + offset * Local / 1000));
        }
        public int Offset { get { return (int)Math.Round((Start + (Remote - Local) / 2) * 1000 / Local); } }
        private static int Unit(double value) { return (int)Math.Round(Math.Max(0, Math.Min(1, value)) * 65535); }
        public int First { get { return Unit(-Start / Remote); } }
        public int Last { get { return Unit((Local - Start) / Remote); } }
        public bool Contains(int local) { return local >= Unit(Start / Local) && local <= Unit((Start + Remote) / Local); }
        public int Across(int local) { return Unit((local * Local / 65535 - Start) / Remote); }
        public int Back(int remote) { return Unit((remote * Remote / 65535 + Start) / Local); }
    }
}
