using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed class TransferRecord
    {
        public string Name, Peer;
        public long Size;
        public bool Sending, Success;
        public DateTime Utc;

        public static TransferRecord Create(Attachment file, string peer, bool sending, bool success)
        {
            return new TransferRecord { Name = file.IsImage ? "Изображение" : file.Name, Peer = peer,
                Size = file.Size, Sending = sending, Success = success, Utc = DateTime.UtcNow };
        }

        public void Write(BinaryWriter w)
        {
            w.Write(Utc.Ticks); w.Write(Name); w.Write(Peer); w.Write(Size>int.MaxValue?-1:(int)Size);
            if(Size>int.MaxValue) w.Write(Size); w.Write(Sending); w.Write(Success);
        }

        public static TransferRecord Read(BinaryReader r)
        {
            var record = new TransferRecord { Utc = new DateTime(r.ReadInt64(), DateTimeKind.Utc), Name = r.ReadString(),
                Peer = r.ReadString(), Size = r.ReadInt32() };
            if(record.Size==-1) record.Size=r.ReadInt64();
            record.Sending=r.ReadBoolean(); record.Success=r.ReadBoolean();
            return record;
        }
    }

    internal sealed partial class MainForm
    {
        private Action _refreshHistory;

        private void RecordTransfer(TransferRecord item)
        {
            if (_store == null) return;
            try { _store.Record(item); }
            catch (Exception ex) { SetStatus("Не удалось сохранить историю. " + ex.Message, true); }
            if (_refreshHistory != null) _refreshHistory();
        }

        private void ShowHistory()
        {
            if (_store == null) { SetStatus("Профиль недоступен.", true); return; }
            using (var dialog = new Form { Text = "История передач", StartPosition = FormStartPosition.CenterParent,
                ClientSize = new Size(660, 465), MinimumSize = new Size(550, 330), BackColor = Canvas,
                ForeColor = Ink, Font = Face(10), ShowInTaskbar = false, MinimizeBox = false })
            using (var title = Face(11, true))
            {
                var header = new Label { AutoSize = true, Location = new Point(18, 16), ForeColor = Muted };
                var list = new ListBox { Location = new Point(20, 47), Size = new Size(620, 346),
                    Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                    BackColor = PanelInk, ForeColor = Ink, BorderStyle = BorderStyle.None, IntegralHeight = false,
                    DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 66 };
                list.DrawItem += (sender, e) =>
                {
                    if (e.Index < 0) return;
                    var item = (TransferRecord)list.Items[e.Index];
                    var area = Rectangle.Inflate(e.Bounds, -14, -8);
                    using (var fill = new SolidBrush((e.State & DrawItemState.Selected) != 0 ? AccentTint : PanelInk))
                        e.Graphics.FillRectangle(fill, e.Bounds);
                    var flags = TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine;
                    string status = item.Success ? (item.Sending ? "Отправлено" : "Получено") : "Не передано";
                    TextRenderer.DrawText(e.Graphics, status, list.Font, area, item.Success ? Accent : ErrorInk, flags | TextFormatFlags.Right);
                    TextRenderer.DrawText(e.Graphics, item.Name, title, new Rectangle(area.X, area.Y, area.Width - 130, 26), Ink, flags);
                    area.Y += 26;
                    string detail = item.Utc.ToLocalTime().ToString("dd.MM.yyyy  HH:mm") + "    ·    " + FormatSize(item.Size)
                        + (item.Sending ? "    →    " : "    ←    ") + item.Peer;
                    TextRenderer.DrawText(e.Graphics, detail, list.Font, area, Muted, flags);
                };
                var keep = Option("Вести историю", _store.KeepHistory);
                keep.Location = new Point(20, 412);
                keep.Anchor = AnchorStyles.Left | AnchorStyles.Bottom;
                var clear = ToolButton("Очистить", 124);
                var done = ToolButton("Закрыть", 112);
                clear.Location = new Point(392, 410);
                done.Location = new Point(528, 410);
                clear.Anchor = done.Anchor = AnchorStyles.Right | AnchorStyles.Bottom;
                done.DialogResult = DialogResult.Cancel;
                dialog.CancelButton = done;
                dialog.Controls.AddRange(new Control[] { header, list, keep, clear, done });
                _refreshHistory = delegate
                {
                    list.BeginUpdate();
                    list.Items.Clear();
                    list.Items.AddRange(_store.History.ToArray());
                    list.EndUpdate();
                    clear.Enabled = list.Items.Count > 0;
                    header.Text = clear.Enabled ? "Последние передачи   ·   " + list.Items.Count + " из 50" : "История передач пуста";
                };
                clear.Click += delegate
                {
                    if (MessageBox.Show(dialog, "Очистить историю на этом ПК? Файлы останутся на месте.",
                        dialog.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    lock (_store)
                    {
                        var previous = _store.History.ToArray();
                        _store.History.Clear();
                        try { _store.Save(); }
                        catch (Exception ex) { _store.History.AddRange(previous); MessageBox.Show(dialog, ex.Message); }
                    }
                    _refreshHistory();
                };
                keep.CheckedChanged += delegate
                {
                    if (keep.Checked == _store.KeepHistory) return;
                    _store.KeepHistory = keep.Checked;
                    try { _store.Save(); }
                    catch (Exception ex)
                    {
                        _store.KeepHistory = !keep.Checked;
                        keep.Checked = _store.KeepHistory;
                        MessageBox.Show(dialog, ex.Message);
                    }
                };
                try { _refreshHistory(); dialog.ShowDialog(this); }
                finally { _refreshHistory = null; }
            }
        }
    }
}
