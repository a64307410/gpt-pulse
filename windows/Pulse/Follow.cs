using System;
using System.IO;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Pulse
{
    internal partial class PanelApp
    {
        readonly DispatcherTimer track=new DispatcherTimer(DispatcherPriority.Normal);
        readonly string offsetPath=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"ChatGPTPulse","offset.txt");
        Window badge;
        Border badgeSurface;
        IntPtr host,lastForeground;
        int hostPid,offset;
        bool following,expanded,inside,lastWasOwn;
        DateTime missing;
        double scale=1;
        void CreateBadge()
        {
            badgeSurface=new Border{Background=B("#FA111114"),CornerRadius=new CornerRadius(9),
                Child=new Viewbox{Child=CreateCapsule(true),Stretch=Stretch.Uniform,StretchDirection=StretchDirection.DownOnly}};
            badge=new Window{Title="Pulse · ChatGPT",Width=343,Height=34,WindowStyle=WindowStyle.None,
                ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,ShowActivated=false,Topmost=true,
                AllowsTransparency=true,Background=Brushes.Transparent,Content=badgeSurface,FontFamily=new FontFamily("Segoe UI, Microsoft YaHei UI"),
                UseLayoutRounding=true,SnapsToDevicePixels=true};
            badge.KeyDown+=(s,e)=>{if(e.Key==Key.Escape)OpenPanel(false);else if(e.Key==Key.Enter || e.Key==Key.Space)OpenPanel(!expanded);};
            badge.Closing+=(s,e)=>{if(!closed){e.Cancel=true;w.Dispatcher.BeginInvoke(new Action(ExitFollow));}};
            Meter();
        }
        void BeginFollow(IntPtr target)
        {
            following=true;
            try{int value;if(File.Exists(offsetPath)&&int.TryParse(File.ReadAllText(offsetPath),out value))offset=Math.Max(-160,Math.Min(460,value));}catch(IOException){}catch(UnauthorizedAccessException){}
            w.ShowInTaskbar=false;w.ShowActivated=false;w.Topmost=true;w.ResizeMode=ResizeMode.NoResize;
            w.PreviewKeyDown+=(s,e)=>{if(e.Key==Key.Escape&&!picker.IsOpen){OpenPanel(false);e.Handled=true;}};
            El<Grid>("TitleBar").ToolTip="双击收起，或按 Esc";
            Cmd("Quit").Visibility=Cmd("Pin").Visibility=Cmd("Minimize").Visibility=Cmd("Mini").Visibility=Visibility.Collapsed;
            Cmd("Quit").ToolTip="收起面板";
            CreateBadge();
            var source=HwndSource.FromHwnd(new WindowInteropHelper(badge).EnsureHandle());
            if(source!=null && source.CompositionTarget!=null)scale=source.CompositionTarget.TransformToDevice.M11;
            BindHost(target);
            track.Tick+=(s,e)=>Sync();
            track.Interval=TimeSpan.FromMilliseconds(80);
            track.Start();
            Sync();
        }
        void BindHost(IntPtr target)
        {
            if(host==target && hostPid==Host.Pid(target))return;
            bool changed=host!=IntPtr.Zero;
            host=target;hostPid=Host.Pid(host);
            if(changed)
            {
                picker.IsOpen=false;
                preferred=null;
                ClearSelection();
                if(!paused)Poll(true);
            }
        }
        static Rect Locate(Rect r,double offset,bool full)
        {
            var width=Math.Min(343,Math.Max(118,r.Width-270));
            var gap=Math.Min(Math.Max(112,270+offset),Math.Max(0,r.Width-width-12));
            if(!full)return new Rect(Math.Round(r.Right-gap-width),Math.Round(r.Top+3),width,34);
            double pw=Math.Min(920,Math.Max(692,r.Width-24)),ph=Math.Min(860,Math.Max(358,r.Height-54));
            var left=Math.Max(r.Left+8,Math.Min(r.Right-pw-8,r.Right-gap+90-pw));
            return new Rect(Math.Round(left),Math.Round(r.Top+42),pw,ph);
        }
        static void Place(Window window,Rect rect)
        {
            if(window.Width!=rect.Width)window.Width=rect.Width;
            if(window.Height!=rect.Height)window.Height=rect.Height;
            if(window.Left!=rect.X)window.Left=rect.X;
            if(window.Top!=rect.Y)window.Top=rect.Y;
        }
        void Position(Host.Box b)
        {
            Rect client=new Rect(b.X/scale,b.Y/scale,(b.Right-b.X)/scale,(b.Bottom-b.Y)/scale);
            var dock=Locate(client,offset,false);
            if(slotOrder.Count!=3 || capsuleSignalVisible){
                var right=dock.Right;
                dock.Width=Math.Min(Math.Max(118,client.Width-270),343+(slotOrder.Count-3)*77+(capsuleSignalVisible?130:0));
                dock.X=Math.Max(client.Left+6,right-dock.Width);
            }
            Place(badge,dock);
            if(expanded){
                var area=Locate(client,offset,true);
                var monitor=System.Windows.Forms.Screen.FromHandle(host).WorkingArea;
                area.Width=Math.Min(area.Width,monitor.Width/scale);
                area.Height=Math.Min(area.Height,monitor.Height/scale);
                area.X=Math.Max(monitor.Left/scale,Math.Min(area.X,monitor.Right/scale-area.Width));
                area.Y=Math.Max(monitor.Top/scale,Math.Min(area.Y,monitor.Bottom/scale-area.Height));
                Place(w,area);
            }
        }
        void OpenPanel(bool open)
        {
            if(!following||closed)return;
            if(!open){
                picker.IsOpen=false;expanded=false;
                if(detailPopup!=null)detailPopup.IsOpen=false;
                if(w.IsVisible)w.Hide();
                return;
            }
            Host.Box b;
            if(!Host.Bounds(host,out b)||Host.IsIconic(host))return;
            expanded=true;
            if(!paused)Poll(false);
            Position(b);
            if(panelDirty)Draw();
            if(!badge.IsVisible)badge.Show();
            if(!w.IsVisible)w.Show();
            if(!timer.IsEnabled){if(!paused)Poll(false);timer.Start();}
            w.Activate();
            lastWasOwn=true;
        }
        void ExitFollow()
        {
            if(closed)return;
            closed=true;
            Environment.ExitCode=11;
            Application.Current.Shutdown(11);
        }
        void Sync()
        {
            if(closed||inside)return;
            inside=true;
            try{
                var fg=Host.GetForegroundWindow();
                bool own=Host.Pid(fg)==Host.Self;
                bool valid=host!=IntPtr.Zero && Host.IsWindowVisible(host) && Host.Pid(host)==hostPid;
                if(!own && fg!=host && (fg!=lastForeground||!valid) && Host.Matches(fg)){
                    BindHost(fg);valid=true;
                }
                lastForeground=fg;
                if(!valid){
                    if(missing==default(DateTime))missing=DateTime.UtcNow;
                    if((DateTime.UtcNow-missing).TotalSeconds>=2){
                        var replacement=Host.Find();
                        if(replacement==IntPtr.Zero){closed=true;Application.Current.Shutdown(0);return;}
                        BindHost(replacement);valid=true;
                    }
                }
                if(valid)missing=default(DateTime);
                Host.Box bounds;
                bool front=valid && (fg==host||own) && !Host.IsIconic(host);
                if(front && Host.Bounds(host,out bounds) && bounds.Right>bounds.X && bounds.Bottom>bounds.Y){
                    if(expanded && lastWasOwn && fg==host){OpenPanel(false);if(!paused)Poll(false);}
                    Position(bounds);
                    if(!badge.IsVisible)badge.Show();
                    if(!timer.IsEnabled){if(!paused)Poll(false);timer.Start();}
                }else{
                    if(expanded)OpenPanel(false);
                    if(badge.IsVisible)badge.Hide();
                    timer.Stop();
                }
                lastWasOwn=own;
                var period=TimeSpan.FromMilliseconds(front?65:240);
                if(track.Interval!=period)track.Interval=period;
            }finally{inside=false;}
        }
        void Shift(int delta)
        {
            offset=delta==0?0:Math.Max(-160,Math.Min(460,offset+delta));
            try{Directory.CreateDirectory(Path.GetDirectoryName(offsetPath));File.WriteAllText(offsetPath,offset.ToString());}catch(IOException){}catch(UnauthorizedAccessException){}
            Sync();
        }
        void Startup()
        {
            try{
                if(File.Exists(Host.Link)){
                    File.Move(Host.Link,Host.StoredLink);
                    EventWaitHandle stop;
                    if(EventWaitHandle.TryOpenExisting(Host.WatchEvent,out stop))using(stop)stop.Set();
                }else{
                    File.Move(Host.StoredLink,Host.Link);
                    Process.Start(new ProcessStartInfo(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"PulseWatch.exe")){UseShellExecute=false,WindowStyle=ProcessWindowStyle.Hidden});
                }
                Draw();
            }catch(Exception){StatNote("无法切换启动项，请检查个人启动文件夹中的 ChatGPT Pulse 快捷方式。");}
        }
        void FollowControls()
        {
            var controls=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,6,0,0)};
            if(following){
                controls.Children.Add(Choice("← 左移",false,()=>Shift(40)));
                controls.Children.Add(Choice("右移 →",false,()=>Shift(-40)));
                controls.Children.Add(Choice("重置位置",false,()=>Shift(0)));
            }
            if(File.Exists(Host.Link)||File.Exists(Host.StoredLink))
                controls.Children.Add(Choice(File.Exists(Host.Link)?"自动启动已开":"自动启动已关",File.Exists(Host.Link),Startup));
            if(following)controls.Children.Add(Choice("本次退出",false,ExitFollow));
            body.Children.Add(controls);
            if(following)StatNote("单击监测条展开或收起，按 Esc 收起。切换应用时自动隐藏。关闭自动启动后，本次仍可使用。");
        }
    }
}
