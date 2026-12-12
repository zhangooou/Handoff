using System.Collections.Generic;
using System.Windows.Forms;

namespace LanHandoff
{
    public sealed class DeviceOptions
    {
        public string Name="", Mac="", Wallpaper="";
        public bool Restore;
        internal ResumeSlot Resume=new ResumeSlot();
        public int Speed=100, Number;
        public int Disconnects, Reconnects;
        public bool Interrupted;

        public void Lost()
        {
            Disconnects++;
            Interrupted=true;
        }

        public void Connected()
        {
            if(Interrupted) Reconnects++;
            Interrupted=false;
        }
        public bool Mouse=true, Keyboard=true, Clipboard=true, Files=true;
    }

    public sealed class Preferences
    {
        public DeviceOptions Controller=new DeviceOptions();
        public int Backdrop=2;
        public string Wallpaper="";
        public int Delay, Corner, Modifier, Color;
        public bool SystemTheme, AutoImage, AutoFormat;
        public bool Notify=true;
        public string Exclude="KeePass.exe;KeePassXC.exe;1Password.exe;Bitwarden.exe";
        public int[] KeysForScreen={112,113,114,115,116};
        public int ShortcutModifiers=(int)(Keys.Control|Keys.Alt);
        public int PauseKey=(int)(Keys.Control|Keys.Alt|Keys.F10);
        public List<string> Events=new List<string>();
        public Dictionary<string,string> Spaces=new Dictionary<string,string>();
    }
}
