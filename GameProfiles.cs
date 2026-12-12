using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed class GameProfile
    {
        public string Name;
        public bool Pause = true;
        public int Speed = 100;
        public override string ToString() { return Name; }
        public GameProfile Copy() { return (GameProfile)MemberwiseClone(); }

        public static GameProfile Find(List<GameProfile> profiles, string name)
        {
            return profiles.Find(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out int processId);

        public static GameProfile Active(List<GameProfile> profiles)
        {
            if (profiles.Count == 0) return null;
            return Find(profiles,Foreground());
        }
        public static string Foreground(){ return ProcessName(GetForegroundWindow()); }
        public static string ProcessName(IntPtr window)
        {
            int id;
            GetWindowThreadProcessId(window, out id);
            if (id <= 0) return null;
            try
            {
                using (Process process = Process.GetProcessById(id))
                    return process.ProcessName + ".exe";
            }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }
    }

    internal sealed partial class MainForm
    {
        private void ProfileDialog(Form owner, List<GameProfile> draft)
        {
            using (var box = new Form { Text = "Профили игр", StartPosition = FormStartPosition.CenterParent,
                BackColor = PanelInk, ForeColor = Ink, Font = Face(10), FormBorderStyle = FormBorderStyle.FixedDialog,
                ClientSize = new Size(508, 393), MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false })
            {
                var profiles = draft.ConvertAll(p => p.Copy());
                var title = Caption(box, "Настройки активной игры", 14, Ink, true);
                title.SetBounds(20,14,460,32);
                var hint = Caption(box, "Выберите EXE игры. Профиль действует, пока её окно активно.", 9, Muted);
                hint.SetBounds(20,48,470,26);
                var list = Add(box, new ListBox { BackColor = InputFill, ForeColor = Ink, BorderStyle = BorderStyle.None });
                list.SetBounds(22,84,302,140);
                var add = Command(box, "Добавить…", null, delegate
                {
                    using (var open = new OpenFileDialog { Filter = "Приложения Windows|*.exe", RestoreDirectory = true })
                    {
                        if (open.ShowDialog(box) != DialogResult.OK) return;
                        string name = Path.GetFileName(open.FileName);
                        GameProfile p = GameProfile.Find(profiles, name);
                        if (p == null && profiles.Count < 64)
                        {
                            p = new GameProfile { Name = name };
                            profiles.Add(p);
                            list.Items.Add(p);
                        }
                        if (p != null) list.SelectedItem = p;
                    }
                });
                add.SetBounds(338,84,148,38);
                var remove = Command(box, "Удалить", null, delegate
                {
                    int i = list.SelectedIndex;
                    if (i < 0) return;
                    profiles.RemoveAt(i);
                    list.Items.RemoveAt(i);
                    if (profiles.Count > 0) list.SelectedIndex = Math.Min(i, profiles.Count-1);
                });
                remove.SetBounds(338,133,148,38);
                var pause = Add(box, new Switch("Блокировать переходы в этой игре"));
                pause.SetBounds(22,231,464,30);
                Caption(box, "Скорость на удалённом ПК, %",10,Ink).SetBounds(22,271,298,36);
                var speed = Add(box,new NumericUpDown { Minimum=25, Maximum=300, Increment=5,
                    BackColor=InputFill, ForeColor=Ink, BorderStyle=BorderStyle.FixedSingle });
                speed.SetBounds(374,278,112,32);
                Action sync = delegate
                {
                    var p = list.SelectedItem as GameProfile;
                    pause.Enabled = remove.Enabled = p != null;
                    pause.Checked = p != null && p.Pause;
                    speed.Enabled = p != null && !p.Pause;
                    speed.Value = p == null ? 100 : p.Speed;
                };
                list.SelectedIndexChanged += delegate { sync(); };
                pause.CheckedChanged += delegate
                {
                    var p = list.SelectedItem as GameProfile;
                    if (p != null) { p.Pause = pause.Checked; speed.Enabled = !p.Pause; }
                };
                speed.ValueChanged += delegate
                {
                    var p = list.SelectedItem as GameProfile;
                    if (p != null) p.Speed = (int)speed.Value;
                };
                foreach (var p in profiles) list.Items.Add(p);
                if (profiles.Count > 0) list.SelectedIndex=0;
                sync();
                var done = Add(box,new AppButton("Готово") { Primary=true, DialogResult=DialogResult.OK });
                done.SetBounds(338,334,148,38);
                var cancel = Add(box,new AppButton("Отмена") { DialogResult=DialogResult.Cancel });
                cancel.SetBounds(210,334,118,38);
                box.CancelButton=cancel;
                if (box.ShowDialog(owner)==DialogResult.OK)
                {
                    draft.Clear();
                    draft.AddRange(profiles);
                }
            }
        }
    }
}
