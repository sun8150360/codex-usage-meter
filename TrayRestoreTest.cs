using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Opt-in interactive smoke test. Exercise the same window and restore path as a second launch.
internal static class TrayRestoreTest
{
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h,out Rect r);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr wp,IntPtr lp);
    [StructLayout(LayoutKind.Sequential)] struct Rect {public int X,Y,Right,Bottom;}
    static void Check(Dashboard app,string label)
    {
        Rect r;var h=app.Handle;
        if(!GetWindowRect(h,out r)||IsIconic(h)||!IsWindowVisible(h))throw new Exception(label+" hidden");
        var title=new Rectangle(r.X,r.Y,r.Right-r.X,32);
        foreach(var screen in Screen.AllScreens){
            var region=Rectangle.Intersect(screen.WorkingArea,title);
            if(region.Width>=100&&region.Height>=15){
                Console.WriteLine("PASS "+label+" "+r.X+","+r.Y);return;
            }
        }
        throw new Exception(label+" offscreen at "+r.X+","+r.Y);
    }
    [STAThread] static int Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        int phase=0,result=1;
        using(var app=new Dashboard(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N")),false))
        using(var clock=new Timer{Interval=350}){
            clock.Tick+=delegate{
                try{
                    switch(phase++){
                        case 0: Check(app,"initial");app.WindowState=FormWindowState.Minimized;return;
                        case 1: if(app.Visible)throw new Exception("minimize did not hide");app.RestoreFromTray();return;
                        case 2: Check(app,"minimize and restore");
                            if(!SetWindowPos(app.Handle,IntPtr.Zero,-32000,-32000,0,0,21))throw new Exception("position failed");
                            app.RestoreFromTray();return;
                        case 3: Check(app,"recover parked normal window");
                            SendMessage(app.Handle,0x112,(IntPtr)0xf020,IntPtr.Zero);return;
                        case 4: if(app.Visible)throw new Exception("system minimize did not hide");app.RestoreFromTray();app.RestoreFromTray();return;
                        case 5: Check(app,"repeated shortcut wake");app.WindowState=FormWindowState.Maximized;return;
                        case 6: app.WindowState=FormWindowState.Minimized;return;
                        case 7: app.RestoreFromTray();return;
                        case 8: Check(app,"maximized restore");
                            if(app.WindowState!=FormWindowState.Maximized)throw new Exception("maximized state lost");
                            result=0;break;
                    }
                }catch(Exception error){Console.Error.WriteLine("FAIL "+error.Message);}
                clock.Stop();app.Close();
            };
            app.Shown+=delegate{clock.Start();};
            Application.Run(app);
        }
        return result;
    }
}
