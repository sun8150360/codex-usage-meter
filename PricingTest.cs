using System;
using System.IO;
using System.Globalization;
using System.Text;

internal static class PricingTest
{
    static int count;
    static void Is(bool pass,string message)
    {
        if(!pass)throw new Exception("FAIL "+message);
        count++;
        Console.WriteLine("PASS "+message);
    }
    static Reading Event(string model,string tier,long input,long cached,long writes,long output)
    {
        return new Reading{Row=new UsageRow{Model=model,Tier=tier,Input=input,Cached=cached,CacheWrite=writes,Output=output}};
    }
    static void Main()
    {
        CultureInfo.CurrentCulture=CultureInfo.GetCultureInfo("de-DE");
        string dir=Path.Combine(Environment.CurrentDirectory,"pricing_inputs",Guid.NewGuid().ToString("N"));
        string path=Path.Combine(dir,"prices.txt");
        Is(ApiPrice.Reload(path)&&!ApiPrice.Custom&&ApiPrice.YuanPerDollar==6.7017m,"clean install uses offline rates");
        Is(ApiPrice.PriceDate=="2026-12-28"&&ApiPrice.RateDate=="2026-12-28","price and exchange dates");
        var fast=Event("gpt-6.3-astra","priority",200000,100000,20000,1000);
        var old=Event("gpt-6.1-sol","default",20000,10000,0,1000);
        var unknown=Event("unpriced","default",30000,0,0,100);
        Is(ApiPrice.Dollars(fast.Row)==1.84m,"fast fee includes write premium");
        Is(ApiPrice.Dollars(old.Row)==.031m,"historical Sol model");
        var mixed=CostBreakdown.Sum(new[]{fast,old,unknown});
        Is(mixed.Tokens==252100&&mixed.MissingTokens==30100&&mixed.PricedCount==2&&mixed.MissingCount==1,"partial coverage");
        Is(mixed.Yuan==1.871m*6.7017m,"partial unrounded total");
        Is(mixed.FastExtra==.92m*6.7017m,"compare same workload at standard speed");
        Is(mixed.CacheSaved==1.459m*6.7017m,"net savings include write premium and speed");
        var writes=Event("gpt-6.3-astra","default",100000,0,100000,0);
        Is(CostBreakdown.Sum(new[]{writes}).CacheSaved==-.2m*6.7017m,"write-only premium may exceed savings");
        var longer=Event("gpt-6.1-sol","ultra_fast",300000,200000,0,10000);
        Is(ApiPrice.Dollars(longer.Row)==3.54m,"ultrafast long input and output");
        Is(!ApiPrice.Dollars(Event("gpt-6.3-astra","ultrafast",500,0,0,0).Row).HasValue,"unsupported speed unpriced");
        Is(!ApiPrice.Dollars(Event("gpt-6.3-astra",null,500,0,0,0).Row).HasValue,"missing speed unpriced");
        Is(CostBreakdown.Sum(new[]{unknown}).PricedCount==0,"wholly unknown estimate");
        ApiPrice.EnsureTemplate(path);
        Is(ApiPrice.Reload(path)&&ApiPrice.Custom&&ApiPrice.Dollars(old.Row)==.031m,"UTF-8 template roundtrip");
        const string header="usd_cny=7.1\nprice_date=2026-12-29\nrate_date=2026-12-28\n";
        const string rates=header+"GPT-6.1-SOL=1,0.2,1.25,5,2,0\nunpriced=2,0.2,2.5,10,3,0,20000,1,1\n";
        File.WriteAllText(path,rates);
        ApiPrice.EnsureTemplate(path);
        Is(File.ReadAllText(path)==rates,"editing never overwrites existing settings");
        Is(ApiPrice.Reload(path)&&ApiPrice.Custom&&ApiPrice.PriceDate=="2026-12-29"&&ApiPrice.YuanPerDollar==7.1m,"load references atomically");
        Is(ApiPrice.Dollars(old.Row)==.017m&&ApiPrice.Dollars(fast.Row)==1.84m,"override selected models only");
        Is(ApiPrice.Dollars(unknown.Row)==.061m,"custom model with optional long multipliers");
        Is(CostBreakdown.Sum(new[]{unknown,old}).Yuan==.078m*7.1m,"update currency without locale dependence");
        foreach(string invalid in new[]{"","usd_cny=7.2",rates+"USD_CNY=7.3",rates.Replace("7.1","0"),
            rates.Replace("7.1","100000"),rates.Replace("12-29","13-29"),rates.Replace("0.2","3.5"),
            rates.Replace("1.25","-5"),rates.Replace("20000","3.8"),rates.Replace("=1,","=abc,"),new String('x',66000)}){
            File.WriteAllText(path,invalid);
            Is(!ApiPrice.Reload(path)&&!String.IsNullOrEmpty(ApiPrice.LastError)&&ApiPrice.YuanPerDollar==7.1m
                &&ApiPrice.Dollars(old.Row)==.017m,"reject invalid update and preserve working price table");
        }
        File.WriteAllBytes(path,new byte[]{0xff,0xff});
        Is(!ApiPrice.Reload(path)&&ApiPrice.YuanPerDollar==7.1m,"invalid encoding leaves current rates intact");
        File.Delete(path);
        Directory.Delete(dir);
        Is(ApiPrice.Reload(path)&&!ApiPrice.Custom&&ApiPrice.LastError==""&&ApiPrice.YuanPerDollar==6.7017m,"restore defaults after removal");
        Console.WriteLine("Pricing checks: "+count);
    }
}
