using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class Dashboard
{
    CostBreakdown bill=new CostBreakdown();
    List<Group> rankings=new List<Group>();
    int costPeriod=1,costPage,costLast;
    bool returnToCosts;
    long costCompression;
    string priceNote="";
    static string Money(CostBreakdown b)
    {
        if(b.MissingCount==0)return ApiPrice.Label(b.Yuan);
        return b.PricedCount==0?"未定价":"部分 "+ApiPrice.Label(b.Yuan).Replace("约 ","");
    }
    static string Duration(double hours)
    {
        if(Double.IsNaN(hours))return "待估算";
        if(hours<=0)return "已耗尽";
        if(hours<1d/60)return "<1 分钟";
        if(hours<1)return (int)(hours*60)+" 分钟";
        if(hours>9999)return ">9999 小时";
        return hours.ToString("0.#")+" 小时";
    }
    void Navigate(int n)
    {
        insight=(n==2||n==3)?n:0;
        help=n==4;compare=n==5;comparePage=0;paused=null;
        if(n==2){costPage=0;BuildCosts();}
        Invalidate();
    }
    void CloseDetail(){
        selected=null;
        if(returnToCosts){returnToCosts=false;insight=2;BuildCosts();}
    }
    void Navigation()
    {
        bool narrow=W<580;
        int unit=narrow?43:52;
        int x=RightEdge-5*(unit+5)-5;
        Logo(Side+1,17);Txt("Codex 周额度",Side+28,8,134,36,narrow?17:19,Ink,true);
        if(x-Side>242&&m!=null)
            Txt("更新于 "+m.Now.ToString("HH:mm"),Side+158,10,x-Side-160,31,13,failure==null?Gray:Warn);
        Btn(insight==2?"返回":"费用",x,11,unit,30,delegate{Navigate(insight==2?0:2);},insight==2,true);
        x+=unit+5;
        Btn(compare?"返回":"对比",x,11,unit,30,delegate{Navigate(compare?0:5);},compare,true);
        x+=unit+5;
        Btn(help?"返回":"说明",x,11,unit,30,delegate{Navigate(help?0:4);},help,true);
        x+=unit+15;
        Line(x-8,18,x-8,34,Muted);
        Btn("置顶",x,11,unit,30,Pin,TopMost);
        Btn("小窗",x+unit+5,11,unit,30,Toggle);
        Rule(52);
        if(compare&&(m==null||m.Active==null)){
            Txt("暂时没有周额度快照，仍可查看本机用量和费用",Side,58,Inner,25,13,Warn);
        }
    }
    string TimeLeft()
    {
        if(d.AllTime)return "跨周期";
        if(!m.Valid)return "暂无快照";
        if(m.Outlook.WeekStale)return "等新记录";
        if(m.Errors>0)return "记录不全";
        if(d.HoursLeft==0)return "已用完";
        if(d.HourlyShare==0)return "暂无消耗";
        return Duration(d.HoursLeft);
    }
    string ResetCountdown(){
        return m.Valid?Duration(m.Outlook.ResetHours):"—";
    }
    string Fresh(DateTime at)
    {
        if(at==DateTime.MinValue)return "无记录";
        return at.ToString(at.Date==m.Now.Date?"HH:mm":"MM/dd HH:mm");
    }
    void ForecastLine(int y,int h,string label,string value,string sub)
    {
        Rule(y-2);int split=Inner/2;
        Txt(label,Side-1,y+5,split,31,15,Ink,true);
        Txt(value,Side+split,y+4,Inner-split,33,W<553?15:18,Teal,true,2);
        Txt(sub,Side-1,y+36,Inner+2,25,W<525?12:13,Gray);
    }
    void DataPage()
    {
        int gap=Math.Min(95,(H-165)/6);
        Txt("刷新与数据状态",Side,64,Inner-190,34,20,Ink,true);
        Btn("重新读取",RightEdge-166,66,86,30,Fetch);
        Btn("返回",RightEdge-73,66,73,30,delegate{Navigate(0);});
        ForecastLine(112,gap,"常规周重置",m.Valid?m.Reset.ToString("M/d HH:mm")+" · "+ResetCountdown():"待更新",
            (failure!=null?"扫描失败，保留上次读数。":"")+"周额度记录 "+Fresh(m.Snapshot)+"   ·   本机扫描 "+Fresh(m.Now));
        ForecastLine(112+gap,gap,"历史与归档",m.CompressedFiles+" 份压缩文件",
            "扫描错误 "+m.Errors+" 项   ·   跳过重复 "+m.Duplicates+" 条   ·   加载缓存 "+m.CacheHits+" 份");
        ForecastLine(112+2*gap,gap,"累计普通用量",Meter.Units(m.All.Sum(r=>r.Tokens))+" Token",
            "仅统计本机当前账号可读记录。账号与设备不同，数字可能有差异。");
        ForecastLine(112+3*gap,gap,"上下文压缩 · 单列",Meter.Units(m.Compactions.Sum(r=>r.Tokens))+" Token",
            "共 "+m.Compactions.Count+" 次额外压缩，未加入普通用量、额度预测和 API 金额。");
        ForecastLine(112+4*gap,gap,"估算依据",m.Basis,
            "快照超过 60 分钟暂停预测。官方整数与本机估算可能因记账延迟而不同。");
        ForecastLine(112+5*gap,gap,"额外刷新",m.Outlook.Early?m.Outlook.ResetNote(m):"暂无可靠时间",
            m.Outlook.Early?"按最近连续三天上午的提前刷新推测。确切时间与到账情况以新记录为准。":
            "临时活动可能早于周重置。检测到新周期后自动更新，不预先增加余额。");
        Btn("第三方许可",Side,H-47,100,30,Licenses);
        Txt("缓存仅供本机当前 Windows 用户读取",Side+108,H-47,Inner-108,30,13,Gray,false,2);
    }
    void Licenses()
    {
        using(var s=typeof(Dashboard).Assembly.GetManifestResourceStream("notices.txt"))
        using(var form=new Form{Text="开源组件与许可",Size=new Size(640,500),StartPosition=FormStartPosition.CenterParent}){
            if(s==null)return;
            using(var sr=new StreamReader(s))
                form.Controls.Add(new TextBox{Multiline=true,ReadOnly=true,ScrollBars=ScrollBars.Vertical,Dock=DockStyle.Fill,Text=sr.ReadToEnd().Replace("\r\n","\n").Replace("\n","\r\n")});
            form.ShowDialog(this);
        }
    }
    void BuildCosts()
    {
        if(m==null)return;
        DateTime start=costPeriod==0?m.Now.Date:costPeriod==1?(m.Valid?m.Start:m.Now.AddDays(-7)):
            costPeriod==2?new DateTime(m.Now.Year,m.Now.Month,1):DateTime.MinValue;
        List<Reading> items=costPeriod==1&&m.Valid?m.Events:m.All.Where(i=>i.At>=start).ToList();
        costCompression=m.Compactions.Where(i=>i.At>=start).Sum(i=>i.Tokens);
        bill=CostBreakdown.Sum(items);
        rankings=Group.ByCost(m,items);
    }
    void SelectPeriod(int index){costPage=0;costPeriod=index;BuildCosts();}
    void OpenCostDetail(Group row)
    {
        turns=false;insight=0;Rebuild();
        var full=groups.Find(x=>x.Id==row.Id);
        if(full==null)return;
        OpenDetail(full);returnToCosts=true;
    }
    void ReloadPrices()
    {
        bool ok=ApiPrice.Reload();
        priceNote=ok?"价表已更新，全部金额已重算":ApiPrice.LastError;
        Rebuild();
    }
    void Prices()
    {
        int top=308;
        bool narrow=W<535;
        int btn=narrow?63:74;
        Txt("API 费用估算",Side-1,62,Inner-178,34,20,Ink,true);
        Btn("编辑价表",RightEdge-166,65,81,30,delegate{priceNote=ApiPrice.Edit()?"保存后点“重载价表”生效":ApiPrice.LastError;});
        Btn("重载价表",RightEdge-80,65,80,30,ReloadPrices);
        string[] periods={"今天",m.Valid?"本周":"近 7 天","本月","全部"};
        for(int i=0;i<periods.Length;i++){
            int ix=i;
            Btn(periods[i],Side+(btn+6)*i,106,btn,29,delegate{SelectPeriod(ix);},i==costPeriod);
        }
        Txt("按当前价表折算",RightEdge-136,106,137,28,13,Gray,false,2);
        string[] captions={"合计"+(bill.MissingCount>0?" · 已定价":""),"快速与极速加价","缓存净节省"};
        string[] sums={bill.PricedCount==0&&bill.MissingCount>0?"—":ApiPrice.Label(bill.Yuan),
            bill.PricedCount==0?"—":ApiPrice.Label(bill.FastExtra),bill.PricedCount==0?"—":ApiPrice.Label(bill.CacheSaved)};
        for(int i=0;i<3;i++){
            int x=Side+i*Inner/3;
            if(i>0)Line(x,151,x,201,Muted);
            int left=x+(i==0?0:10);
            Txt(captions[i],left-1,144,Inner/3-9,24,14,Gray);
            Txt(sums[i],left-2,167,Inner/3-9,37,narrow?16:W<605?18:21,i==0?Teal:Ink,true);
        }
        string totals="普通 "+Meter.Units(bill.Tokens)+"   ·   上下文压缩 "+Meter.Units(costCompression)+"（单列）";
        Txt(totals,Side-1,206,Inner-125,26,narrow?12:13,Gray);
        Txt("未定价 "+Meter.Units(bill.MissingTokens),RightEdge-128,206,129,26,13,bill.MissingCount>0?Warn:Gray,false,2);
        Rule(239);
        Txt("对话费用排行",Side-1,246,170,28,16,Ink,true);
        Txt("点击查看整段对话",RightEdge-200,246,202,28,13,Gray,false,2);
        int totalX=RightEdge-(narrow?260:310),plusX=RightEdge-(narrow?181:210),sumX=RightEdge-112;
        Txt("对话",Side-1,276,totalX-Side,25,13,Gray);
        Txt("Token",totalX-8,276,74,25,13,Gray,false,2);
        Txt("加价",plusX-5,276,sumX-plusX+5,25,13,Gray,false,2);
        Txt("费用 ↓",sumX+2,276,111,25,13,Gray,false,2);
        Rule(top-3);
        int count=Math.Max(1,(H-top-113)/38);
        costLast=Math.Max(0,(rankings.Count-1)/count);costPage=Math.Min(costLast,costPage);
        if(rankings.Count==0)Txt("这个时段暂无用量记录",Side,top,Inner,70,15,Gray,false,1);
        int y=top;
        foreach(var row in rankings.Skip(costPage*count).Take(count)){
            var item=row;
            if(Hot(Side-4,y,Inner+8,37,delegate{OpenCostDetail(item);}))Block(Side-4,y,Inner+8,37,Light,4);
            Txt(row.Title,Side-1,y,totalX-Side-9,37,14,Ink,true);
            Txt(Meter.Units(row.Total),totalX-8,y,74,37,13,Gray,false,2);
            string extra=row.Cost.PricedCount==0?"—":ApiPrice.Label(row.Cost.FastExtra).Replace("约 ","");
            Txt(extra,plusX-5,y,sumX-plusX+5,37,narrow?12:13,Gray,false,2);
            Txt(Money(row.Cost),sumX+2,y,111,37,narrow?13:14,Teal,true,2);
            Rule(y+37);y+=38;
        }
        if(costPage>0)Btn("上一页",Side,H-110,62,27,delegate{costPage--;},false,true);
        Txt((costPage+1)+" / "+(costLast+1)+"   ·   共 "+rankings.Count+" 个对话",Side+65,H-110,Inner-130,27,13,Gray,false,1);
        if(costPage<costLast)Btn("下一页",RightEdge-62,H-110,62,27,delegate{costPage++;},false,true);
        string price=(ApiPrice.Custom?"自定义":"内置")+"价表 "+ApiPrice.PriceDate+"   ·   汇率 "+ApiPrice.RateDate+"   ·   $1 = ¥"+ApiPrice.YuanPerDollar.ToString("0.####");
        Txt(price,Side-1,H-80,Inner,24,narrow?12:13,Ink);
        string note=!String.IsNullOrEmpty(ApiPrice.LastError)?ApiPrice.LastError:priceNote!=""?priceNote:"加价以标准速度为基准，缓存净节省已扣除写入溢价。";
        Txt(note,Side-1,H-55,Inner,23,13,String.IsNullOrEmpty(ApiPrice.LastError)?Gray:Warn);
        Txt("只计算可定价的模型 Token。上方金额仅为 API 估价，不代表订阅扣费。",Side-1,H-32,Inner,23,narrow?12:13,Gray);
    }
}
