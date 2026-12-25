using System;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Diagnostics;
[assembly: AssemblyTitle("ChatGPT Pulse Watcher")]
[assembly: AssemblyVersion("1.3.7.0")]
namespace Pulse
{
    // No session reader here. Start the UI once per foreground ChatGPT window lifetime.
    internal static class Watch
    {
        [STAThread] static void Main()
        {
            bool created;
            using(var stop=new EventWaitHandle(false,EventResetMode.AutoReset,Host.WatchEvent,out created)){
                if(!created)return;
                string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ChatGPTPulse.exe");
                IntPtr dismissed=IntPtr.Zero, previous=IntPtr.Zero;
                bool recognized=false;
                while(File.Exists(Host.Link) && File.Exists(exe)){
                    var h=Host.GetForegroundWindow();
                    if(dismissed!=IntPtr.Zero && !Host.IsWindowVisible(dismissed))dismissed=IntPtr.Zero;
                    if(h!=previous || !recognized){recognized=Host.Matches(h);previous=h;}
                    if(recognized && h!=dismissed && !Host.IsIconic(h)){
                        EventWaitHandle active;
                        if(EventWaitHandle.TryOpenExisting(Host.PanelEvent,out active))active.Dispose();
                        else {
                            try{
                                using(var p=Process.Start(new ProcessStartInfo(exe,"--follow"){UseShellExecute=false,WorkingDirectory=AppDomain.CurrentDomain.BaseDirectory})){
                                    while(!p.WaitForExit(250)){if(stop.WaitOne(0))return;}
                                    if(p.ExitCode!=0)dismissed=h;
                                    previous=IntPtr.Zero;
                                }
                            }catch(System.ComponentModel.Win32Exception){return;}
                        }
                    }
                    if(stop.WaitOne(1150))return;
                }
            }
        }
    }
}
