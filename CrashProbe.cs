// C# 5. Final corroboration only. No raw Windows event text is returned.
using System;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.Linq;

public static class CrashProbe {
    // Capture the UTC start before the first launch. Counters are process-image scoped,
    // not PID scoped; run on an isolated host and compare to PID exit records.
    public static string Events(DateTime utcStart){
        return Log("System",new[]{243,2004,4101},utcStart.ToUniversalTime())+" "+
               Log("Application",new[]{1000,1002},utcStart.ToUniversalTime());
    }

    static string Log(string log,int[] ids,DateTime utcStart){
        int desktop=0,pressure=0,display=0,skips=0;
        var started=Stopwatch.StartNew();
        int[] errors=new int[3],hangs=new int[3];
        bool complete=false;
        try{
            string from=utcStart.ToString("yyyy-MM-ddTHH:mm:ss.fffZ",CultureInfo.InvariantCulture);
            string filter="*[System[("+string.Join(" or ",ids.Select(id=>"EventID="+id))+") and TimeCreated[@SystemTime >= '"+from+"']]]";
            var query=new EventLogQuery(log,PathType.LogName,filter){ReverseDirection=true};
            using(var reader=new EventLogReader(query)){
                for(int n=0;n<1000 && started.ElapsedMilliseconds<2500;n++){
                    using(EventRecord item=reader.ReadEvent()){
                        if(item==null){complete=true;break;}
                        if(!item.TimeCreated.HasValue||item.TimeCreated.Value.ToUniversalTime()<utcStart)continue;
                        var name=item.ProviderName??"";
                        if(log=="System"){
                            if(item.Id==243 && name.IndexOf("Win32k",StringComparison.OrdinalIgnoreCase)>=0)desktop++;
                            if(item.Id==2004 && name.IndexOf("Resource-Exhaustion-Detector",StringComparison.OrdinalIgnoreCase)>=0)pressure++;
                            if(item.Id==4101 && name.Equals("Display",StringComparison.OrdinalIgnoreCase))display++;
                            continue;
                        }
                        bool fault=item.Id==1000 && name.Equals("Application Error",StringComparison.OrdinalIgnoreCase);
                        bool hang=item.Id==1002 && name.Equals("Application Hang",StringComparison.OrdinalIgnoreCase);
                        if(!fault && !hang)continue;
                        var props=item.Properties;
                        if(props.Count<1 || props[0].Value==null){skips++;continue;}
                        var app=props[0].Value as string;
                        if(string.IsNullOrEmpty(app)){skips++;continue;}
                        int index=Array.FindIndex(new[]{"terminal.exe","terminal64.exe","MTManager.exe"},x=>x.Equals(app,StringComparison.OrdinalIgnoreCase));
                        if(index>=0)(fault?errors:hangs)[index]++;
                    }
                }
            }
        }catch(Exception e){return log+"=unavailable-"+e.GetType().Name;}
        string status=log+"="+(complete?"read":"partial");
        if(log=="System")return status+" Win32k243="+desktop+" RAM2004="+pressure+" Display4101="+display;
        return status+" Event1000_MT4_MT5_MF="+string.Join("/",errors)+" Event1002_MT4_MT5_MF="+string.Join("/",hangs)+" unknown="+skips;
    }
}
