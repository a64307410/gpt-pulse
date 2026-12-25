using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Pulse
{
    internal static class Host
    {
        internal const string PanelEvent=@"Local\PulseChatMonitor_1";
        internal const string WatchEvent=@"Local\PulseChatWatcher_11";
        internal static readonly string Link = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Startup),"ChatGPT Pulse.lnk");
        internal static readonly string StoredLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ChatGPTPulse","ChatGPT Pulse.lnk");
        internal static readonly int Self=Process.GetCurrentProcess().Id;
        [StructLayout(LayoutKind.Sequential)]
        internal struct Box {internal int X,Y,Right,Bottom;}
        [StructLayout(LayoutKind.Sequential)]
        struct Point {internal int X,Y;}
        [DllImport("user32.dll")]internal static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")]internal static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")]internal static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")]static extern int GetWindowThreadProcessId(IntPtr h,out int id);
        [DllImport("user32.dll")]static extern bool GetClientRect(IntPtr h,out Box rect);
        [DllImport("user32.dll")]static extern bool ClientToScreen(IntPtr h,ref Point p);
        [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr h,StringBuilder cls,int n);
        [DllImport("user32.dll")]static extern bool EnumWindows(Visitor callback,IntPtr unused);
        delegate bool Visitor(IntPtr hwnd,IntPtr unused);
        internal static int Pid(IntPtr h){int pid;GetWindowThreadProcessId(h,out pid);return pid;}
        internal static bool Bounds(IntPtr h,out Box area)
        {
            Point p=new Point();
            if(!GetClientRect(h,out area)||!ClientToScreen(h,ref p))return false;
            area.X=p.X;area.Y=p.Y;area.Right+=p.X;area.Bottom+=p.Y;
            return true;
        }
        internal static bool Matches(IntPtr h)
        {
            if(h==IntPtr.Zero || !IsWindowVisible(h))return false;
            var cls=new StringBuilder(128);
            if(GetClassName(h,cls,128)==0 || !cls.ToString().StartsWith("Chrome_WidgetWin_",StringComparison.Ordinal))return false;
            Box b;
            if(!IsIconic(h) && (!Bounds(h,out b)||b.Right-b.X<360||b.Bottom-b.Y<250))return false;
            try{
                using(var process=Process.GetProcessById(Pid(h)))
                    return String.Equals(process.ProcessName,"ChatGPT",StringComparison.OrdinalIgnoreCase) || String.Equals(process.ProcessName,"Codex",StringComparison.OrdinalIgnoreCase);
            }catch(ArgumentException){}catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
            return false;
        }
        internal static IntPtr Find()
        {
            var top=GetForegroundWindow();
            if(Matches(top))return top;
            var result=IntPtr.Zero;
            EnumWindows(delegate(IntPtr h,IntPtr _){
                if(!Matches(h))return true;
                result=h;return IsIconic(h);
            },IntPtr.Zero);
            return result;
        }
    }
}
