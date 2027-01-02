using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

// Owned by the UI thread. No startup task, login access or network connection.
internal sealed class Desktop : IDisposable
{
    readonly Form form;
    readonly Action restoreFull, toggleMini, openCosts;
    readonly Icon originalIcon;
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu;
    readonly string path;
    readonly Settings settings;
    bool compact, restoring, disposed, maximized;
    Icon current;
    int iconNumber = -2;
    bool dimmed;

    // Keep the primary name independent of AssemblyVersion. Hold the released
    // aliases too, so v12/v13 can wake us even when they start second.
    internal static void RunSingle(string sid, Action<Func<bool>> run)
    {
        var events=new List<EventWaitHandle>();
        try{
            foreach(string prefix in new[]{"","v12-","v13-"}){
                bool first;
                var wake=new EventWaitHandle(false,EventResetMode.AutoReset,
                    @"Local\CodexUsageMeter-"+prefix+sid,out first);
                events.Add(wake);
                if(!first){wake.Set();return;}
            }
            run(()=>events.Exists(w=>w.WaitOne(0)));
        }finally{foreach(var wake in events)wake.Dispose();}
    }

    internal sealed class Placement
    {
        public int X, Y, Width, Height, Dpi;
        public Placement() {}
        internal static Placement From(Rectangle r, int dpi)
        {
            return new Placement { X=r.X, Y=r.Y, Width=r.Width, Height=r.Height, Dpi=dpi };
        }
        internal Rectangle Fit(Rectangle area, Size minimum, int dpi)
        {
            double scale = Dpi>=48 && Dpi<=960 ? dpi/(double)Dpi : 1;
            int w=(int)Math.Min(area.Width,Math.Max(Math.Max(1,minimum.Width),Math.Round(Width*scale)));
            int h=(int)Math.Min(area.Height,Math.Max(Math.Max(1,minimum.Height),Math.Round(Height*scale)));
            return new Rectangle(Math.Max(area.Left,Math.Min(X,area.Right-w)),
                Math.Max(area.Top,Math.Min(Y,area.Bottom-h)),w,h);
        }
    }

    internal sealed class Threshold
    {
        public long Reset,LastAlert;
        public int Stage;
        public Threshold() {}
        internal bool Cross(double left, DateTime reset, DateTime snapshot)
        {
            long stamp=Meter.Unix(reset);
            int next=left<=0?4:left<=5?3:left<=10?2:left<=20?1:0;
            if(stamp<Reset-90){
                // Migrate a v12 alert that was saved on a late response. Adopt
                // the current stage once without replaying a dismissed warning.
                if(LastAlert==0&&Reset-stamp<3600){
                    Reset=stamp;Stage=Math.Max(Stage,next);LastAlert=Meter.Unix(snapshot);
                }
                return false;
            }
            if(stamp>Reset+90){
                if(LastAlert>0&&stamp-604800<LastAlert-90)return false;
                Reset=stamp;Stage=0;
            }
            if(next<=Stage)return false;
            Stage=next;LastAlert=Meter.Unix(snapshot);
            return true;
        }
    }
    internal sealed class Settings
    {
        public Placement Normal, Small;
        public bool Pinned, Compact, Alerts=true;
        public string Scope;
        public Threshold Weekly=new Threshold();
        public Dictionary<string,Threshold> AlertHistory=new Dictionary<string,Threshold>();
        internal bool Repaired;
        public Settings() {}
        static string Fingerprint(string value)
        {
            using(var hash=SHA256.Create())
                return Convert.ToBase64String(hash.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }
        Threshold ForAccount(Meter m)
        {
            // Changing plan metadata must not change the identity of the weekly allowance.
            string key=Fingerprint("weekly\n"+m.Account);
            Threshold saved;
            if(AlertHistory.TryGetValue(key,out saved)&&saved!=null)return saved;
            // Import v11's last saved threshold, including alerts sent on blank-plan events.
            if(Scope==Fingerprint(m.Account+"\n"+m.Plan)||Scope==Fingerprint(m.Account+"\n")){
                saved=Weekly;
                Scope=null;
                Weekly=new Threshold();
            }else saved=new Threshold();
            // Only keep the latest week per account. Limit the preferences file size.
            if(AlertHistory.Count>=64){
                string oldest=null;
                foreach(var entry in AlertHistory)
                    if(oldest==null||entry.Value==null||entry.Value.Reset<AlertHistory[oldest].Reset){
                        oldest=entry.Key;
                        if(entry.Value==null)break;
                    }
                if(oldest!=null)AlertHistory.Remove(oldest);
            }
            AlertHistory[key]=saved;
            return saved;
        }
        // Use official readings rather than inferred decimals for low-quota alerts.
        internal string Message(Meter m, Forecast f)
        {
            if(!Alerts || m==null || f==null || m.Errors!=0)return "";
            bool weekly=m.Valid && !f.WeekStale && m.Snapshot!=DateTime.MinValue;
            if(!weekly)return "";
            var tracker=ForAccount(m);
            long previousAlert=tracker.LastAlert;
            if(!tracker.Cross(100-m.Used,m.Reset,m.Snapshot)){
                if(previousAlert!=tracker.LastAlert)Repaired=true;
                return "";
            }
            return "周额度剩余 "+m.Remaining+"，"+f.ResetNote(m);
        }
        internal static Settings Read(string file)
        {
            try{
                var fi=new FileInfo(file);
                if(fi.Exists && fi.Length<16384 && (fi.Attributes&FileAttributes.ReparsePoint)==0){
                    var s=new JavaScriptSerializer().Deserialize<Settings>(File.ReadAllText(file));
                    if(s!=null&&s.Weekly!=null&&s.AlertHistory!=null)return s;
                }
            }catch(Exception){ /* Missing or damaged preferences must not block startup. */ }
            return new Settings();
        }
        internal void Write(string file)
        {
            if(String.IsNullOrEmpty(file))return;
            string tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
            try{
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(this));
                if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
            }catch(Exception){ /* Continue with memory-only settings on read-only profiles. */ }
            finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch(Exception){}}
        }
    }

    public Desktop(Form form, Action restoreFull, Action toggleMini, Action openCosts)
    {
        this.form=form;this.restoreFull=restoreFull;this.toggleMini=toggleMini;this.openCosts=openCosts;
        originalIcon=form.Icon;
        string appData=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        path=appData.Length==0?null:Path.Combine(appData,"CodexUsageMeter","desktop-v1.json");
#if TRAY_TEST
        path=null; // Never read or replace the user's actual desktop preferences in the smoke test.
#endif
        settings=Settings.Read(path);
        menu=new ContextMenuStrip();
        menu.Items.Add("打开主窗口",null,delegate{ShowWindow();this.restoreFull();});
        var mini=menu.Items.Add("小窗",null,delegate{ShowWindow();this.toggleMini();});
        menu.Items.Add("费用",null,delegate{ShowWindow();this.restoreFull();this.openCosts();});
        var pin=new ToolStripMenuItem("置顶",null,delegate{form.TopMost=!form.TopMost;Save();});
        var alert=new ToolStripMenuItem("低额度提醒",null,delegate{settings.Alerts=!settings.Alerts;Save();});
        menu.Items.Add(pin);menu.Items.Add(alert);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出",null,delegate{form.Close();});
        menu.Opening+=delegate{pin.Checked=form.TopMost;alert.Checked=settings.Alerts;mini.Text=compact?"展开":"小窗";};
        tray=new NotifyIcon{Icon=originalIcon??SystemIcons.Application,Text="Codex 周额度",ContextMenuStrip=menu};
        tray.MouseClick+=delegate(object sender,MouseEventArgs e){if(e.Button==MouseButtons.Left)ShowWindow();};
        tray.BalloonTipClicked+=delegate{ShowWindow();};
        tray.Visible=true;
        form.Resize+=Resized;
        form.ResizeEnd+=SaveBounds;
        form.FormClosing+=SaveOnClose;
        SystemEvents.DisplaySettingsChanged+=DisplayChanged;
    }

    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr icon);
    int Dpi()
    {
        try{return Math.Max(96,(int)GetDpiForWindow(form.Handle));}
        catch(EntryPointNotFoundException){using(var g=form.CreateGraphics())return (int)g.DpiX;}
    }
    void Save()
    {
        if(disposed||restoring||form.IsDisposed)return;
        settings.Pinned=form.TopMost;
        settings.Compact=compact;
        Rectangle r=form.WindowState==FormWindowState.Normal?form.Bounds:form.RestoreBounds;
        if(r.Width>0 && r.Height>0 && r.X>-30000 && r.Y>-30000){
            var p=Placement.From(r,Dpi());
            if(compact)settings.Small=p;else settings.Normal=p;
        }
        settings.Write(path);
    }
    void SaveBounds(object sender,EventArgs e){Save();}
    void SaveOnClose(object sender,FormClosingEventArgs e){Save();}
    void Apply(Placement p)
    {
        if(p==null||p.Width<=0||p.Height<=0||form.WindowState!=FormWindowState.Normal)return;
        Rectangle area=Screen.FromPoint(new Point(p.X,p.Y)).WorkingArea;
        // Moving before sizing lets the host process WM_DPICHANGED first.
        form.Location=p.Fit(area,form.MinimumSize,Dpi()).Location;
        if(form.MinimumSize.Width>area.Width || form.MinimumSize.Height>area.Height)
            form.MinimumSize=new Size(Math.Min(form.MinimumSize.Width,area.Width),Math.Min(form.MinimumSize.Height,area.Height));
        form.Bounds=p.Fit(area,form.MinimumSize,Dpi());
    }
    public void RestoreBounds()
    {
        restoring=true;
        try{
            form.TopMost=settings.Pinned;
            Apply(settings.Normal);
            if(settings.Compact){toggleMini();compact=true;Apply(settings.Small);}
        }finally{restoring=false;}
    }
    public void SetCompact(bool value)
    {
        if(disposed||compact==value)return;
        compact=value;
        if(!restoring)Apply(compact?settings.Small:settings.Normal);
    }
    void DisplayChanged(object sender,EventArgs e)
    {
        if(disposed||!form.IsHandleCreated)return;
        try{form.BeginInvoke((Action)delegate{
            if(!disposed&&form.WindowState==FormWindowState.Normal)
                Apply(Placement.From(form.Bounds,Dpi()));
        });}catch(InvalidOperationException){}
    }
    [StructLayout(LayoutKind.Sequential)]
    struct BoundsRect{ public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out BoundsRect bounds);
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")]static extern bool SetWindowPos(IntPtr h,IntPtr after,int x,int y,int w,int height,uint flags);
    [DllImport("user32.dll",EntryPoint="ShowWindow")]static extern bool ShowNative(IntPtr h,int command);
    int restoreVersion;
    void Resized(object sender,EventArgs e)
    {
        if(disposed||restoring)return;
        if(form.WindowState!=FormWindowState.Minimized){
            maximized=form.WindowState==FormWindowState.Maximized;
            return;
        }
        // Let WM_SIZE finish before hiding a window minimized by the shell.
        int version=restoreVersion;
        form.BeginInvoke((Action)delegate{
            if(!disposed&&version==restoreVersion&&form.WindowState==FormWindowState.Minimized)HideToTray();
        });
    }
    void EnsureOnScreen()
    {
        if(disposed||form.IsDisposed||!form.Visible||!form.IsHandleCreated)return;
        BoundsRect r;
        if(!GetWindowRect(form.Handle,out r))return;
        var caption=new Rectangle(r.Left,r.Top,r.Right-r.Left,32);
        foreach(var screen in Screen.AllScreens){
            var overlap=Rectangle.Intersect(screen.WorkingArea,caption);
            if(overlap.Width>=100&&overlap.Height>=15)return;
        }
        // Windows can report a normal, visible HWND still parked at (-32000,-32000).
        var p=compact?settings.Small:settings.Normal;
        if(p==null){
            var area=Screen.PrimaryScreen.WorkingArea;
            int w=Math.Max(form.MinimumSize.Width,form.Width),h=Math.Max(form.MinimumSize.Height,form.Height);
            p=Placement.From(new Rectangle(area.Left+(area.Width-w)/2,area.Top+(area.Height-h)/2,w,h),Dpi());
        }
        Rectangle target=p.Fit(Screen.FromPoint(new Point(p.X,p.Y)).WorkingArea,form.MinimumSize,Dpi());
        SetWindowPos(form.Handle,IntPtr.Zero,target.X,target.Y,target.Width,target.Height,0x14);
    }
    public void HideToTray()
    {
        if(!disposed&&form.Visible){Save();form.Hide();}
    }
    public void ShowWindow()
    {
        if(disposed||form.IsDisposed)return;
        bool max=maximized||form.WindowState==FormWindowState.Maximized;
        int version=++restoreVersion;
        restoring=true;
        try{
            if(!form.Visible)form.Show();
            if(IsIconic(form.Handle)||form.WindowState==FormWindowState.Minimized)ShowNative(form.Handle,9);
            if(form.WindowState==FormWindowState.Minimized)form.WindowState=FormWindowState.Normal;
            EnsureOnScreen();
            if(max)form.WindowState=FormWindowState.Maximized;
        }finally{restoring=false;}
        form.BeginInvoke((Action)delegate{
            if(version==restoreVersion&&!disposed&&form.WindowState!=FormWindowState.Minimized)EnsureOnScreen();
        });
        form.BringToFront();
        form.Activate();
    }
    internal static Icon MakeIcon(int number,bool stale)
    {
        const int size=64;
        using(var image=new Bitmap(size,size))
        using(var g=Graphics.FromImage(image))
        using(var bg=new SolidBrush(stale||number<0?Color.FromArgb(89,102,113):
            number<=10?Color.FromArgb(174,49,42):number<=20?Color.FromArgb(151,88,10):Color.FromArgb(0,104,91)))
        using(var font=new Font("Segoe UI",number>=100?31:43,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}){
            g.SmoothingMode=SmoothingMode.AntiAlias;
            g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
            g.FillRectangle(bg,0,0,size,size);
            g.DrawString(number<0?"–":number.ToString(),font,Brushes.White,new RectangleF(-3,-2,size+6,size),format);
            IntPtr handle=image.GetHicon();
            try{using(var ico=Icon.FromHandle(handle))return (Icon)ico.Clone();}
            finally{DestroyIcon(handle);}
        }
    }
    internal static string Hint(Meter m, Forecast f)
    {
        if(m==null || f==null)return "Codex 周额度 · 暂无记录";
        string week=m.Valid?m.Remaining+(f.WeekStale?"（旧）":""):"—";
        return "Codex 周剩余 "+week+(m.Valid?" · "+f.ResetNote(m):"")+(m.Errors>0?" · 读取异常":"");
    }
    public void Update(Meter m, Forecast f, bool compact)
    {
        if(disposed||form.IsDisposed)return;
        SetCompact(compact);
        string hint=Hint(m,f);
        if(tray.Text!=hint)tray.Text=hint;
        int n=m!=null&&m.Valid?(int)Math.Ceiling(Math.Max(0,Math.Min(100,m.Estimate))):-1;
        bool stale=m==null||f==null||f.WeekStale||m.Errors!=0;
        if(iconNumber!=n||dimmed!=stale){
            var next=MakeIcon(n,stale);
            var old=current;
            tray.Icon=next;form.Icon=next;
            current=next;iconNumber=n;dimmed=stale;
            if(old!=null)old.Dispose();
        }
        string message=settings.Message(m,f);
        if(settings.Repaired){Save();settings.Repaired=false;}
        if(message.Length>0){
            Save();
            tray.ShowBalloonTip(6000,"Codex 额度提醒",message,ToolTipIcon.Warning);
        }
    }
    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        SystemEvents.DisplaySettingsChanged-=DisplayChanged;
        form.Resize-=Resized;
        form.ResizeEnd-=SaveBounds;
        form.FormClosing-=SaveOnClose;
        tray.Visible=false;tray.Dispose();menu.Dispose();
        if(!form.IsDisposed&&!form.Disposing)form.Icon=originalIcon;
        if(current!=null)current.Dispose();
    }
}
