using System;
using System.Collections;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Windows.Automation;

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

        [DllImport("user32.dll")] private static extern bool LogicalToPhysicalPointForPerMonitorDPI(IntPtr window,ref Point point);

        internal static string DropChild(string parent,string child)
        {
            if(string.IsNullOrEmpty(child)) return parent;
            if(child=="." || child==".." || child.IndexOfAny(Path.GetInvalidFileNameChars())>=0 ||
                child.EndsWith(".") || child.EndsWith(" ")) return null;
            string candidate=Path.Combine(parent,child);
            if(!Directory.Exists(candidate) || (File.GetAttributes(candidate)&FileAttributes.ReparsePoint)!=0) return null;
            return candidate;
        }

        private static string FolderUnderPointer(IntPtr window,Point p,string parent)
        {
            if(!LogicalToPhysicalPointForPerMonitorDPI(window,ref p)) return null;
            var node=AutomationElement.FromPoint(new System.Windows.Point(p.X,p.Y));
            string child=null;
            bool list=false;
            for(int i=0;node!=null && i<18;i++,node=TreeWalker.ControlViewWalker.GetParent(node))
            {
                var state=node.Current;
                if(state.ControlType==ControlType.ListItem || state.ControlType==ControlType.DataItem)
                {
                    if(string.IsNullOrEmpty(state.Name)) return null;
                    child=state.Name;
                }
                if(state.ControlType==ControlType.List || state.ControlType==ControlType.DataGrid) list=true;
                if(state.NativeWindowHandle!=0 && new IntPtr(state.NativeWindowHandle)==window)
                    return list?DropChild(parent,child):null;
            }
            return null;
        }

        // Resolve only an already-open, local Explorer window. Always confirm the path locally.
        private string ExplorerAt(FileJob job)
        {
            if(job.DropX<0 || job.Resuming) return null;
            if(_marker!=null) _marker.Hide();
            Point p=DropPoint(job.DropX,job.DropY,job.Display);
            IntPtr window=GetAncestor(WindowFromPoint(p),2);
            object shell=null, windows=null;
            string parent=null;
            if(window==IntPtr.Zero) return null;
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
                        if(!uri.IsFile || uri.IsUnc || new DriveInfo(Path.GetPathRoot(uri.LocalPath)).DriveType!=DriveType.Fixed ||
                            !Directory.Exists(uri.LocalPath)) return null;
                        if(parent!=null && !string.Equals(parent,uri.LocalPath,StringComparison.OrdinalIgnoreCase)) return null;
                        parent=uri.LocalPath;
                    }
                    finally { if(Marshal.IsComObject(item)) Marshal.ReleaseComObject(item); }
                }
                if(parent!=null) return FolderUnderPointer(window,p,parent);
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
