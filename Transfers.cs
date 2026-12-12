using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LanHandoff
{
    internal sealed class Attachment
    {
        public const int Limit = 32 * 1024 * 1024;
        public string Name;
        public int Width, Height, Size, Format;
        public byte[] Data;
        public object Consent; // Local only. Manual offers use an explicit confirmation instead.
        public bool IsImage { get { return Width != 0; } }

        public void Validate()
        {
            if(Format<0 || Format>2 || (Format!=0 && (IsImage || Size>2*WireProtocol.MaxClipboardBytes+8))) throw new InvalidDataException();
            if (Size < 0 || Size > Limit || Width < 0 || Height < 0 || Width > 8192 || Height > 8192 ||
                (IsImage && (Height == 0 || Width * Height * 4 != Size)) || (!IsImage && Height != 0))
                throw new InvalidDataException("Допустимо до 32 МБ и 8192 пикселей по стороне.");
            if (string.IsNullOrWhiteSpace(Name) || Encoding.UTF8.GetByteCount(Name) > 512 ||
                Name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Name.EndsWith(".") || Name.EndsWith(" "))
                throw new InvalidDataException("Недопустимое имя файла.");
            foreach (char ch in Name)
                if (char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format)
                    throw new InvalidDataException("Недопустимое имя файла.");
        }

        public static Attachment FromFile(string path)
        {
            using (FileStream file = File.OpenRead(path))
            {
                var a = new Attachment { Name = Path.GetFileName(path), Size = checked((int)file.Length) };
                a.Validate();
                a.Data = new BinaryReader(file).ReadBytes(a.Size);
                if (a.Data.Length != a.Size) throw new EndOfStreamException();
                return a;
            }
        }

        public static Attachment FromImage(Image source)
        {
            var a = new Attachment { Name = "image", Width = source.Width, Height = source.Height,
                Size = checked(source.Width * source.Height * 4) };
            a.Validate();
            a.Data = new byte[a.Size];
            using (var bmp = new Bitmap(a.Width, a.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(bmp)) g.DrawImageUnscaled(source, 0, 0);
                a.CopyPixels(bmp, false);
            }
            return a;
        }

        public Bitmap ToBitmap()
        {
            Validate();
            var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb);
            CopyPixels(bitmap, true);
            return bitmap;
        }

        private void CopyPixels(Bitmap bmp, bool write)
        {
            BitmapData pixels = bmp.LockBits(new Rectangle(0, 0, Width, Height),
                write ? ImageLockMode.WriteOnly : ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try
            {
                int line = Width * 4;
                for (int y = 0; y < Height; y++)
                {
                    IntPtr row = IntPtr.Add(pixels.Scan0, pixels.Stride * y);
                    if (write) Marshal.Copy(Data, y * line, row, line);
                    else Marshal.Copy(row, Data, y * line, line);
                }
            }
            finally { bmp.UnlockBits(pixels); }
        }
    }

    // One pending offer per direction. Only the header is sent before the recipient agrees.
    internal sealed class Transfers
    {
        private const int Chunk = 32768;
        private readonly Action<InputPacket> _queue;
        private Attachment _incoming, _outgoing;
        private bool _approved, _sending, _delivered;
        private int _received, _sent;
        public Action<Attachment> Offer, Received;
        public Action<Attachment, bool> Finished;

        public DeviceOptions Access=new DeviceOptions();
        public ClipboardSession Clipboard;
        public bool Permitted(Attachment item)
        {
            if (!item.IsImage && item.Format == 0) return Access.Files;
            return Access.Clipboard && (item.Consent == null || (Clipboard != null && item.Consent == Clipboard.Consent));
        }
        public readonly FilePipe Files;
        public Transfers(Action<InputPacket> queue) { _queue = queue; Files=new FilePipe(queue); }

        public void Start(Attachment a)
        {
            a.Validate();
            if(!Permitted(a)) throw new IOException("Обмен отключён в правах устройства.");
            if (a.Data == null || a.Data.Length != a.Size) throw new InvalidDataException();
            lock (this)
            {
                if (_outgoing != null) throw new InvalidOperationException("Дождитесь завершения передачи.");
                _outgoing = a;
                _sent = 0;
                _queue(new InputPacket { Type = WireMessage.Offer, Attachment = a });
            }
        }

        public void Decide(Attachment offer, bool accept)
        {
            lock (this)
            {
                if (_incoming != offer || _approved) return;
                accept = accept && Permitted(offer);
                _approved = accept;
                if (accept) offer.Data = new byte[offer.Size];
                else _incoming = null;
                _queue(new InputPacket { Type = WireMessage.Decision, Down = accept });
            }
        }

        public void Complete(Attachment a, bool ok)
        {
            lock (this)
            {
                if (_incoming != a || !_approved || _received != a.Size) return;
                _incoming = null;
                _approved = false;
                _queue(new InputPacket { Type = WireMessage.Receipt, Down = ok });
            }
        }

        public static void WriteHeader(BinaryWriter writer, Attachment a)
        {
            byte[] name = Encoding.UTF8.GetBytes(a.Name);
            writer.Write(name.Length);
            writer.Write(name);
            writer.Write(a.Size);
            writer.Write(a.Width);
            writer.Write(a.Height); writer.Write(a.Format);
        }

        // Schedule only one block at a time so key events can pass between blocks.
        private void NextBlock()
        {
            int count = Math.Min(Chunk, _outgoing.Size - _sent);
            _queue(new InputPacket { Type = WireMessage.Block, A = _sent, B = count, Attachment = _outgoing });
            _sent += count;
        }

        public void AfterBlock()
        {
            lock (this)
                if (_outgoing != null && _sending && _sent < _outgoing.Size) NextBlock();
        }

        public void Read(WireMessage type, BinaryReader reader)
        {
            if (type == WireMessage.Offer)
            {
                int n = reader.ReadInt32();
                if (n < 1 || n > 512 || _incoming != null) throw new InvalidDataException();
                Attachment a = new Attachment { Name = new UTF8Encoding(false, true).GetString(reader.ReadBytes(n)),
                    Size = reader.ReadInt32(), Width = reader.ReadInt32(), Height = reader.ReadInt32(), Format=reader.ReadInt32() };
                a.Validate();
                _incoming = a;
                _received = 0;
                _delivered = false;
                var offer = Offer;
                if (offer == null || !Permitted(a)) Decide(a, false); else offer(a);
            }
            else if (type == WireMessage.Block)
            {
                int count = reader.ReadInt32();
                Attachment done = null;
                lock (this)
                {
                    if (!_approved || _delivered || _incoming == null) throw new InvalidDataException();
                    // A revoked sender writes an abort marker instead of the next block.
                    if (count == -1)
                    {
                        _approved = false;
                        _incoming = null;
                        _queue(new InputPacket { Type = WireMessage.Receipt, Down = false });
                        return;
                    }
                    if (count != Math.Min(Chunk, _incoming.Size - _received))
                        throw new InvalidDataException();
                    byte[] bytes = reader.ReadBytes(count);
                    if (bytes.Length != count) throw new EndOfStreamException();
                    Buffer.BlockCopy(bytes, 0, _incoming.Data, _received, count);
                    _received += count;
                    if (_received == _incoming.Size) { _delivered = true; done = _incoming; }
                }
                if (done != null)
                {
                    if (Permitted(done)) Received(done);
                    else Complete(done, false);
                }
            }
            else
            {
                bool ok = reader.ReadBoolean();
                Attachment result;
                lock (this)
                {
                    if (_outgoing == null || (type == WireMessage.Decision) == _sending)
                        throw new InvalidDataException();
                    if (ok && type == WireMessage.Decision)
                    {
                        _sending = true;
                        NextBlock();
                        return;
                    }
                    _sending = false;
                    result = _outgoing;
                    _outgoing = null;
                }
                if (Finished != null) Finished(result, ok);
            }
        }
    }
}
