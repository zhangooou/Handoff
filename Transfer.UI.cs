using System;
using System.Collections.Specialized;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private Button _share;
        private Transfers _transfers;
        private bool _offerOnCopy;
        private uint _lastOffer;
        private bool Connected(Transfers transfer)
        {
            if (transfer == null) return false;
            if (_server != null && transfer == _server.Transfers) return true;
            for (int i = 0; i < 4; i++)
                if (_screens[i] != null && _screens[i].Client.Transfers == transfer) return true;
            return false;
        }

        private void SetupTransfers()
        {
            AllowDrop = true;
            DragEnter += delegate(object sender, DragEventArgs e)
            {
                e.Effect = _transfers != null && (e.AllowedEffect & DragDropEffects.Copy) != 0 && e.Data.GetDataPresent(DataFormats.FileDrop, false) ?
                    DragDropEffects.Copy : DragDropEffects.None;
            };
            DragDrop += delegate(object sender, DragEventArgs e)
            {
                string[] path = DesktopDrop.Files(e.Data, e.AllowedEffect);
                if (path==null || _transfers == null)
                {
                    e.Effect = DragDropEffects.None;
                    SetStatus("Выберите файлы или папки.", true);
                    return;
                }
                Transfers target = _transfers;
                e.Effect = DragDropEffects.Copy;
                Post(delegate { OfferFiles(path, target); });
            };
        }

        private void ShareMenu()
        {
            if (_transfers == null) { ShowHistory(); return; }
            var menu = new ContextMenuStrip();
            menu.Items.Add("Выбрать файлы…", null, delegate
            {
                using (var file = new OpenFileDialog { CheckFileExists = true, Multiselect = true })
                    if (file.ShowDialog(this) == DialogResult.OK) OfferFiles(file.FileNames);
            });
            menu.Items.Add("Выбрать папку…",null,delegate
            {
                using(var box=new FolderBrowserDialog())
                    if(box.ShowDialog(this)==DialogResult.OK) OfferFiles(new[]{box.SelectedPath});
            });
            menu.Items.Add("Активные передачи",null,delegate { FileManager(); });
            menu.Items.Add("Из буфера  ·  Ctrl+V", null, delegate { OfferClipboard(true); });
            var copy = new ToolStripMenuItem("Предлагать при копировании") { Checked = _offerOnCopy };
            copy.Click += delegate { _offerOnCopy = !_offerOnCopy; _lastOffer = NativeMethods.GetClipboardSequenceNumber(); };
            menu.Items.Add(copy);
            var drop = new ToolStripMenuItem("Отправлять через край экрана") { Checked = _edgeDrop };
            drop.Click += delegate { ToggleDrop(!_edgeDrop); };
            menu.Items.Add(drop);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("История передач", null, delegate { ShowHistory(); });
            menu.Closed += delegate { menu.Dispose(); };
            menu.Show(_share, 0, _share.Height);
        }

        private void BindTransfers()
        {
            Transfers next = _controller != null ? _controller.Transfers : _server != null ? _server.Transfers : null;
            _share.Text = next == null ? "История" : "Передать";
            if (next == null && _edgeDrop) ToggleDrop(false);
            for (int i = 0; i < 4; i++)
                if (_screens[i] != null) BindPeer(_screens[i].Client.Transfers, _screens[i].Device.Host);
            if (_server != null) BindPeer(next, "Основной ПК");
            if (_transfers == next) return;
            _transfers = next;
            _offerOnCopy = false;
            _lastOffer = NativeMethods.GetClipboardSequenceNumber();
        }

        private void BindPeer(Transfers next, string senderName)
        {
            if (next == null || next.Offer != null) return;
            BindFiles(next,senderName);
            string destination = null;
            Attachment automatic = null;
            next.Finished = (a, ok) =>
            {
                var entry = TransferRecord.Create(a, senderName, true, ok);
                Post(delegate
                {
                    if (Connected(next)) SetStatus(senderName + (ok ? " · Данные приняты." : " · Передача отменена."), false);
                    RecordTransfer(entry);
                });
            };
            next.Received = a => Post(delegate
            {
                bool stillEnabled=automatic!=a || (next==_transfers && _clipboardCheck.Checked && AutoFormat(a));
                automatic=null;
                if (stillEnabled && Connected(next) && next.Permitted(a) && (!(a.IsImage || a.Format!=0) || !PrivateClipboard())) FinishTransfer(next, a, destination, senderName);
                else next.Complete(a,false);
                destination = null;
            });
            next.Offer = a => Post(delegate
            {
                if (!Connected(next)) { next.Decide(a, false); return; }
                var consent=next.Clipboard==null?null:next.Clipboard.Consent;
                bool auto=consent!=null && next==_transfers && AutoFormat(a) && !PrivateClipboard();
                if(auto) a.Consent=consent;
                if (!auto && !Visible) ShowFromTray();
                bool accept = false;
                try
                {
                    if((a.IsImage || a.Format!=0) && PrivateClipboard()) accept=false;
                    else if(auto) accept=true;
                    else if(a.Format!=0) accept=Ask(senderName+" · Принять форматированный текст в буфер?");
                    else if (a.IsImage) accept = Ask(senderName + " • Принять изображение " + a.Width + " × " + a.Height + " в буфер обмена?");
                    else
                    {
                        using (var save = new SaveFileDialog { Title = senderName + "  ·  Входящий файл  ·  " + FormatSize(a.Size),
                            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                            RestoreDirectory = true,
                            FileName = a.Name, AddExtension = false, OverwritePrompt = true })
                        {
                            if (save.ShowDialog(this) == DialogResult.OK && Connected(next))
                            {
                                if (File.Exists(save.FileName)) SetStatus("Выберите новое имя. Замена файлов отключена.", true);
                                else { destination = save.FileName; accept = true; }
                            }
                        }
                    }
                }
                catch (Exception ex) { SetStatus(ex.Message, true); }
                finally
                {
                    bool agreed = accept && Connected(next) && next.Permitted(a);
                    automatic=auto && agreed?a:null;
                    next.Decide(a, agreed);
                    if (!agreed) RecordTransfer(TransferRecord.Create(a, senderName, false, false));
                }
            });
        }

        private bool Ask(string prompt)
        {
            return MessageBox.Show(this, prompt, "LanHandoff", MessageBoxButtons.YesNo,
                MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        private static string FormatSize(long size)
        {
            string[] units={"Б","КБ","МБ","ГБ","ТБ","ПБ"};
            double value=size;
            int unit=0;
            while(value>=1024 && unit<units.Length-1) { value/=1024; unit++; }
            return value.ToString(unit==0?"0":"0.0")+" "+units[unit];
        }

        private bool OfferClipboard(bool manual)
        {
            Transfers target = _transfers;
            if (target == null) return false;
            uint sequence = NativeMethods.GetClipboardSequenceNumber();
            var consent=target.Clipboard==null?null:target.Clipboard.Consent;
            bool auto=consent!=null && _store!=null;
            if (!manual && ((!_offerOnCopy && !auto) || sequence == _lastOffer)) return false;
            if(manual && PrivateClipboard()) {SetStatus("Буфер исключён для этого приложения.",true);return true;}
            try
            {
                _lastOffer = sequence;
                if ((manual || _offerOnCopy) && Clipboard.ContainsFileDropList())
                {
                    StringCollection paths = Clipboard.GetFileDropList();
                    if(paths.Count>0) { var files=new string[paths.Count]; paths.CopyTo(files,0); OfferFiles(files); }
                    return true;
                }
                if((manual || _offerOnCopy || (auto && _store.Prefs.AutoFormat)) && target.Access.Clipboard)
                {
                    var formatted=FormattedClipboard();
                    if(formatted!=null)
                    {
                        if(!manual && auto && AutoFormat(formatted)) formatted.Consent=consent;
                        else if(!Ask("Отправить текст с форматированием?")) return true;
                        if(_transfers==target) target.Start(formatted);
                        return true;
                    }
                }
                if ((manual || _offerOnCopy || (auto && _store.Prefs.AutoImage)) && target.Access.Clipboard && Clipboard.ContainsImage())
                {
                    using (Image img = Clipboard.GetImage())
                    {
                        if (img != null && ((!manual && auto && _store.Prefs.AutoImage) || Ask("Отправить изображение " + img.Width + " × " + img.Height + "?")) && _transfers == target)
                        {
                            var attachment=Attachment.FromImage(img);
                            if(!manual && auto && _store.Prefs.AutoImage) attachment.Consent=consent;
                            target.Start(attachment);
                            SetStatus("Ожидание ответа получателя.", false);
                        }
                    }
                    return true;
                }
                if (manual) SetStatus("Скопируйте файл или изображение.", true);
            }
            catch (Exception ex) { SetStatus(ex.Message, true); }
            return false;
        }

        private void FinishTransfer(Transfers target, Attachment a, string destination, string senderName)
        {
            bool success = false;
            try
            {
                if(a.Format!=0){ PasteFormatted(a); success=true; }
                else if (a.IsImage)
                {
                    using (Bitmap image = a.ToBitmap()) Clipboard.SetImage(image);
                    success = true;
                }
                else
                {
                    using (var file = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                        file.Write(a.Data, 0, a.Size);
                    success = true;
                    if (target == _transfers) Clipboard.SetFileDropList(new StringCollection { destination });
                }
                _lastOffer = NativeMethods.GetClipboardSequenceNumber();
                if (CurrentClipboard != null) CurrentClipboard.MarkHandled(_lastOffer);
                SetStatus(a.Format!=0?"Текст в буфере.":a.IsImage ? "Изображение в буфере. Нажмите Ctrl+V." : "Файл сохранён. " + Path.GetFileName(destination), false);
            }
            catch (Exception ex) { SetStatus((success ? "Файл сохранён. " : "") + ex.Message, true); }
            finally
            {
                target.Complete(a, success);
                RecordTransfer(TransferRecord.Create(a, senderName, false, success));
            }
        }
    }
}
