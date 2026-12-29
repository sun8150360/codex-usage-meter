using System;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.Drawing;
using System.Drawing.Imaging;

public class LiveTest {
 const BindingFlags A=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance;
 static Form form;static Type t;static string file;
 static object Get(object target,string k){return target.GetType().GetField(k,A).GetValue(target);}
 static object RunValue(string name,params object[] data){return t.GetMethod(name,A).Invoke(form,data);}
 static void Run(string name,params object[] data){t.GetMethod(name,A).Invoke(form,data);}
 static string Usage(int pct,int count){
   var stamp=DateTime.UtcNow.ToString("o");
   var reset=DateTimeOffset.UtcNow.ToUnixTimeSeconds()+32400;
   return "{\"timestamp\":\""+stamp+"\",\"type\":\"event_msg\",\"payload\":{\"type\":\"token_count\",\"info\":{\"total_token_usage\":{\"input_tokens\":"+count+",\"output_tokens\":1},\"last_token_usage\":{\"input_tokens\":25,\"output_tokens\":1}},\"rate_limits\":{\"limit_id\":\"codex\",\"primary\":{\"window_minutes\":10080,\"used_percent\":"+pct+",\"resets_at\":"+reset+"}}}}\n";
 }
 static void Assert(bool ok,string msg){if(!ok)throw new Exception(msg);Console.WriteLine("PASS "+msg);}
 static double Percent(){return (double)Get(Get(form,"m"),"Used");}
 static string CurrentSpeed(){
    object group=((System.Collections.IList)Get(form,"groups"))[0];
    return (string)RunValue("SpeedLabel",group);
 }
 static void PaintTest(){
    using(var bitmap=new Bitmap(form.ClientSize.Width,form.ClientSize.Height))
    using(var gr=Graphics.FromImage(bitmap))Run("PaintPanel",gr);
 }
 static void ClickAt(int x,int y){
    float scale=(float)Get(form,"factor");
    Run("OnMouseClick",new MouseEventArgs(MouseButtons.Left,1,(int)(x*scale),(int)(y*scale),0));
 }
 [STAThread]public static void Main(){
    Application.EnableVisualStyles();
    Application.SetCompatibleTextRenderingDefault(false);
    string root=Path.GetFullPath("smoke_data");
    Directory.CreateDirectory(Path.Combine(root,"sessions"));
    file=Path.Combine(root,"sessions","test.jsonl");
    File.WriteAllText(file,"{\"timestamp\":\""+DateTime.UtcNow.ToString("o")+"\",\"type\":\"turn_context\",\"payload\":{\"service_tier\":\"default\",\"model\":\"gpt-6.3-astra\",\"turn_id\":\"turn\"}}\n"+Usage(5,25)+Usage(6,125)+Usage(7,225)+Usage(8,325)+Usage(9,425));
    var lib=Assembly.LoadFrom("CodexMeter.exe");t=lib.GetType("Dashboard");
    form=(Form)Activator.CreateInstance(t,A,null,new object[]{root,false},null);
    Assert(!form.Visible,"test instance stays offscreen");
    var timer=(Timer)Get(form,"timer");
    Assert(timer.Interval==1500,"refresh interval");
    var t2=new Timer{Interval=150};
    int phase=0,ticks=0;
    Exception error=null;
    t2.Tick+=delegate{
      try{
       if(++ticks>65)throw new Exception("update timeout");
       if(phase==0){Run("Fetch");timer.Start();phase++;return;}
       if(Get(form,"m")==null)return;
       if(phase==1){
        Assert(Percent()==9,"91 percent initial value");
        Assert(CurrentSpeed()=="当前：标准","standard speed from turn context");
        Run("StartMark");File.AppendAllText(file,Usage(9,445));phase++;return;
       }
       if(phase==2&&form.Text.Contains("90.8000%")){
         Assert(Percent()==9,"same official value, decimal update");
         File.AppendAllText(file,Usage(10,525));phase++;return;
       }
       if(phase==3&&Percent()==10){
         Assert(form.Text.Contains("90.0000%"),"timer updates title and reading");
         Assert((double)Get(Get(form,"d"),"Value")>0,"marked interval received data");
         Assert((int)RunValue("FontPx",46)<(int)RunValue("Px",46f),"main percentage smaller");
         foreach(int fs in new[]{13,14,15,16,17,19,20,21,23,25,36,41,46}){
             int size=(int)RunValue("FontPx",fs);
             int prev=(int)RunValue("Px",(float)fs);
             if(size>=prev||size<prev*0.8)throw new Exception("font regression "+fs);
         }
         Console.WriteLine("PASS all label, button, chart and numeric sizes smaller");
         t.GetField("compare",A).SetValue(form,true);
         using(var canvas=new Bitmap(form.ClientSize.Width,form.ClientSize.Height))
         using(var gr=Graphics.FromImage(canvas))Run("PaintPanel",gr);
         Assert((bool)Get(form,"compare"),"comparison page render");
         Run("OnKeyDown",new KeyEventArgs(Keys.Escape));
         Assert(!(bool)Get(form,"compare"),"return from comparison");
         var full=form.ClientSize;
         Run("Toggle");Assert(form.ClientSize.Width<full.Width,"compact view");
         Run("Toggle");Assert(form.ClientSize==full,"restore size");
         Assert(form.FormBorderStyle==FormBorderStyle.Sizable&&form.MaximizeBox,"resizable border + maximize");
         form.ClientSize=new Size(760,850);
         var saved=form.ClientSize;
         Run("Toggle");Run("Toggle");Assert(form.ClientSize==saved,"resized window preserved after compact mode");
         foreach(Size s in new[]{new Size(490,558),new Size(606,733),new Size(1000,900)}){
           form.ClientSize=s;
           using(var canvas=new Bitmap(form.ClientSize.Width,form.ClientSize.Height))
           using(var gr=Graphics.FromImage(canvas))Run("PaintPanel",gr);
           Assert((int)Get(form,"PageSize")>0 && (int)Get(form,"W")>=488,"layout "+s.ToString());
         }
         var original=((System.Collections.IList)Get(form,"groups"))[0];
         foreach(int minutes in new[]{5,30,60,0,-1}){
           Run("Window",minutes);
           var rows=(System.Collections.IList)Get(form,"groups");
           Assert(rows.Count==1 && Get(rows[0],"Recent").Equals(Get(original,"Recent")) &&
              Get(rows[0],"Total").Equals(Get(original,"Total")) &&
              (long)Get(original,"Total")>=(long)Get(Get(form,"d"),"Tokens"),
              "list independent of chart window "+minutes);
         }
         Assert(Get(form,"marked")==null,"exit manual measurement");
         File.AppendAllText(file,"{\"timestamp\":\""+DateTime.UtcNow.ToString("o")+"\",\"type\":\"event_msg\",\"payload\":{\"type\":\"thread_settings_applied\",\"thread_settings\":{\"service_tier\":\"priority\"}}}\n");
         phase++;return;
       }
       if(phase==4&&CurrentSpeed()=="当前：快速"){
         Assert(form.Text.Contains("90.0000%"),"speed updates without new usage or changed balance");
         form.ClientSize=new Size(490,558);
         PaintTest();ClickAt(59,(int)Get(form,"taskY")+52);PaintTest();
         Assert(Get(form,"selected")!=null,"open narrow detail from conversation");
         ClickAt((int)Get(form,"W")-60,286);PaintTest();
         Assert((bool)Get(form,"fastOnly"),"fast filter click and empty result");
         ClickAt(47,76);PaintTest();
         Assert(Get(form,"selected")==null,"back from history");
         t.GetField("turns",A).SetValue(form,true);Run("Rebuild");
         Assert(CurrentSpeed()=="本轮：标准","past turn retains its actual speed");
         Run("Window",30);PaintTest();
         Assert((string)RunValue("TimeLeft")!="待估算","selected-range duration visible");
         Run("Navigate",2);PaintTest();
         foreach(int idx in new[]{0,1,2,3}){
             Run("SelectPeriod",idx);PaintTest();
             Assert(((System.Collections.IList)Get(form,"rankings")).Count==1,"price breakdown for period "+idx);
         }
         ClickAt(50,323);PaintTest();
         Assert(Get(form,"selected")!=null,"ranking opens full conversation");
         ClickAt(50,76);PaintTest();
         Assert((int)Get(form,"insight")==2,"return to filtered costs");
         Run("Navigate",3);PaintTest();
         Assert((int)Get(form,"insight")==3,"coverage and cache status");
         Run("Navigate",0);
         File.WriteAllText(file,"{\"timestamp\":\""+DateTime.UtcNow.ToString("o")+"\",\"type\":\"turn_context\",\"payload\":{\"service_tier\":\"default\",\"model\":\"gpt-6.3-astra\",\"turn_id\":\"local\"}}\n"+Usage(9,70).Replace("10080","300"));
         phase++;return;
       }
       if(phase==5&&Percent()<0){
         PaintTest();
         Assert(Get(form,"d")!=null&&((System.Collections.IList)Get(form,"groups")).Count==1,"no weekly snapshot preserves local conversation");
         Run("Window",0);PaintTest();
         Assert((string)RunValue("RangeName")=="近 7 天","rolling week fallback");
         Run("Navigate",2);PaintTest();
         Assert((decimal)Get(Get(form,"bill"),"Yuan")>0m,"local-only costs without quota");
         Console.WriteLine("Tested release binary. Elapsed approx. "+ticks*150+" ms");
         phase++;Application.ExitThread();
       }
      }catch(Exception ex){error=ex;Application.ExitThread();}
    };
    t2.Start();Application.Run();t2.Dispose();form.Dispose();
    if(error!=null)throw error;
 }
}
