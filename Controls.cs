using System;
using System.Drawing;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed class EdgeGuard
    {
        public static bool CanCross(Rectangle area,Point p,int edge,int corner)
        {
            int lo=edge<2?p.Y-area.Top:p.X-area.Left;
            int size=edge<2?area.Height:area.Width;
            return lo>=corner && lo<size-corner;
        }
        public static bool Matches(int chord, int key, Keys modifiers)
        {
            return (chord & (int)Keys.KeyCode)==key && (chord & (int)Keys.Modifiers)==(int)modifiers;
        }
    }

    internal sealed partial class MainForm
    {
        private static string Chord(int code)
        {
            return new KeysConverter().ConvertToString((Keys)code);
        }

        private void ControlsDialog()
        {
            if(_store==null) return;
            var p=_store.Prefs;
            using(var f=Dialog("Переходы и клавиши",530,564))
            {
                Caption(f,"Переходы между экранами",15,Ink,true).SetBounds(22,16,474,38);
                var delay=Number(f,"Задержка у края, мс",64,0,1000,p.Delay);
                var corner=Number(f,"Защита углов, пикс.",106,0,300,p.Corner);
                Caption(f,"Удерживать для перехода",10,Ink).SetBounds(24,146,266,34);
                var mod=new ComboBox { DropDownStyle=ComboBoxStyle.DropDownList,BackColor=InputFill,ForeColor=Ink };
                mod.Items.AddRange(new[]{"Без клавиши","Shift","Ctrl","Alt"});
                mod.SetBounds(324,150,180,34);
                mod.SelectedIndex=p.Modifier;
                f.Controls.Add(mod);
                Caption(f,"Нажмите поле и введите сочетание с Ctrl, Alt или Shift.",10,Muted).SetBounds(24,198,490,26);
                var keys=(int[])p.KeysForScreen.Clone();
                var values=new int[6];
                for(int i=0;i<5;i++) values[i]=keys[i]|p.ShortcutModifiers;
                values[5]=p.PauseKey;
                for(int i=0;i<6;i++)
                {
                    int n=i;
                    Caption(f,i==0?"Этот ПК":i==5?"Пауза · двойное нажатие":"Экран "+(i+1),10,Ink).SetBounds(24,236+i*41,239,33);
                    var field=new TextBox { ReadOnly=true,BackColor=InputFill,ForeColor=Ink,Text=Chord(values[i]) };
                    field.SetBounds(272,241+i*41,232,32);
                    field.KeyDown+=(sender,e)=>
                    {
                        if(e.KeyCode==Keys.Escape) return;
                        e.SuppressKeyPress=true;
                        if(e.KeyCode==Keys.ShiftKey || e.KeyCode==Keys.Menu || e.KeyCode==Keys.ControlKey ||
                            e.Modifiers==Keys.None || e.KeyData==(Keys.Control|Keys.Alt|Keys.F12)) return;
                        values[n]=(int)e.KeyData;
                        field.Text=Chord(values[n]);
                    };
                    f.Controls.Add(field);
                }
                var done=Command(f,"Сохранить",null,delegate
                {
                    if(new System.Collections.Generic.HashSet<int>(values).Count!=6)
                    { MessageBox.Show(f,"Сочетания должны различаться."); return; }
                    Array.Copy(values,keys,5);
                    p.KeysForScreen=keys; p.ShortcutModifiers=0; p.PauseKey=values[5];
                    p.Delay=(int)delay.Value; p.Corner=(int)corner.Value; p.Modifier=mod.SelectedIndex;
                    SavePreferences(); f.Close();
                });
                done.Primary=true;
                done.SetBounds(345,500,159,42);
                Command(f,"Профили игр",null,delegate
                {
                    var games=_store.Games.ConvertAll(g=>g.Copy());
                    ProfileDialog(f,games); _store.Games=games; SavePreferences();
                }).SetBounds(22,500,159,42);
                if(_hooks!=null) _hooks.EditingShortcuts=true;
                try { f.ShowDialog(this); }
                finally { if(_hooks!=null) _hooks.EditingShortcuts=false; }
            }
        }

        private void SavePreferences()
        {
            try { _store.Save(); RefreshGuard(); UpdateTrayStatus(); }
            catch(Exception ex){SetStatus(ex.Message,true);}
        }

        private static Form Dialog(string text,int width,int height)
        {
            return new Form { Text=text,Font=Face(10),ForeColor=Ink,BackColor=Canvas,
                ClientSize=new Size(width,height),ShowInTaskbar=false,StartPosition=FormStartPosition.CenterParent,
                MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog,AutoScroll=true };
        }

        private NumericUpDown Number(Control host,string text,int y,int low,int high,int value)
        {
            Caption(host,text,10,Ink).SetBounds(24,y,274,34);
            var n=new NumericUpDown {Minimum=low,Maximum=high,Value=value,BackColor=InputFill,ForeColor=Ink};
            n.SetBounds(324,y+4,180,30); host.Controls.Add(n);
            return n;
        }
    }
}
