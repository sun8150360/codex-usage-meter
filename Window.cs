using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Drawing;
using System.Drawing.Text;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using System.Threading.Tasks;
using System.Globalization;
using System.Reflection;

[assembly: AssemblyTitle("Codex 周额度")]
[assembly: AssemblyDescription("本机用量与分任务估算")]
[assembly: AssemblyVersion("12.0.0.0")]

internal sealed partial class Dashboard : Form
{
    const int BaseWidth=658,BaseHeight=790,CompactW=428,CompactH=202;
    int W=BaseWidth,H=BaseHeight,PageSize=4,taskY=438,rowH=48;
    float dpi=1;
    Size largeSize,miniSize;
    bool wasMax,changing;
    TrendSeries chart,paused;
    const int Side=22;
    int RightEdge {get{return W-Side;}}
    int Inner {get{return W-2*Side;}}
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);
    static readonly Color Ink=Color.FromArgb(22,30,31), Gray=Color.FromArgb(74,84,86),
        Teal=Color.FromArgb(0,109,96), Muted=Color.FromArgb(215,223,222),
        Tint=Color.FromArgb(231,245,241), Light=Color.FromArgb(244,246,246), Warn=Color.FromArgb(154,79,13);
    readonly UsageReader reader;
    Desktop desktop;
    List<UsageRow> previousRows,previousSettings;
    Dictionary<string,string> previousTitles;
    bool reusable,groupTurns;
    int groupSort;
    List<Reading> groupData;
    ApiPrice.Table groupPrice;
    DateTime rebuiltAt;
    int insight;
    int Extra {get{return Math.Min(27,Math.Max(9,(H-535)/8));}}
    readonly Timer timer=new Timer{Interval=1500};
    bool busy,small,help,turns,compare;
    int sort;
    List<Group> groups=new List<Group>();
    int comparePage;
    int modePage,modeLast;
    bool fastOnly,showChildren;
    int period=30,page;
    DateTime? marked;
    string selected=null, failure=null;
    Meter m;
    SpanData d;
    float factor=1;
    Graphics g;
    PointF mouse=new PointF(-2,-2);
    class Hit { internal RectangleF Box;internal Action Go; }
    readonly List<Hit> hits=new List<Hit>();
    readonly Dictionary<string,Font> fonts = new Dictionary<string,Font>();
    Font F(int size,bool bold,bool latin)
    {
        string k=size.ToString()+(bold?"B":"R")+(latin?"A":"C");
        Font f;
        if(!fonts.TryGetValue(k,out f)){
            f=new Font(latin?"Segoe UI":"Microsoft YaHei UI",size,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel);
            fonts[k]=f;
        }
        return f;
    }
    const double TextScale=0.89;
    int FontPx(int size){return Math.Max(1,(int)Math.Round(size*TextScale*factor));}
    int Px(float logical){return (int)Math.Round(logical*factor);}
    void Txt(string s,float x,float y,float w,float h,int sz,Color color,bool b=false,int align=0,bool latin=false)
    {
        if(String.IsNullOrEmpty(s)||w<=1||h<=1)return;
        var state=g.Save();
        try{
            g.ResetTransform();
            var area=Rectangle.FromLTRB(Px(x),Px(y),Px(x+w),Px(y+h));
            using(var brush=new SolidBrush(color))
            using(var f=new StringFormat(StringFormatFlags.NoWrap)){
                f.Trimming=StringTrimming.EllipsisCharacter;
                f.Alignment=align==1?StringAlignment.Center:align==2?StringAlignment.Far:StringAlignment.Near;
                f.LineAlignment=StringAlignment.Center;
                int fontSize=FontPx(sz);
                var font=F(fontSize,b,latin);
                g.DrawString(s,font,brush,area,f);
            }
        }finally{g.Restore(state);}
    }
    void Block(float x,float y,float w,float h,Color c,float r=0)
    {
        if(w<=0||h<=0)return;
        using(var br=new SolidBrush(c)){
            r=Math.Min(r,Math.Min(w,h)/2);
            if(r<1){g.FillRectangle(br,x,y,w,h);return;}
            using(var path=new GraphicsPath()){
                float a=2*r;
                path.AddArc(x,y,a,a,180,90);path.AddArc(x+w-a,y,a,a,270,90);
                path.AddArc(x+w-a,y+h-a,a,a,0,90);path.AddArc(x,y+h-a,a,a,90,90);
                path.CloseFigure();g.FillPath(br,path);
            }
        }
    }
    void Line(float x,float y,float x2,float y2,Color c,float width=1)
    {using(var p=new Pen(c,width))g.DrawLine(p,x,y,x2,y2);}
    void Rule(float y){Line(Side,y,RightEdge,y,Muted);}
    bool Hot(float x,float y,float w,float h,Action action)
    {
        var b=new RectangleF(x,y,w,h);hits.Add(new Hit{Box=b,Go=action});return b.Contains(mouse);
    }
    void Btn(string s,int x,int y,int w,int h,Action a,bool active=false,bool plain=false)
    {
        bool hot=Hot(x,y,w,h,a);
        if(active||hot||!plain)Block(x,y,w,h,active?Teal:hot?Tint:Light,7);
        Txt(s,x,y-1,w,h,14,active?Color.White:hot?Teal:Ink,active,1);
    }
    void Logo(int x,int y)
    {
        for(int j=0;j<3;j++)Block(x+j*7,y+18-(8+j*5),4,8+j*5,Teal,1.5f);
    }

    internal Dashboard(string home,bool testing)
    {
        reader=testing?new UsageReader(home,null):new UsageReader(home);
        AutoScaleMode=AutoScaleMode.None;
        Text="Codex 周额度";
        Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        BackColor=Color.White;
        DoubleBuffered=true;
        ResizeRedraw=true;
        FormBorderStyle=FormBorderStyle.Sizable;
        MaximizeBox=true;StartPosition=FormStartPosition.Manual;
        KeyPreview=true;
        if(!testing){
            try{dpi=Math.Max(1,GetDpiForWindow(Handle)/96f);}
            catch(EntryPointNotFoundException){using(var gg=CreateGraphics())dpi=gg.DpiX/96f;}
            FitWindow(true);
            Shown+=delegate{
                desktop=new Desktop(this,delegate{if(small)Toggle();selected=null;returnToCosts=false;Navigate(0);},Toggle,delegate{if(small)Toggle();Navigate(2);});
                desktop.RestoreBounds();
                Fetch();timer.Start();
            };
            timer.Tick+=delegate{Fetch();};
        }
    }
    void SetMinimum(Rectangle area)
    {
        int w=small?376:488,h=small?168:554;
        var frame=Size-ClientSize;
        MinimumSize=new Size(Math.Min(area.Width,(int)Math.Ceiling(w*dpi)+frame.Width),
                             Math.Min(area.Height,(int)Math.Ceiling(h*dpi)+frame.Height));
    }
    void FitWindow(bool initial)
    {
        var prev=Bounds;
        Rectangle area=Screen.FromControl(this).WorkingArea;
        SetMinimum(area);
        Size saved=small?miniSize:largeSize;
        Size frame=Size-ClientSize;
        int w=saved.IsEmpty?(int)Math.Round((small?CompactW:BaseWidth)*dpi):saved.Width;
        int h=saved.IsEmpty?(int)Math.Round((small?CompactH:BaseHeight)*dpi):saved.Height;
        ClientSize=new Size(Math.Max(1,Math.Min(area.Width-frame.Width,w)),Math.Max(1,Math.Min(area.Height-frame.Height,h)));
        int x=initial?area.Right-Width-28:prev.Right-Width;
        int y=initial?area.Y+(area.Height-Height)/2:prev.Y;
        Location=new Point(Math.Max(area.X,Math.Min(x,area.Right-Width)),Math.Max(area.Y,Math.Min(y,area.Bottom-Height)));
        Arrange(ClientSize,dpi);
        Invalidate();
    }
    void Arrange(Size size,float device)
    {
        if(size.Width<1||size.Height<1)return;
        float fit=Math.Min(size.Width/(small?376f:488f),size.Height/(small?168f:554f));
        double ratio=Math.Min(size.Width/(device*(small?CompactW:BaseWidth)),size.Height/(device*(small?CompactH:BaseHeight)));
        float zoom=(float)Math.Min(small?2:1.55,1+Math.Max(0,ratio-1)*.62);
        factor=Math.Max(.25f,Math.Min(device*zoom,fit));
        W=(int)Math.Round(size.Width/factor);H=(int)Math.Round(size.Height/factor);
        if(!small){
            taskY=Math.Min(H-160,Math.Max(390,451+Extra+(int)((H-BaseHeight)*.39)));
            int room=H-taskY-98;
            PageSize=Math.Max(1,room/52);
            rowH=Math.Min(62,room/PageSize);
            ClampPage();
        }
    }
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if(changing||WindowState==FormWindowState.Minimized||dpi<=0)return;
        paused=null;
        Arrange(ClientSize,dpi);
    }
    protected override void WndProc(ref Message msg)
    {
        if(msg.Msg==0x112&&((long)msg.WParam&0xfff0)==0xf020&&desktop!=null){
            desktop.HideToTray();return;
        }
        if(msg.Msg==0x02E0&&msg.LParam!=IntPtr.Zero&&dpi>0){
            float newDpi=(msg.WParam.ToInt32()&65535)/96f;
            if(newDpi>0){
                float ratio=newDpi/dpi;
                dpi=newDpi;
                var rc=(WinRect)System.Runtime.InteropServices.Marshal.PtrToStructure(msg.LParam,typeof(WinRect));
                var rect=Rectangle.FromLTRB(rc.Left,rc.Top,rc.Right,rc.Bottom);
                largeSize=Size.Round(new SizeF(largeSize.Width*ratio,largeSize.Height*ratio));
                miniSize=Size.Round(new SizeF(miniSize.Width*ratio,miniSize.Height*ratio));
                SetMinimum(Screen.FromRectangle(rect).WorkingArea);
                Bounds=rect;
                Arrange(ClientSize,dpi);Invalidate();
                msg.Result=IntPtr.Zero;return;
            }
        }
        base.WndProc(ref msg);
    }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    struct WinRect{public int Left,Top,Right,Bottom;}
    void Toggle()
    {
        changing=true;
        bool maxed=WindowState==FormWindowState.Maximized;
        if(maxed)WindowState=FormWindowState.Normal;
        if(!small){wasMax=maxed;largeSize=ClientSize;}else miniSize=ClientSize;
        small=!small;help=false;compare=false;paused=null;insight=0;
        FitWindow(false);changing=false;
        if(!small&&wasMax)WindowState=FormWindowState.Maximized;
        if(desktop!=null)desktop.SetCompact(small);
        Invalidate();
    }
    void Pin(){TopMost=!TopMost;Invalidate();}
    void Window(int min){marked=null;period=min;paused=null;Rebuild();}
    void StartMark(){marked=DateTime.Now;paused=null;Rebuild();Fetch();}
    void ClampPage(){if(d!=null)page=Math.Min(page,Math.Max(0,(groups.Count-1)/PageSize));}
    void Rebuild()
    {
        if(m!=null && (m.Valid||m.HasLocal)){
            d=new SpanData(m,period,marked);
            bool changed=groupData!=m.All||groupPrice!=ApiPrice.Current||rebuiltAt.Date!=m.Now.Date;
            if(changed||groupTurns!=turns||groupSort!=sort){
                groups=Group.Build(m,turns,sort);
                groupTurns=turns;groupSort=sort;groupData=m.All;groupPrice=ApiPrice.Current;
            }else{
                foreach(var group in groups)group.UpdateSpeed(m.Now);
                if(sort==1)groups=groups.OrderByDescending(g=>g.Recent).ThenByDescending(g=>g.Last).ToList();
            }
            rebuiltAt=m.Now;
            if(insight==2&&(changed||costPeriod==1&&!m.Valid))BuildCosts();
            chart=new TrendSeries(d,m.Now,marked.HasValue?0:period);
            ClampPage();
            if(selected!=null&&!groups.Any(x=>x.Id==selected))selected=null;
        }else{d=null;chart=null;paused=null;}
        Invalidate();
    }
    async void Fetch()
    {
        if(busy||IsDisposed)return;
        busy=true;
        try{
            var data=await Task.Run(delegate{
                var rows=reader.Scan();
                var now=DateTime.Now;
                // Published rows are immutable. New settings or a changed title also invalidate the view.
                bool reuse=reusable&&m!=null&&m.HasLocal&&m.Errors==reader.Errors&&now>=m.Now&&
                    now.Minute==m.Now.Minute&&now-m.Now<TimeSpan.FromMinutes(1)&&
                    m.Valid==(m.Reset>now&&m.Used>=0)&&reader.Titles==previousTitles&&
                    previousRows.SequenceEqual(rows)&&previousSettings.SequenceEqual(reader.LatestSettings);
                var built=reuse?m.Advance(now):Meter.Build(rows,reader.Titles,now,reader.Errors,reader.LatestSettings);
                previousRows=rows;previousSettings=reader.LatestSettings;previousTitles=reader.Titles;
                reusable=rows.Count>0&&!rows.Any(r=>r.Time>now);
                built.CompressedFiles=reader.CompressedFiles;built.CacheHits=reader.CacheHits;built.Duplicates=reader.DuplicateCount;
                return built;
            });
            if(IsDisposed)return;
            if(m!=null && (Math.Abs((m.Reset-data.Reset).TotalSeconds)>90||m.Account!=data.Account||m.Plan!=data.Plan)){
                marked=null;selected=null;page=0;paused=null;
            }
            if(data.Errors>0&&!data.HasLocal&&m!=null&&m.HasLocal){failure="scan";reusable=false;if(desktop!=null)desktop.Update(null,null,small);Invalidate();return;}
            m=data;failure=null;
            Text=(m.Valid?(m.Outlook.WeekStale?"上次 ":m.Anchored?"约 ":"")+m.Display+"  ·  ":"")+"Codex 周额度";
            Rebuild();
            if(desktop!=null)desktop.Update(m,m.Outlook,small);
        }catch(Exception e){failure=e.GetType().Name;if(desktop!=null)desktop.Update(null,null,small); Invalidate();}
        finally{busy=false;}
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing){timer.Dispose();if(desktop!=null){desktop.Dispose();desktop=null;}foreach(var f in fonts.Values)f.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        mouse=new PointF(e.X/factor,e.Y/factor);
        if(!small&&!help&&!compare&&insight==0&&selected==null&&InPlot())paused=paused??chart;else paused=null;
        Cursor=hits.Any(z=>z.Box.Contains(mouse))?Cursors.Hand:Cursors.Default;
        Invalidate();
    }
    protected override void OnMouseLeave(EventArgs e)
    {base.OnMouseLeave(e);mouse=new PointF(-2,-2);paused=null;Invalidate();}
    protected override void OnMouseClick(MouseEventArgs e)
    {
        base.OnMouseClick(e);if(e.Button!=MouseButtons.Left)return;
        var item=hits.LastOrDefault(z=>z.Box.Contains(e.X/factor,e.Y/factor));
        if(item!=null){item.Go();Invalidate();}
    }
    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if(insight!=0){if(insight==2)costPage=Math.Max(0,Math.Min(costPage-Math.Sign(e.Delta),costLast));Invalidate();return;}
        if(compare&&m!=null&&m.Active!=null){comparePage=Math.Max(0,Math.Min(comparePage-Math.Sign(e.Delta),LastHistoryPage()));Invalidate();return;}
        if(!small&&!help&&selected!=null){modePage=Math.Max(0,Math.Min(modePage-Math.Sign(e.Delta),modeLast));Invalidate();return;}
        if(!small&&!help&&!compare&&selected==null&&d!=null){page=Math.Max(0,Math.Min(page-Math.Sign(e.Delta),(groups.Count-1)/PageSize));Invalidate();}
    }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(e.KeyCode==Keys.Escape){if(help||compare||insight!=0)Navigate(0);else if(small)Toggle();else CloseDetail();}
        if(e.KeyCode==Keys.F5)Fetch();
        if(e.KeyCode==Keys.F1){if(small)Toggle();Navigate(help?0:4);}
        if(e.KeyCode==Keys.M)Toggle();
        if(e.KeyCode==Keys.P)Pin();
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e){base.OnPaint(e);PaintPanel(e.Graphics);}
    void PaintPanel(Graphics gr)
    {
        g=gr;hits.Clear();
        g.Clear(Color.White);g.ScaleTransform(factor,factor);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        g.TextRenderingHint=TextRenderingHint.AntiAliasGridFit;
        g.TextContrast=3;
        if(small){Mini();return;}
        Navigation();
        if(help){Explain();return;}
        if(m==null){Empty();return;}
        if(compare&&m.Active!=null){ComparePage();return;}
        if(compare){Foot();return;}
        if(insight==2){Prices();return;}
        if(insight==3){DataPage();return;}
        if(d==null){Empty();return;}
        if(selected==null){Summary();RangeMenu();Metrics();Trend();Tasks();}
        else Detail(groups.First(z=>z.Id==selected));
        Foot();
    }
    string Stamp(DateTime t){return t.ToString(t.Date==m.Now.Date?"HH:mm":"MM/dd HH:mm");}
    void Empty()
    {
        int y=small?53:H/2-54;
        string msg=failure!=null?"暂时无法读取记录":m==null?"正在读取本机用量…":m.Used>=0?"上一周期已结束":"还没有本机周额度记录";
        string text=failure!=null?"将自动重试  ·  "+failure:m==null?"首次打开需要几秒钟":"Codex 写入新记录后会自动更新";
        Txt(msg,8,y,W-16,32,small?15:19,Ink,true,1);
        Txt(text,6,y+33,W-12,26,13,Gray,false,1);
        if(!small && m!=null)Btn("重新读取",W/2-44,y+90,88,31,Fetch);
    }
    void Summary()
    {
        bool narrow=W<580;
        bool stale=m.Outlook.WeekStale;
        int left=Side, mid=Side+Inner*40/100, last=Side+Inner*72/100;
        int width=mid-left-12;
        Txt(m.Anchored?"预计周剩余":"官方周剩余",left-1,65,width,22,15,Gray,true);
        int size=Math.Min(44,(int)((width-4)/Math.Max(4.7,m.Display.Length*.61)));
        Txt(m.Display,left-5,85,width+6,51,size,stale?Warn:Teal,true,0,true);
        Txt(m.Valid?("官方 "+m.Remaining+(stale?"   ·   旧记录":"")):"等待新的额度记录",left-1,134,width,23,13,stale?Warn:Gray);
        int smallSize=narrow?22:27;
        Txt(m.Valid?"本周已用":"本机累计",mid,65,last-mid,22,15,Gray,true);
        Txt(Meter.Units(m.Valid?m.WeeklyTokens:m.All.Sum(r=>r.Tokens)),mid-2,90,last-mid,44,smallSize,Ink,true,0,true);
        Txt(m.Valid&&m.FullTokens>0?"满周约 "+Meter.Units(m.FullTokens):m.Valid?"满周待估算":"本机 Token",mid,134,last-mid,23,13,Gray);
        var f=m.Outlook;
        bool hover=Hot(last-6,60,RightEdge-last+10,98,delegate{Navigate(3);});
        if(hover)Block(last-6,60,RightEdge-last+10,98,Light,6);
        Txt(f.Early?"预计下次刷新":"距周重置",last,65,RightEdge-last,22,15,Gray,true);
        Txt(f.Early?f.EarlyDay:ResetCountdown(),last-2,90,RightEdge-last+5,44,smallSize-1,Ink,true);
        Txt(f.Early?f.EarlyDate.ToString("M/d")+" · "+f.EarlyRange:m.Valid?m.Reset.ToString("M/d HH:mm")+" 重置":"等待记录",last,134,RightEdge-last+3,23,narrow?12:13,Gray);
        Block(left,164,Inner,5,Light,2.5f);
        if(m.Valid&&m.Estimate>0){
            float fill=Math.Max(5,(float)(Inner*m.Estimate/100));
            Block(left,164,fill,5,stale?Gray:m.Estimate<=10?Warn:Teal,2.5f);
        }
    }
    void RangeMenu()
    {
        int y=180+Extra/3;
        string[] labels={"5 分钟","30 分钟","1 小时",m.Valid?"本周":"近 7 天","全部"};
        int[] ranges={5,30,60,0,-1};
        int cell=Math.Min(86,(Inner-114)/5);
        Block(Side,y,cell*5+4,35,Light,8);
        for(int j=0;j<5;j++){
            int n=ranges[j],x=Side+2+j*cell;
            bool on=!marked.HasValue&&period==n;
            bool hot=Hot(x,y+2,cell,31,delegate{Window(n);});
            if(on||hot)Block(x,y+2,cell,31,on?Ink:Tint,6);
            Txt(labels[j],x,y+1,cell,31,14,on?Color.White:Ink,on,1);
        }
        Btn(marked.HasValue?"重新计量":"从现在计量",RightEdge-100,y+1,100,33,StartMark,marked.HasValue);
    }
    string RangeName(){return marked.HasValue?"计量期间":period<0?"全部":period==0?(m.Valid?"本周":"近 7 天"):period==60?"近 1 小时":"近 "+period+" 分钟";}
    string Rate(){return Double.IsNaN(d.TokensPerMinute)?"不足 1 分钟":Meter.Units(d.TokensPerMinute)+" Token/分";}
    string Hour(){return Double.IsNaN(d.HourlyTokens)?"—":Meter.Units(d.HourlyTokens);}
    string Share(){
        if(Double.IsNaN(d.HourlyShare))return "—";
        if(d.HourlyShare>0&&d.HourlyShare<.01)return "<0.01%";
        return d.HourlyShare.ToString("F2")+"%";
    }
    string Pace()
    {
        if(Double.IsNaN(d.HourlyShare)||d.HourlyShare<=0)return "";
        double minutes=60/d.HourlyShare;
        string duration=minutes>=1440?(minutes/1440).ToString("0.#")+" 天":
            minutes>=60?(minutes/60).ToString("0.#")+" 小时":
            minutes<1?Math.Max(1,Math.Round(minutes*60))+" 秒":minutes.ToString("0.#")+" 分钟";
        return "约 "+duration+" 用掉 1%";
    }
    void Metrics()
    {
        int col=Inner/4;
        int y=224+Extra*2/3;
        string[] captions={RangeName()+"用量",d.AllTime?"平均每小时用量":"预计每小时用量","周额度消耗/时",d.ResetsFirst?"理论时长·先重置":"预计还能用"};
        string[] values={Meter.Units(d.Tokens),Hour(),Share(),TimeLeft()};
        for(int j=0;j<4;j++){
            int x=Side+j*col;
            if(j==3)Block(x-6,y-2,RightEdge-x+6,58,Tint,8);
            int a=x+(j==3?5:0);
            Txt(captions[j],a-1,y,col-5,23,W<530?13:14,j==3?Teal:Gray,j==3);
            int size=W<535?19:W<610?22:24;
            if(j==3&&values[j].Length>=8)size-=3;
            Txt(values[j],a-2,y+20,col-2,34,size,j==3?Teal:Ink,true,0,j!=3);
        }
    }
    int PlotTop{get{return 309+Extra;}}
    int PlotBottom{get{return taskY-45;}}
    int PlotLeft{get{return Side+67;}}
    bool InPlot(){return mouse.X>=PlotLeft-3&&mouse.X<=RightEdge+3&&mouse.Y>=PlotTop-3&&mouse.Y<=PlotBottom+2;}
    void Trend()
    {
        var series=paused??chart;
        var vals=series.Values;
        int n=vals.Count;
        int x=PlotLeft,right=RightEdge-2,y=PlotTop,baseY=PlotBottom;
        float wide=right-x,high=baseY-y;
        if(n==0||high<10){
            Txt("正在积累趋势数据",Side,286+Extra,Inner,taskY-293-Extra,14,Gray,false,1);
            Rule(taskY-1);return;
        }
        double range=Math.Max(1,(vals[n-1].End-vals[0].End).TotalSeconds);
        var pts=vals.Select(v=>new PointF(n==1?right:x+(float)((v.End-vals[0].End).TotalSeconds/range*wide),
                             baseY-(float)(v.Tokens/series.Ceiling*high))).ToArray();
        int hover=-1;
        if(InPlot()){
            hover=0;
            for(int j=1;j<n;j++)if(Math.Abs(pts[j].X-mouse.X)<Math.Abs(pts[hover].X-mouse.X))hover=j;
        }
        string info="用量趋势   ·   每 "+series.Interval;
        if(hover>=0){
            var item=vals[hover];
            info=series.Stamp(item.End.AddSeconds(-series.Step))+" – "+series.Stamp(item.End)+"    "+Meter.Units(item.Tokens)+" Token";
        }
        Txt(info,Side-1,278+Extra,Inner-160,24,14,hover>=0?Teal:Gray,hover>=0);
        Txt(Rate(),RightEdge-166,278+Extra,168,24,14,Ink,true,2);
        int divs=high>=80?2:1;
        for(int j=0;j<=divs;j++){
            float yy=baseY-high*j/divs;
            Line(x,yy,right,yy,Muted);
            Txt(j==0?"0":Meter.Units(series.Ceiling*j/divs),Side-6,yy-10,68,20,13,Gray,false,2,true);
        }
        if(n>1){
            var poly=pts.Concat(new[]{new PointF(right,baseY),new PointF(pts[0].X,baseY)}).ToArray();
            using(var br=new LinearGradientBrush(new RectangleF(x,y,wide,high),Color.FromArgb(37,Teal),Color.FromArgb(3,Teal),90f))g.FillPolygon(br,poly);
            using(var pen=new Pen(Teal,2.15f)){pen.LineJoin=LineJoin.Round;pen.StartCap=LineCap.Round;pen.EndCap=LineCap.Round;g.DrawLines(pen,pts);}
        }
        if(hover>=0)Line(pts[hover].X,y,pts[hover].X,baseY,Gray);
        var current=pts[hover>=0?hover:n-1];
        using(var b=new SolidBrush(Teal)){
            g.FillEllipse(Brushes.White,current.X-5,current.Y-5,10,10);
            g.FillEllipse(b,current.X-3.6f,current.Y-3.6f,7.2f,7.2f);
        }
        string first=series.Stamp(vals[0].End),last=series.Stamp(vals[n-1].End);
        Txt(n==1?"":first,x-19,baseY+6,112,25,13,Gray);
        Txt(last,RightEdge-110,baseY+6,112,25,13,Gray,false,2);
        Txt(Pace(),x+90,baseY+6,Math.Max(1,right-x-194),25,13,Teal,true,1);
        Rule(taskY-1);
    }
    void Tasks()
    {
        int bar=taskY+9;
        Btn("按对话",Side,bar,71,30,delegate{turns=false;page=0;Rebuild();},!turns);
        Btn("按每次提问",Side+76,bar,98,30,delegate{turns=true;page=0;Rebuild();},turns);
        Txt("近 60 秒   ·   共 "+groups.Count+" 项",Side+180,bar,Inner-295,30,13,Gray);
        Btn(new[]{"按时间 ↓","按分钟用量 ↓","按累计 ↓"}[sort],RightEdge-116,bar,116,30,delegate{sort=(sort+1)%3;page=0;Rebuild();},false,true);
        var rows=groups.Skip(page*PageSize).Take(PageSize).ToArray();
        if(rows.Length==0)Txt("暂无本机用量记录",Side,taskY+46,Inner,H-taskY-111,15,Gray,false,1);
        for(int j=0;j<rows.Length;j++){
            Group row=rows[j];int y=taskY+45+j*rowH;
            if(j>0)Line(Side,y,RightEdge,y,Light);
            if(Hot(Side-5,y,Inner+10,rowH,delegate{OpenDetail(row);}))Block(Side-5,y,Inner+10,rowH,Light,6);
            int textY=y+(rowH-45)/2;
            bool dated=row.First.Date!=row.Last.Date;
            string fmt=dated?"MM/dd HH:mm":"HH:mm";
            string time=(row.First.Date==row.Last.Date&&row.First.Date!=m.Now.Date?row.First.ToString("M/d "):"")+row.First.ToString(fmt)+" – "+row.Last.ToString(fmt);
            int timeWidth=dated?168:row.First.Date==m.Now.Date?88:123;
            if(W<558&&dated){time=row.Last.ToString("MM/dd HH:mm");timeWidth=86;}
            Txt(row.Title,Side-1,textY,Inner-172-timeWidth,24,15,Ink,true);
            Txt(time,RightEdge-166-timeWidth,textY,timeWidth,23,13,Gray,false,2);
            Txt(SpeedLabel(row),Side-1,textY+21,73,22,13,Ink,true);
            bool compact=W<536;
            string profile=row.Model+(compact?" · ":"   ·   推理：")+row.Effort;
            Txt(profile,Side+70,textY+21,Inner-278,22,compact&&row.Effort.Length>5?12:13,Gray);
            Txt(Meter.Units(row.Recent)+" Token/分",RightEdge-183,textY,170,24,16,Teal,true,2);
            string price=Money(row.Cost);
            int priceWidth=price.Length>11?101:price.Length>10?89:price.Length>8?79:68;
            string total=Meter.Units(row.Total);
            string prefix=priceWidth>80||total.Length>6?"累计 ":turns?"本次累计 ":"对话累计 ";
            Txt(prefix+total,RightEdge-211,textY+21,193-priceWidth,22,13,Ink,false,2);
            Txt(price,RightEdge-priceWidth-13,textY+21,priceWidth,22,13,Gray,false,2);
            Txt("›",RightEdge-11,textY+5,13,30,18,Gray,false,2);
        }
        if(page>0)Btn("上一页",Side-4,H-56,66,25,delegate{page--;},false,true);
        Txt(groups.Count>0?"第 "+(page+1)+" / "+((groups.Count+PageSize-1)/PageSize)+" 页":"",88,H-56,W-176,25,13,Gray,false,1);
        if((page+1)*PageSize<groups.Count)Btn("下一页",RightEdge-63,H-56,66,25,delegate{page++;},false,true);
    }
    string SpeedLabel(Group row)
    {
        if(row.Speed=="未标速度")return "速度未记录";
        return (turns?"本轮：":"当前：")+row.Speed;
    }
    void OpenDetail(Group row)
    {
        selected=row.Id;modePage=0;fastOnly=false;
        showChildren=row.History.All(s=>s.Child);
        paused=null;
    }
    void Detail(Group row)
    {
        Btn("‹ 返回",Side,62,65,30,CloseDetail);
        Txt(row.Title,Side+75,62,Inner-75,30,17,Ink,true);
        Txt(SpeedLabel(row),Side-1,96,89,27,16,Teal,true);
        Txt(row.Model+"   ·   推理强度："+row.Effort,Side+87,96,Inner-87,27,16,Ink,true);
        string range=row.First.ToString("MM/dd HH:mm")+" – "+row.Last.ToString(row.First.Date==row.Last.Date?"HH:mm":"MM/dd HH:mm");
        Txt(range,Side-1,124,Inner-215,23,13,Gray);
        Txt("API 折合人民币  "+Money(row.Cost),RightEdge-219,123,219,25,15,Teal,true,2);
        Rule(152);
        long input=row.Items.Sum(z=>z.Row.Input),cache=row.Items.Sum(z=>z.Row.Cached),output=row.Items.Sum(z=>z.Row.Output);
        var labels=new[]{turns?"本次提问累计":"对话累计","最近 60 秒","占本机全部用量","未缓存输入","缓存输入","输出（含推理）"};
        var values=new[]{Meter.Units(row.Total),Meter.Units(row.Recent),(100d*row.Total/m.All.Sum(e=>e.Tokens)).ToString("F2")+"%",
                         Meter.Units(input-cache),Meter.Units(cache),Meter.Units(output)};
        for(int i=0;i<6;i++){
            int col=i%3,x=Side+col*Inner/3,y=157+i/3*53;
            if(i==1||i==2)Line(x,162,x,255,Muted);
            if(col>0)x+=14;
            Txt(labels[i],x-1,y,Inner/3-14,21,13,Gray);
            Txt(values[i],x-2,y+19,Inner/3-12,27,19,i<2?Teal:Ink,true,0,true);
        }
        Rule(265);
        ModeHistory(row);
    }
    void ModeHistory(Group row)
    {
        bool hasChildren=row.History.Any(s=>s.Child);
        if(!hasChildren)showChildren=false;
        Txt("历史模型与速度",Side-1,274,Inner-243,30,16,Ink,true);
        if(hasChildren){
            Btn("主对话",RightEdge-235,274,68,30,delegate{showChildren=false;modePage=0;},!showChildren);
            Btn("子任务",RightEdge-162,274,68,30,delegate{showChildren=true;modePage=0;},showChildren);
        }
        Btn("只看快速",RightEdge-85,274,85,30,delegate{fastOnly=!fastOnly;modePage=0;},fastOnly);
        var rows=ModeInterval.Compact(row.History,showChildren).Where(s=>!fastOnly||s.Fast).ToList();
        int count=Math.Max(1,(H-408)/43);
        modeLast=Math.Max(0,(rows.Count-1)/count);
        modePage=Math.Max(0,Math.Min(modePage,modeLast));
        int time=Side+Math.Min(84,Inner/7),model=time+Math.Min(186,Inner/4+10);
        int level=RightEdge-Math.Min(180,Inner/3),speed=RightEdge-60;
        Txt("轮次",Side-1,308,time-Side,26,13,Gray);
        Txt("用量记录时间",time,308,model-time,26,13,Gray);
        Txt("模型",model,308,level-model,26,13,Gray);
        Txt("推理强度",level,308,speed-level,26,13,Gray,false,1);
        Txt("速度",speed,308,60,26,13,Gray,false,2);
        Rule(335);
        int y=336;
        foreach(var interval in rows.Skip(modePage*count).Take(count)){
            Txt(interval.Rounds,Side-1,y,time-Side,42,13,Ink,true);
            DateTime a=interval.First.At,b=interval.Last.At;
            string first=a.ToString("MM/dd HH:mm"),last=b.ToString("MM/dd HH:mm");
            bool wrap=first!=last&&(a.Date!=b.Date||model-time<137);
            string periodText=first==last||wrap?first:first+" – "+b.ToString("HH:mm");
            Txt(periodText,time,y,model-time,wrap?22:42,13,Ink);
            if(wrap)Txt("至 "+(a.Date==b.Date?b.ToString("HH:mm"):last),time,y+19,model-time,21,13,Gray);
            Txt(interval.Model,model,y,level-model,42,13,Ink);
            Txt(interval.Effort,level,y,speed-level,42,13,Ink,false,1);
            if(interval.Fast)Block(speed+8,y+9,52,24,Tint,5);
            Txt(interval.Speed=="未标速度"?"未记录":interval.Speed,speed+(interval.Fast?8:0),y,interval.Fast?52:60,42,
                13,interval.Fast?Teal:Ink,true,interval.Fast?1:2);
            y+=43;Rule(y-1);
        }
        if(rows.Count==0)Txt(fastOnly?"没有快速或极速用量记录":"暂无用量记录",Side,339,Inner,H-404,14,Gray,false,1);
        if(modePage>0)Btn("上一页",Side,H-61,64,27,delegate{modePage--;},false,true);
        Txt((modePage+1)+" / "+(modeLast+1)+"    共 "+rows.Count+" 段  ·  按最近用量排序",Side+65,H-62,Inner-130,28,13,Gray,false,1);
        if(modePage<modeLast)Btn("下一页",RightEdge-64,H-61,64,27,delegate{modePage++;},false,true);
    }
    void Foot()
    {
        Rule(H-29);
        bool warn=m.Errors>0||failure!=null||!m.Valid||m.Outlook.WeekStale;
        Group detail=selected==null||insight!=0?null:groups.Find(g=>g.Id==selected);
        string status=failure!=null?"读取失败，保留旧数据":m.Errors>0?"有 "+m.Errors+" 项读取异常，估算暂停":
            detail!=null?(detail.Cost.MissingCount>0?"未定价 "+Meter.Units(detail.Cost.MissingTokens)+"  ·  ":"")+"快速加价 "+(detail.Cost.PricedCount>0?ApiPrice.Label(detail.Cost.FastExtra):"—")+"  ·  缓存净省 "+(detail.Cost.PricedCount>0?ApiPrice.Label(detail.Cost.CacheSaved):"—"):
            !m.Valid?"无有效周快照，仍可查看本机用量":m.Outlook.WeekStale?"周快照已旧，等待新记录":
            "周额度记录 "+Fresh(m.Snapshot)+(d!=null&&!d.AllTime?"   ·   时长按"+RangeName()+"平均用量推算":"");
        Txt(status,Side-1,H-28,Inner-98,26,13,warn?Warn:Gray);
        Btn("数据状态 ›",RightEdge-87,H-28,87,26,delegate{Navigate(3);},false,true);
    }
    void Mini()
    {
        Logo(17,14);Txt("周额度",44,7,W-284,29,14,Ink,true);
        Btn(marked.HasValue?"回到 30 分钟":"从现在计量",W-232,8,103,28,delegate{if(marked.HasValue)Window(30);else StartMark();},marked.HasValue);
        Btn(TopMost?"已置顶":"置顶",W-124,8,57,28,Pin,TopMost);
        Btn("展开",W-62,8,48,28,Toggle);
        if(m==null||d==null){Empty();return;}
        int cut=85+Math.Max(0,(H-168)/3);
        Txt(m.Display,11,35,W/2+22,cut-36,Math.Min(36,(W/2+12)/6),m.Outlook.WeekStale?Warn:Teal,true,0,true);
        Txt(m.Outlook.Early?"预计刷新 · "+m.Outlook.EarlyDay:"距周重置 "+ResetCountdown(),W/2,cut-49,W/2-14,23,14,Ink,true,2);
        Txt(m.Valid?"官方周剩余 "+m.Remaining+" · "+Fresh(m.Snapshot):"暂无周额度快照",W/2,cut-27,W/2-14,22,13,Gray,false,2);
        Line(17,cut,W-17,cut,Muted);
        int a=cut+3+(H-cut-83)/5,b=cut+(H-cut)/2-13,c=H-29;
        Txt(RangeName()+"   "+Meter.Units(d.Tokens)+" Token",14,a,W/2+24,24,14,Ink,true);
        Txt(Rate(),W/2+18,a,W/2-32,24,14,Ink,true,2);
        Txt("每小时 "+Hour()+" Token",14,b,W/2+17,24,14,Gray);
        Txt("周额度消耗 "+Share()+"/时",W/2+12,b,W/2-26,24,14,Gray,false,2);
        Txt(failure!=null?"读取异常":(d.ResetsFirst?"先重置 · 理论 ":"预计还能用  ")+TimeLeft(),14,c,W/2+25,22,14,m.Errors>0||failure!=null?Warn:Teal,true);
        Txt(m.Outlook.Early?m.Outlook.EarlyDate.ToString("M/d")+" · "+m.Outlook.EarlyRange:m.Valid?m.Reset.ToString("M/d HH:mm")+" 重置":"",W/2+21,c,W/2-35,22,13,Gray,false,2);
    }
    string DayLine()
    {
        if(m.Hours<1d/60||m.Errors>0)return "同一时段的用量可在历史对比中查看";
        double a=m.Today.Rate(m.Hours,m.Scale),b=m.Yesterday.Rate(m.Hours,m.Scale);
        if(Double.IsNaN(a)||Double.IsNaN(b)||b<=0)return "昨日同期记录不足，暂不比较速度";
        double ratio=a/b;
        if(ratio>=.995&&ratio<=1.005)return "今天的周额度消耗速度与昨天同期接近";
        return (ratio>1?"今天消耗更快":"今天消耗更慢")+"   今天 "+Speed(a)+"  ·  昨天同期 "+Speed(b);
    }
    string Speed(double v)
    {
        if(Double.IsNaN(v))return "—";
        return v>0&&v<.01?"<0.01%/时":v.ToString("F2")+"%/时";
    }
    int HistoryPageSize(){return Math.Max(2,(H-363)/53);}
    int LastHistoryPage(){return m==null?0:Math.Max(0,(m.Cycles.Count-1)/HistoryPageSize());}
    void ComparePage()
    {
        int w=Inner, x=Side, right=RightEdge;
        int y=60;
        Txt("今日与昨日",x-1,y,w/2,29,18,Ink,true);
        Txt("同一时段   00:00 – "+m.Now.ToString("HH:mm"),x+w/2,y,w-w/2,29,14,Gray,false,2);
        int col1=w*22/100,col2=w*24/100,col3=w*27/100,col4=w-col1-col2-col3;
        int x2=x+col1,x3=x2+col2,x4=x3+col3;
        Txt("日期",x-1,y+33,col1,22,14,Gray);
        Txt("Token 总量",x2,y+33,col2,22,14,Gray,false,2);
        Txt("Token / 小时",x3,y+33,col3,22,14,Gray,false,2);
        Txt("周额度 / 小时",x4,y+33,col4,22,14,Gray,false,2);
        for(int j=0;j<2;j++){
            Daily day=j==0?m.Today:m.Yesterday;
            int ry=y+58+31*j;
            Color c=j==0?Teal:Ink;
            Txt((j==0?"今天  ":"昨天  ")+m.Now.AddDays(-j).ToString("M/d"),x-1,ry,col1+2,27,14,c,true);
            Txt(day.Count>0?Meter.Units(day.Tokens):"无记录",x2,ry,col2,27,16,c,true,2);
            Txt(Meter.Units(day.Average(m.Hours)),x3,ry,col3,27,16,c,true,2,true);
            Txt(Speed(day.Rate(m.Hours,m.Scale)).Replace("/时",""),x4,ry,col4,27,16,c,true,2,true);
        }
        string trend=DayLine().Split(new[]{"   "},StringSplitOptions.None)[0];
        Txt(trend,x-1,y+121,w,24,14,Teal,true);
        string dateNote=m.Start.Date==m.Now.Date&&m.Start>m.Now.Date.AddMinutes(1)&&m.Today.Tokens>m.WeeklyTokens?
            "今天含 "+m.Start.ToString("HH:mm")+" 重置前的用量。两天都按本机记录估算，含空闲时间。":
            "按同一账号、同一套餐的本机记录折算，平均速度包含空闲时间。";
        Txt(dateNote,x-1,y+146,w,23,13,Gray);
        Rule(237);
        Txt("历次周额度",x-1,246,w/2,30,18,Ink,true);
        Txt("同账号、同套餐  ·  共 "+m.Cycles.Count+" 期",x+w/2,246,w-w/2,30,13,Gray,false,2);
        int a=w*29/100,b=w*20/100,cw=w*25/100,dw=w-a-b-cw;
        int xB=x+a,xC=xB+b,xD=xC+cw;
        Txt("首次记录",x-1,280,a,22,14,Gray);
        Txt("本机已用",xB,280,b,22,14,Gray,false,2);
        Txt("满周估算",xC,280,cw,22,14,Gray,false,2);
        Txt("与上期比",xD,280,dw,22,14,Gray,false,2);
        int size=HistoryPageSize();
        comparePage=Math.Min(comparePage,LastHistoryPage());
        int room=H-382;
        int rowSize=Math.Min(61,room/Math.Min(size,m.Cycles.Count));
        for(int j=0;j<size;j++){
            int ix=j+size*comparePage;
            if(ix>=m.Cycles.Count)break;
            var cycle=m.Cycles[ix];bool live=cycle==m.Active&&m.Valid;
            int ry=306+j*rowSize;
            long full=live?m.FullTokens:cycle.Capacity;
            Color fg=live?Teal:Ink;
            var prior=ix+1<m.Cycles.Count?m.Cycles[ix+1]:null;
            string delta="—";
            if(live&&m.Prior&&cycle.Accepted.Count==0)delta="沿用历史";
            else if(full>0&&prior!=null&&prior.Reliable&&(live||cycle.Reliable)){
                double pct=100d*(full-prior.Capacity)/prior.Capacity;
                delta=Math.Abs(pct)<.05?"持平":(pct>0?"+":"−")+Math.Abs(pct).ToString("F1")+"%";
            }
            Txt((live?"本期  ":"")+cycle.First.ToString("MM/dd HH:mm"),x-1,ry,a+2,25,14,fg,true);
            Txt(Meter.Units(cycle.Tokens),xB,ry,b,25,15,fg,true,2,true);
            Txt(full>0?Meter.Units(full):"—",xC,ry,cw,25,16,fg,true,2,true);
            Txt(delta,xD,ry,dw,25,15,fg,true,2);
            string source=live&&m.Prior?"历史数据占估算的 "+(m.HistoricalPart*100).ToString("F0")+"%":cycle.Reliable?"按该期用法估算":"样本较少";
            string consumption="官方剩余 "+(100-cycle.FirstUsed)+"% → "+(100-cycle.Track.Level)+"%";
            Txt(consumption+"     "+source,x-1,ry+22,w-4,22,13,Gray);
            if(j+1<size&&ix+1<m.Cycles.Count)Rule(ry+rowSize-2);
        }
        if(LastHistoryPage()>0){
            if(comparePage>0)Btn("上一页",x,H-78,64,24,delegate{comparePage--;},false,true);
            Txt((comparePage+1)+" / "+(LastHistoryPage()+1),x,H-78,w,24,13,Gray,false,1);
            if(comparePage<LastHistoryPage())Btn("下一页",right-64,H-78,64,24,delegate{comparePage++;},false,true);
        }
        Rule(H-51);
        Txt("满周估算按 100% 折算。模型、速度和缓存都会改变可用 Token 数。",x-1,H-49,w+2,23,13,Gray);
        Txt("重置后先沿用历史数据，随后逐步改用本期用量。",x-1,H-27,w+2,22,13,Gray);
    }
    void Explain()
    {
        int top=68,step=Math.Min(114,(H-137)/5);
        Info(top,"周额度与时长","连续三天上午提前刷新后，首页会估计下一次。点击时间查看常规重置。","额外刷新时间仅供参考。预计还能用按选中时段的平均消耗推算。");
        Info(top+step,"图表与对话","时段仅影响图表和下方的时段指标，空闲时间也计入平均值。","列表绿色为最近 60 秒用量，累计值含子任务。1M 为百万，1B 为十亿。");
        Info(top+2*step,"模型与速度","当前设置取主对话最新记录。点开对话可按轮次查看历史和快速模式。","“数据状态”可查缓存、重复记录、上下文压缩用量和第三方许可。");
        Info(top+3*step,"API 人民币估价","费用页支持编辑及重载本机价表。部分缺价时只合计已知费用。","参考汇率为 1 美元兑 "+ApiPrice.YuanPerDollar.ToString("0.####")+" 元。金额与实际订阅扣款无关。");
        Info(top+4*step,"任务栏与提醒","最小化后从托盘恢复，右键可关闭低额提醒。关闭窗口即可退出。","官方余量进入 20%、10%、5% 和 0% 时提醒。快照过旧时暂停提醒。");
        Rule(H-65);
        string note=m!=null&&m.Calibrated?"用于估算的 "+Meter.Units(m.SampleTokens)+" Token 中，缓存输入占 "+(100*m.CacheShare).ToString("F1")+"%。":"记录不足时只显示官方剩余和本机 Token 用量。";
        Txt(note,Side,H-63,Inner,30,14,Teal,true);
        Txt("每 1.5 秒检查本机新记录。点下方按钮查看读取详情。",Side,H-34,Inner-110,25,13,Gray);
        Btn("数据状态",RightEdge-93,H-36,93,28,delegate{Navigate(3);});
    }
    internal void RestoreFromTray(){if(desktop!=null)desktop.ShowWindow();}
    void Info(int y,string title,string one,string two)
    {
        int sz=W<525?13:14;
        Txt(title,Side,y,Inner,26,16,Ink,true);
        Txt(one,Side,y+27,Inner,22,sz,Gray);
        Txt(two,Side,y+49,Inner,22,sz,Gray);
    }
#if PREVIEW
    void Shot(string path,int w,int h,float scale)
    {
        var size=new Size((int)(w*scale),(int)(h*scale));
        Arrange(size,scale);
        using(var b=new Bitmap(size.Width,size.Height))
        using(var gr=Graphics.FromImage(b)){PaintPanel(gr);b.Save(path+".png");}
    }
    internal void Preview(Meter data,string path)
    {
        m=data;Rebuild();
        Shot(path+"main",658,790,1);
        m=Demo.Create(true);Rebuild();Shot(path+"early",658,790,1);Shot(path+"earlymin",488,554,1);
        small=true;Shot(path+"earlymini",376,168,1);small=false;
        Navigate(3);Shot(path+"earlydata",488,554,1);Navigate(0);
        m=data;Rebuild();
        Navigate(2);Shot(path+"fees",658,790,1);Shot(path+"cmin",488,554,1);
        Navigate(3);Shot(path+"data",488,554,1);Navigate(0);
        compare=true; Shot(path+"compare",604,728,1); Shot(path+"comparemin",488,554,1); Shot(path+"compare125",604,728,1.25f); compare=false;
        small=true;Shot(path+"small",408,188,1);Shot(path+"tiny",376,168,1);
        small=false;help=true;Shot(path+"help",488,554,1);
        help=false;
        Shot(path+"narrow",488,554,1);Shot(path+"large",840,960,1);Shot(path+"dpi",604,728,1.25f);
        OpenDetail(groups[0]);Shot(path+"history",604,728,1);Shot(path+"historydpi",604,728,1.25f);
        fastOnly=true;Shot(path+"fast",488,554,1);
        selected=null;fastOnly=false;
        turns=true;sort=1;Rebuild();
        if(d!=null&&groups.Count>0)selected=groups[0].Id;
        Shot(path+"detail",488,554,1);
        selected=null;marked=m.Now.AddSeconds(-90);Rebuild();
        Shot(path+"mark",604,728,1);
        marked=null;period=-1;Rebuild();Shot(path+"all",604,728,1);
    }
#endif
}
internal static class App
{
    [STAThread] static void Main()
    {
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("zh-CN");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string home=Environment.GetEnvironmentVariable("CODEX_HOME");
        if(String.IsNullOrWhiteSpace(home))home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex");
#if PREVIEW
        using(var form=new Dashboard("",true))form.Preview(Demo.Create(),"");
#else
        ApiPrice.Reload();
        bool first;
        string name="Local\\CodexUsageMeter-v12-"+System.Security.Principal.WindowsIdentity.GetCurrent().User.Value;
        using(var wake=new System.Threading.EventWaitHandle(false,System.Threading.EventResetMode.AutoReset,name,out first)){
            if(!first){wake.Set();return;}
            using(var form=new Dashboard(home,false))
            using(var check=new Timer{Interval=350}){
                check.Tick+=delegate{if(wake.WaitOne(0))form.RestoreFromTray();};
                check.Start();Application.Run(form);
            }
        }
#endif
    }
}
