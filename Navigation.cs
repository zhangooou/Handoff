using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;
using System.Runtime.InteropServices;
using System.Collections.Generic;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        private Panel _rail;
        private AppButton[] _links;
        private Label _version;
        private readonly Dictionary<string,Image> _wallpapers=new Dictionary<string,Image>();
        private ControllerClient _highlight;
        private Form _small;
        private string[] _titles={"Экраны","Устройства","Передачи","Буфер обмена","Профили","Клавиши и игры","Диагностика","Мини-режим","Настройки"};
        private void Sidebar()
        {
            _rail=Add(_page,new Panel { BackColor=PanelInk });
            _rail.Paint+=(s,e)=>
            {
                BrandArtwork.DrawMark(e.Graphics,new RectangleF(Px(14),Px(21),Px(32),Px(32)),false);
                if(_rail.Width>Px(100))
                    using(var font=Face(14,true)) TextRenderer.DrawText(e.Graphics,"LanHandoff",font,new Point(Px(53),Px(23)),Ink);
                using(var pen=new Pen(Line)) e.Graphics.DrawLine(pen,_rail.Width-1,0,_rail.Width-1,_rail.Height);
            };
            string[] icons={"screen","devices","send","clipboard","layers","keys","graph","mini","gear"};
            Action[] actions={delegate {_map.Focus();_viewport.ScrollControlIntoView(_nav);},DevicesDialog,FileManager,ClipboardDialog,
                SpacesDialog,ControlsDialog,Diagnostics,Mini,SettingsDialog};
            _links=new AppButton[icons.Length];
            for(int i=0;i<_links.Length;i++)
            {
                int index=i;
                var link=Command(_rail,_titles[i],icons[i],delegate
                {
                    if(index==0 || _store!=null) actions[index]();
                },_titles[i]);
                link.Nav=true; link.Selected=i==0;
                _links[i]=link;
            }
            _version=Caption(_rail,"LanHandoff   /   2.3 RC2",9,Muted);
        }

        private void LayoutRail(int rail,int height)
        {
            bool full=rail>100;
            At(_rail,0,0,rail,height);
            for(int i=0;i<_links.Length;i++)
            {
                _links[i].Text=full?_titles[i]:"";
                At(_links[i],full?12:6,92+i*49+(i>=7?29:0),rail-(full?24:12),42);
            }
            _version.Visible=full;
            At(_version,24,Math.Min(height-65,660),150,36);
        }

        private void Mini()
        {
            if(_small!=null && !_small.IsDisposed){_small.Activate();return;}
            var f=_small=Dialog("LanHandoff",325,166);
            f.TopMost=true;
            var info=Caption(f,"",11,Accent,true); info.SetBounds(20,16,280,32);
            var pause=Command(f,"Пауза",null,delegate{_game.Checked=!_game.Checked;});
            pause.SetBounds(18,58,140,38);
            var clip=Command(f,"Буфер",null,delegate{_clipboardCheck.Checked=!_clipboardCheck.Checked;});
            clip.SetBounds(166,58,140,38);
            Command(f,"Развернуть","expand",delegate {f.Close();}).SetBounds(18,108,288,38);
            var timer=new Timer {Interval=500};
            Action refresh=delegate
            {
                info.Text=Current==null?_stateLabel.Text:Current.Device.Caption+"   ·   "+Current.Client.Quality;
                pause.Text=_game.Checked?"Продолжить":"Пауза";
                pause.Enabled=!_targetMode.Checked;
                clip.Enabled=CanClipboard();
                clip.Text=_clipboardCheck.Checked?"Буфер включён":"Буфер выкл.";
            };
            timer.Tick+=delegate {refresh();};
            f.FormClosed += delegate
            {
                timer.Dispose();
                _small = null;
                if (!_allowExit && !IsDisposed) Post(ShowFromTray);
            };
            refresh(); timer.Start(); f.Show(); Hide();
        }

        private void Notify(string text)
        {
            if(_store==null || !_store.Prefs.Notify || _trayIcon==null || _allowExit) return;
            _trayIcon.ShowBalloonTip(3000,"LanHandoff",text,ToolTipIcon.Info);
        }

        private Image Wallpaper(string encoded)
        {
            if(string.IsNullOrEmpty(encoded)) return null;
            Image value;
            if(_wallpapers.TryGetValue(encoded,out value)) return value;
            try
            {
                using(var data=new MemoryStream(Convert.FromBase64String(encoded)))
                using(var original=Image.FromStream(data)) value=new Bitmap(original);
                _wallpapers[encoded]=value;
                return value;
            }
            catch(ArgumentException){ return null; }
            catch(FormatException){ return null; }
        }

        private static string PickWallpaper(Form owner,string current)
        {
            using(var open=new OpenFileDialog {Filter="Изображения|*.jpg;*.jpeg;*.png;*.bmp",RestoreDirectory=true})
            {
                if(open.ShowDialog(owner)!=DialogResult.OK) return current;
                try
                {
                    using(var image=Image.FromFile(open.FileName))
                    using(var thumb=new Bitmap(image,480,270))
                    using(var data=new MemoryStream())
                    {
                        thumb.Save(data,System.Drawing.Imaging.ImageFormat.Jpeg);
                        return Convert.ToBase64String(data.ToArray());
                    }
                }
                catch(Exception ex){MessageBox.Show(owner,ex.Message);return current;}
            }
        }

        private static bool WindowsLight()
        {
            return Convert.ToInt32(Microsoft.Win32.Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1))!=0;
        }

        private void ApplyAppearance()
        {
            var p=_store.Prefs;
            ApplyPalette(p.SystemTheme?WindowsLight():_store.Light,_store.AccentIndex);
            int backdrop=p.Backdrop;
            NativeMethods.DwmSetWindowAttribute(Handle,38,ref backdrop,sizeof(int));
        }
    }
}
