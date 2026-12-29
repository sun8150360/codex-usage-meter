using System;
using System.IO;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// All costs are estimates at a single reference price, never subscription charges.
// Keep the quota estimator's calibrated weights independent from these settings.
internal static class ApiPrice
{
    // https://developers.openai.com/api/docs/pricing
    // https://developers.openai.com/api/docs/models/gpt-6.1-sol
    // https://developers.openai.com/api/docs/models/gpt-6.2-astra
    internal const string Template =
@"# Codex 周额度 · 离线 API 参考价
# 请使用 UTF-8 保存，然后点“重载价表”。删除本文件并重载即可恢复内置价格。
# 均按当前表折算，包括历史用量。修改汇率或单价时，请同步更新对应的日期。
# 美元兑人民币。请用英文小数点，不加货币符号或千位分隔符。
usd_cny = 6.7017
rate_date = 2026-12-28
price_date = 2026-12-28

# 模型 = 普通输入, 缓存读取, 缓存写入, 输出, 快速倍数, 极速倍数
# 前四列以美元/百万 Token 计。写入按默认 30 分钟计。倍数为 0 时该速度未定价。
# 同名行覆盖内置价格，新增模型须写完整 ID。缺省模型沿用内置价格。
# 默认单次输入超过 272000 时，输入和缓存价格 ×2、输出价格 ×1.5。
# 若模型规则不同，可在六列后追加三列：长上下文阈值, 长输入倍数, 长输出倍数
# 极速 3 倍为 GPT-6.2 参考日优惠价。官方计划在 2027 年 3 月调价，届时请核实更新。
gpt-6.3-astra = 8, 0.40, 10, 40, 2, 0
gpt-6.2-astra = 8, 0.40, 10, 40, 2, 3
gpt-6.2-sol   = 2, 0.10, 2.50, 10, 2, 3
gpt-6.1-sol   = 2, 0.10, 2.50, 10, 2, 6
gpt-6.1-terra = 1, 0.05, 1.25, 5, 2, 0
gpt-6-luna    = 0.10, 0.01, 0.125, 0.50, 2, 0
";
    internal sealed class Rate
    {
        internal decimal Input, Cached, Write, Output, Fast, Ultra;
        internal int Threshold=272000;
        internal decimal LongInput=2m, LongOutput=1.5m;
    }

    internal sealed class Table
    {
        internal readonly Dictionary<string,Rate> Models =
            new Dictionary<string,Rate>(StringComparer.OrdinalIgnoreCase);
        internal decimal Fx;
        internal string PriceDate, RateDate;
        internal bool Custom;
    }

    static readonly Table Defaults=Parse(Template,null);
    static volatile Table current=Defaults;
    internal static Table Current { get { return current; } }
    internal static decimal YuanPerDollar { get { return current.Fx; } }
    internal static string PriceDate { get { return current.PriceDate; } }
    internal static string RateDate { get { return current.RateDate; } }
    internal static bool Custom { get { return current.Custom; } }
    internal static string LastError { get; private set; }
    internal static string ConfigPath {
        get {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CodexUsageMeter", "prices.txt");
        }
    }

    static decimal Number(string text, decimal minimum, decimal maximum)
    {
        decimal n;
        if(!Decimal.TryParse(text.Trim(),NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out n)
            || n<minimum || n>maximum)throw new FormatException("数值超出范围或格式有误");
        return n;
    }

    static string Date(string text)
    {
        DateTime d;
        if(!DateTime.TryParseExact(text,"yyyy-MM-dd",CultureInfo.InvariantCulture,
            DateTimeStyles.None,out d))throw new FormatException("日期需为 yyyy-MM-dd");
        return text;
    }

    static Rate ReadRate(string value)
    {
        string[] p=value.Split(',');
        if(p.Length!=6&&p.Length!=9)throw new FormatException("每个模型需 6 或 9 列");
        var rate=new Rate{
            Input=Number(p[0],.00000001m,100000m),Cached=Number(p[1],0,100000m),
            Write=Number(p[2],0,100000m),Output=Number(p[3],.00000001m,100000m),
            Fast=Number(p[4],0,100m),Ultra=Number(p[5],0,100m)
        };
        if(rate.Cached>rate.Input)throw new FormatException("读取价超过普通输入价");
        if((rate.Fast>0&&rate.Fast<1)||(rate.Ultra>0&&rate.Ultra<1))
            throw new FormatException("速度倍数应为 0 或至少为 1");
        if(p.Length==9){
            if(!int.TryParse(p[6].Trim(),NumberStyles.None,CultureInfo.InvariantCulture,out rate.Threshold)
                ||rate.Threshold<1)throw new FormatException("阈值应为正整数");
            rate.LongInput=Number(p[7],.01m,100m);
            rate.LongOutput=Number(p[8],.01m,100m);
        }
        return rate;
    }

    static Table Parse(string contents,Table baseline)
    {
        var t=new Table{Custom=baseline!=null};
        if(baseline!=null)foreach(var rate in baseline.Models)t.Models.Add(rate.Key,rate.Value);
        var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int lineNumber=0;
        using(var reader=new StringReader(contents)){
            string line;
            while((line=reader.ReadLine())!=null){
                lineNumber++;
                line=line.Trim();
                if(line.Length==0||line.StartsWith("#",StringComparison.Ordinal))continue;
                try{
                    int equals=line.IndexOf('=');
                    if(equals<1||line.Length>512)throw new FormatException("应为 名称 = 数值");
                    string key=line.Substring(0,equals).Trim().ToLowerInvariant();
                    string value=line.Substring(equals+1).Trim();
                    if(!keys.Add(key))throw new FormatException("重复设置");
                    switch(key){
                        case "usd_cny": t.Fx=Number(value,.01m,100m);break;
                        case "price_date": t.PriceDate=Date(value);break;
                        case "rate_date": t.RateDate=Date(value);break;
                        default:
                            if(!Regex.IsMatch(key,"^[a-z0-9][a-z0-9._-]{0,95}$"))
                                throw new FormatException("模型 ID 有误");
                            t.Models[key]=ReadRate(value);
                            break;
                    }
                }catch(FormatException e){
                    throw new FormatException("第 "+lineNumber+" 行，"+e.Message);
                }
            }
        }
        if(t.Fx<=0||t.PriceDate==null||t.RateDate==null)
            throw new FormatException("需填写汇率、汇率日期和价表日期");
        return t;
    }

    // All-or-nothing updates. A bad save cannot invalidate the live price table.
    internal static bool Reload(){return Reload(ConfigPath);}
    internal static bool Reload(string path)
    {
        try{
            Table next;
            try{
                if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                    throw new FormatException("价表应为普通文件");
                using(var fs=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)){
                    const int limit=64*1024;
                    if(fs.Length>limit)throw new FormatException("价表不能超过 64 KB");
                    using(var sr=new StreamReader(fs,new UTF8Encoding(false,true),false)){
                        next=Parse(sr.ReadToEnd().TrimStart('\uFEFF'),Defaults);
                    }
                }
            }catch(FileNotFoundException){next=Defaults;}
             catch(DirectoryNotFoundException){next=Defaults;}
            current=next;
            LastError="";
            return true;
        }catch(FormatException e){LastError=e.Message;}
         catch(DecoderFallbackException){LastError="请把价表保存为 UTF-8";}
         catch(IOException){LastError="价表读取失败，请关闭写入后重试";}
         catch(UnauthorizedAccessException){LastError="没有读取价表的权限";}
        return false;
    }

    internal static void EnsureTemplate(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        if(!File.Exists(path)){
            using(var fs=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(fs,new UTF8Encoding(true)))writer.Write(Template);
        }
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("价表应为普通文件");
    }
    internal static bool Edit()
    {
        try{
            string path=ConfigPath;
            EnsureTemplate(path);
            var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"notepad.exe"),"\""+path+"\"");
            info.UseShellExecute=false;
            using(Process editor=Process.Start(info)){
                if(editor==null)throw new InvalidOperationException();
            }
            LastError="";
            return true;
        }catch(Exception){LastError="请手动打开本地价表";return false;}
    }

    internal static bool Quote(Table table,UsageRow r,out decimal dollars,out decimal extra,out decimal saved)
    {
        dollars=extra=saved=0;
        Rate rate;
        if(!table.Models.TryGetValue(r.Model??"",out rate))return false;
        decimal tier;
        switch((r.Tier??"").ToLowerInvariant()){
            case "standard":case "default":case "auto":tier=1m;break;
            case "fast":case "priority":tier=rate.Fast;break;
            case "ultrafast":case "ultra_fast":tier=rate.Ultra;break;
            default:return false;
        }
        if(tier==0||r.Input<0||r.Output<0)return false;
        long read=Math.Min(r.Input,Math.Max(0,r.Cached));
        long write=Math.Min(r.Input-read,Math.Max(0,r.CacheWrite));
        bool longer=r.Input>rate.Threshold;
        decimal scale=longer?rate.LongInput:1m;
        decimal standard=(((r.Input-read-write)*rate.Input+read*rate.Cached+write*rate.Write)*scale
            +r.Output*rate.Output*(longer?rate.LongOutput:1m))/1000000m;
        dollars=standard*tier;
        extra=dollars-standard;
        // Compare equal speed and equal token counts. Write premiums may outweigh read savings.
        saved=((rate.Input-rate.Cached)*read+(rate.Input-rate.Write)*write)*scale*tier/1000000m;
        return true;
    }
    internal static decimal? Dollars(UsageRow r)
    {
        decimal dollars,extra,saved;
        if(!Quote(Current,r,out dollars,out extra,out saved))return null;
        return dollars;
    }
    internal static string Label(decimal? cny)
    {
        if(!cny.HasValue)return "估价缺失";
        if(cny.Value>0&&cny.Value<.01m)return "<¥0.01";
        if(cny.Value<0&&cny.Value>-.01m)return "−<¥0.01";
        return "约 ¥"+cny.Value.ToString("N2",CultureInfo.InvariantCulture);
    }
}

internal sealed class CostBreakdown
{
    internal decimal Yuan, FastExtra, CacheSaved;
    internal long MissingTokens, Tokens;
    internal int MissingCount, PricedCount;
    internal static CostBreakdown Sum(IEnumerable<Reading> items)
    {
        var table=ApiPrice.Current;
        var result=new CostBreakdown();
        foreach(var item in items){
            if(item.Tokens<=0)continue;
            result.Tokens+=item.Tokens;
            decimal dollars,extra,saved;
            if(!ApiPrice.Quote(table,item.Row,out dollars,out extra,out saved)){
                result.MissingCount++;
                result.MissingTokens+=item.Tokens;
                continue;
            }
            result.PricedCount++;
            result.Yuan+=dollars;
            result.FastExtra+=extra;
            result.CacheSaved+=saved;
        }
        result.Yuan*=table.Fx;
        result.FastExtra*=table.Fx;
        result.CacheSaved*=table.Fx;
        return result;
    }
}
