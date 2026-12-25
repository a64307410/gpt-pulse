using System;
using System.Diagnostics;
namespace Pulse{
    class CheckHost{
        static void Main(){
            IntPtr target=Host.Find();
            Console.WriteLine("Host detected: "+(target!=IntPtr.Zero));
            if(target!=IntPtr.Zero){
                Console.WriteLine("Host minimized: "+Host.IsIconic(target));
                Console.WriteLine("Host foreground: "+(target==Host.GetForegroundWindow()));
                Host.Box rect;
                if(Host.Bounds(target,out rect))Console.WriteLine("Host dimensions: "+(rect.Right-rect.X)+" x "+(rect.Bottom-rect.Y));
            }
            foreach(var p in Process.GetProcessesByName("ChatGPT")){
                if(p.MainWindowHandle!=IntPtr.Zero)
                    Console.WriteLine("ChatGPT main handle visible: "+Host.IsWindowVisible(p.MainWindowHandle)+" matched: "+Host.Matches(p.MainWindowHandle)+" foreground: "+(Host.GetForegroundWindow()==p.MainWindowHandle));
            }
        }
    }
}
