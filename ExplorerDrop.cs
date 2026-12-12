using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LanHandoff
{
    internal sealed partial class MainForm
    {
        [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(Point pt);
        [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr handle,uint flags);
        private Badge _marker;
        private Timer _markerTimer;

        private static Point DropPoint(int x,int y,int display)
        {
            var screens=Placement.Monitors();
            var r=screens[Placement.Index(display,screens.Length)];
            return new Point(r.Left+(int)((r.Width-1L)*x/65535),r.Top+(int)((r.Height-1L)*y/65535));
        }

        private void DropMarker(int x,int y,int display)
        {
            if(_marker==null)
            {
                _marker=new Badge {BackColor=Accent,Size=new Size(32,32)};
                _marker.Controls.Add(new Label {Text="+",TextAlign=ContentAlignment.MiddleCenter,ForeColor=DarkText,Font=Face(15,true),Dock=DockStyle.Fill});
                _markerTimer=new Timer { Interval=850 };
                _markerTimer.Tick+=delegate { _marker.Hide(); _markerTimer.Stop(); };
            }
            Point point=DropPoint(x,y,display);
            _marker.Location=new Point(point.X-16,point.Y-16);
            if(!_marker.Visible) _marker.Show();
            _markerTimer.Stop(); _markerTimer.Start();
        }

        private static object Property(object target,string key)
        {
            return target.GetType().InvokeMember(key,BindingFlags.GetProperty,null,target,null);
        }

        // Resolve only an already-open, local Explorer window. Always confirm the path locally.
        private string ExplorerAt(FileJob job)
        {
            if(job.DropX<0) return null;
            if(_marker!=null) _marker.Hide();
            Point p=DropPoint(job.DropX,job.DropY,job.Display);
            IntPtr window=GetAncestor(WindowFromPoint(p),2);
            object shell=null, windows=null;
            try
            {
                Type type=Type.GetTypeFromProgID("Shell.Application");
                shell=Activator.CreateInstance(type);
                windows=type.InvokeMember("Windows",BindingFlags.InvokeMethod,null,shell,null);
                foreach(object item in (IEnumerable)windows)
                {
                    try
                    {
                        if(Convert.ToInt64(Property(item,"HWND"))!=window.ToInt64()) continue;
                        var uri=new Uri((string)Property(item,"LocationURL"));
                        if(uri.IsFile && !uri.IsUnc && Directory.Exists(uri.LocalPath) &&
                            new DriveInfo(Path.GetPathRoot(uri.LocalPath)).DriveType==DriveType.Fixed) return uri.LocalPath;
                    }
                    finally { if(Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
                }
            }
            catch(Exception) { return null; }
            finally
            {
                if(windows!=null && Marshal.IsComObject(windows)) Marshal.ReleaseComObject(windows);
                if(shell!=null) Marshal.ReleaseComObject(shell);
            }
            return null;
        }
    }
}
