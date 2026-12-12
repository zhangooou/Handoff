using System;
using System.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();

        private bool PrivateClipboard()
        {
            if(_store==null) return false;
            string rules=_store.Prefs.Exclude;
            if(string.IsNullOrWhiteSpace(rules)) return false;
            var owner=GameProfile.ProcessName(GetClipboardOwner());
            var active=GameProfile.Foreground();
            foreach(string rule in rules.Split(';'))
                if(rule.Trim().Length!=0 && (string.Equals(owner,rule.Trim(),StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(active,rule.Trim(),StringComparison.OrdinalIgnoreCase))) return true;
            return false;
        }

        private bool CanClipboard()
        {
            return (_store==null || (Current!=null?Current.Device.Options.Clipboard:_store.Prefs.Controller.Clipboard));
        }

        private void ClipboardDialog()
        {
            using(var f=Dialog("Буфер обмена",548,448))
            {
                var p=_store.Prefs;
                Caption(f,"Обмен между выбранными ПК",15,Ink,true).SetBounds(20,16,500,44);
                var sync=Add(f,new Switch("Общий буфер обмена"){Checked=_clipboardCheck.Checked,Enabled=CanClipboard()});
                var rich=Add(f,new Switch("Форматирование без запроса · HTML и RTF"){Checked=p.AutoFormat});
                var image=Add(f,new Switch("Изображения без запроса · до 32 МиБ"){Checked=p.AutoImage});
                sync.SetBounds(22,67,502,36);
                rich.SetBounds(22,112,502,36);
                image.SetBounds(22,157,502,36);
                Caption(f,"Обмен без запроса работает при включённом общем буфере.\nВключайте его только для доверенных ПК.",9,Muted).SetBounds(22,198,502,58);
                Caption(f,"Исключить приложения · имена EXE через точку с запятой",10,Ink).SetBounds(22,265,502,36);
                var rules=Add(f,new TextBox {Text=p.Exclude,MaxLength=1500,BackColor=InputFill,ForeColor=Ink});
                rules.SetBounds(22,308,502,30);
                var done=Command(f,"Сохранить",null,delegate
                {
                    p.AutoFormat=rich.Checked; p.AutoImage=image.Checked; p.Exclude=rules.Text;
                    _clipboardCheck.Checked=sync.Checked && CanClipboard(); SavePreferences(); f.Close();
                });
                done.Primary=true; done.SetBounds(360,380,164,42);
                f.ShowDialog(this);
            }
        }

        private bool AutoFormat(Attachment a)
        {
            return _store!=null && CurrentClipboard!=null && CurrentClipboard.Enabled &&
                (a.IsImage?_store.Prefs.AutoImage:a.Format!=0 && _store.Prefs.AutoFormat);
        }

        private static Attachment FormattedClipboard()
        {
            string format=Clipboard.ContainsData(DataFormats.Rtf)?DataFormats.Rtf:
                Clipboard.ContainsData(DataFormats.Html)?DataFormats.Html:null;
            if(format==null) return null;
            string data=Clipboard.GetData(format) as string;
            if(string.IsNullOrEmpty(data)) return null;
            using(var ms=new MemoryStream())
            using(var writer=new BinaryWriter(ms))
            {
                WireProtocol.WriteClipboardText(writer,Clipboard.GetText());
                WireProtocol.WriteClipboardText(writer,data);
                return new Attachment {Name="Форматированный текст",Format=format==DataFormats.Rtf?1:2,Data=ms.ToArray(),Size=(int)ms.Length};
            }
        }

        private static void PasteFormatted(Attachment a)
        {
            using(var r=new BinaryReader(new MemoryStream(a.Data)))
            {
                var obj=new DataObject();
                obj.SetData(DataFormats.UnicodeText,WireProtocol.ReadClipboardText(r));
                obj.SetData(a.Format==1?DataFormats.Rtf:DataFormats.Html,WireProtocol.ReadClipboardText(r));
                Clipboard.SetDataObject(obj,true);
            }
        }
    }
}
