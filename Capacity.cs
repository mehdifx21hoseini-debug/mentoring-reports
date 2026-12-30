using System;
using System.IO;
using System.Windows.Forms;
using System.Reflection;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MTManager;

static class Capacity {
 static readonly object gate=new object();
 static readonly BindingFlags fields=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public;
 static readonly Stopwatch sw=new Stopwatch();
 static DateTime start;
 static string root;
 static bool done;
 static Stopwatch elapsed=Stopwatch.StartNew();
 static long pending=-1,worst=0;static int late=0;
 static readonly List<long> pings=new List<long>();
 static int failures;
 static void Note(string label,string data){
    lock(gate){
      string entry="::notice title="+label+"::"+data;
      if(label=="Sample"||label=="Prepared"||label=="Nonresponsive"){
        File.AppendAllText(label+".txt",entry+Environment.NewLine);
        Console.WriteLine(label+" "+data);
      }else Console.WriteLine(entry);
      Console.Out.Flush();
    }
 }
 static int Count(IEnumerable<KeyValuePair<string,int>> names,int k){return names.Count(p=>p.Key.StartsWith("MT"+k+"-"));}
 static Dictionary<string,Instance> copies;
 static Dictionary<string,int> requested=new Dictionary<string,int>();
 static Dictionary<string,int> created=new Dictionary<string,int>();
 static HashSet<string> isolated=new HashSet<string>();
 static Dictionary<string,string> errors=new Dictionary<string,string>();
 static Dictionary<string,Process> starts=new Dictionary<string,Process>();
 static Form main;
 static int result=2;
 static void Watch(){
   try{Run();result=0;}catch(Exception ex){Note("Monitor",ex.GetBaseException().GetType().Name);}
   finally{Volatile.Write(ref done,true);}
 }
 static void Run(){
    long lastTime=-1;var previous=0L;
    int peakAlive=0,peakWindows=0,peakReply=0,final4=0,final5=0,free=int.MaxValue,peakUser=0,peakGdi=0,peakCommit=0,peakCpu=0,peakResponse4=0,peakResponse5=0;
    string atPeak="",stop="observation";long at88=-1,all=-1,stable=-1,best=0;
    int counter=0,slow=0; var seen=new HashSet<string>();var seenWindow=new HashSet<string>();
    var lastState=new Dictionary<string,string>();
    var available=new Dictionary<string,int>();
    while(true){
      long t=sw.ElapsedMilliseconds;
      if(t-previous>9000)Note("Probe gap","ms="+(t-previous));previous=t;
      int count,reps,attempted,box,errs;
      Dictionary<string,Process> owners;
      lock(gate){
        count=created.Count;attempted=requested.Count;reps=requested.Values.Sum();box=isolated.Count;errs=errors.Count;
        owners=new Dictionary<string,Process>(starts);
      }
      var map=new Dictionary<string,int>(StringComparer.OrdinalIgnoreCase);
      var dups=0;
      foreach(var s in new[]{"terminal","terminal64"})foreach(var p in Process.GetProcessesByName(s)){
        using(p)try{
            var path=p.MainModule.FileName;
            Instance c;
            if(!copies.TryGetValue(path,out c))continue;
            if(!p.HasExited){if(map.ContainsKey(c.Name))dups++;else map.Add(c.Name,p.Id);}
        }catch{}
      }
      foreach(var kv in owners){
        if(!map.ContainsKey(kv.Key))try{if(!kv.Value.HasExited)map[kv.Key]=kv.Value.Id;}catch{}
      }
      BlankSetup.Clear(map.Values);var snap=BatchProbe.Scan(map.Values,2500);
      var ok=map.Where(x=>snap.ByPid[x.Value].Main).ToList();
      var yes=map.Where(x=>snap.ByPid[x.Value].Replied).ToList();
      var alt=ok.Count(x=>snap.ByPid[x.Value].Desktop>0);
      int a=Count(ok,4),b=Count(ok,5);
      foreach(var x in map){seen.Add(x.Key);lastState[x.Key]=snap.ByPid[x.Value].State;}
      foreach(var x in ok)seenWindow.Add(x.Key);
      peakAlive=Math.Max(peakAlive,map.Count);
      if(peakWindows<ok.Count){peakWindows=ok.Count;atPeak="mt4="+a+" mt5="+b+" atMs="+t;}
      if(peakReply<yes.Count){peakReply=yes.Count;peakResponse4=Count(yes,4);peakResponse5=Count(yes,5);}
      if(yes.Count>=88){
        if(at88<0)at88=t;if(stable<0)stable=t;best=Math.Max(best,t-stable);
      }else stable=-1;
      final4=a;final5=b;
      peakGdi=Math.Max(snap.Gdi,peakGdi);peakUser=Math.Max(snap.User,peakUser);
      peakCpu=Math.Max(snap.CpuPct,peakCpu);peakCommit=Math.Max(snap.CommitPct,peakCommit);
      if(snap.FreeMiB>=0)free=Math.Min(snap.FreeMiB,free);
      long ping=Interlocked.Read(ref pending);
      if(ping<0){
        Interlocked.Exchange(ref pending,sw.ElapsedMilliseconds);
        try{main.BeginInvoke(new Action(delegate(){
          long delay=sw.ElapsedMilliseconds-Interlocked.Read(ref pending);
          lock(gate){pings.Add(delay);worst=Math.Max(worst,delay);if(delay>1000)late++;}
          Interlocked.Exchange(ref pending,-1);
        }));}catch{Interlocked.Exchange(ref pending,-1);}
      }
      long wait=ping<0?0:sw.ElapsedMilliseconds-ping;
      var perf="timeMs="+t+" attempted="+attempted+" calls="+reps+" created="+count+" failures="+errs+" isolated="+box+" running4/5="+Count(map,4)+"/"+Count(map,5)+" windows4/5="+a+"/"+b+" replied4/5="+Count(yes,4)+"/"+Count(yes,5)+" otherDesktop="+alt+" dup="+dups+" missingDesk="+snap.MissedDesktops+" freeMiB="+snap.FreeMiB+" commitPct="+snap.CommitPct+" USER="+snap.User+" GDI="+snap.Gdi+" cpuPct="+snap.CpuPct+" pendingUI="+wait+" probeMs="+snap.Ms+BlankSetup.Stats;
      if(t>=lastTime+14500 || counter++==0){Note("Sample",perf);lastTime=t;}
      if(attempted>=100 && all<0)all=t;
      if(all>=0 && t-all>=85000){Note("Final",perf);available=map;break;}
      if(t>600000 || (t>60000 && attempted==0) || wait>45000 || (snap.FreeMiB>=0 && snap.FreeMiB<180 && snap.CommitPct>=98)){
        Note("Final",perf);available=map;stop=wait>45000?"ui-timeout":(t>600000?"time-budget":(attempted==0?"launch-not-dispatched":"critical-memory"));break;
      }
      if(t>45000 && (snap.User>=64800||snap.Gdi>=64800)){slow++;if(slow>2){Note("Final",perf);available=map;stop="critical-session-objects";break;}}else slow=0;
      Thread.Sleep((int)Math.Max(200,1950-snap.Ms));
    }
    Note("Capacity","requested=50+50 peakRunning="+peakAlive+" peakWindows="+peakWindows+" "+atPeak+" peakReplies="+peakReply+" split="+peakResponse4+"/"+peakResponse5+" first88RepliesMs="+at88+" best88SampleSpanMs="+best+" lastWindows="+final4+"/"+final5+" uniqueWindows="+seenWindow.Count+" end="+stop+BlankSetup.Stats);
    lock(gate){
       Note("Environment","peakCpuPct="+peakCpu+" freeMinMiB="+free+" peakCommitPct="+peakCommit+" peakUSER="+peakUser+" peakGDI="+peakGdi+" managerPingN="+pings.Count+" p95Ms="+(pings.Count<1?-1:pings.OrderBy(x=>x).ElementAt((pings.Count-1)*95/100))+" maxMs="+worst+" gt1s="+late+" appErrors="+failures+" restarts="+(requested.Values.Sum()-requested.Count)+" login=not-tested EA=not-tested live=not-tested");
    }
    var reasons=new List<string>();
    foreach(Instance c in copies.Values.OrderBy(x=>x.Name)){
       if(available.ContainsKey(c.Name) && lastState[c.Name]=="reply")continue;
       string issue="not-requested";
       lock(gate){
        if(requested.ContainsKey(c.Name))issue="no-return";
        if(errors.ContainsKey(c.Name))issue=errors[c.Name];
        if(available.ContainsKey(c.Name))issue=lastState[c.Name];
        else if(created.ContainsKey(c.Name)){
          issue="exited";
          try{issue+="-"+starts[c.Name].ExitCode;}catch{}
          try{issue+=":"+EarlyClose.Of(c,null,start.ToLocalTime()).Kind;}catch{}
        }
       }
       reasons.Add(c.Name+"="+issue);
    }
    for(int i=0;i<reasons.Count;i+=12)Note("Nonresponsive",String.Join(" ",reasons.Skip(i).Take(12)));
    Note("Events",CrashProbe.Events(start));
 }
 [STAThread] static int Main(string[] args){
  try{
    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
    Application.ThreadException+=(s,e)=>{Interlocked.Increment(ref failures);if(failures<3)Note("Error",e.Exception.GetBaseException().GetType().Name);};
    Application.EnableVisualStyles();
    root=Path.Combine(args[0],"Batch");
    AppPaths.DataDirOverride=Path.Combine(args[0],"CapacityProfile");Directory.CreateDirectory(AppPaths.DataDirOverride);
    Lang.En=true;
    typeof(Account).Assembly.GetType("MTManager.Theme").GetMethod("Init",BindingFlags.Static|BindingFlags.Public).Invoke(null,null);
    var settings=new Settings{BaseDir=root,AutoStart=false,Minimized=true,DelaySeconds=1};
    var accounts=new AccountStore();
    if(Directory.Exists(root))throw new IOException("Folder not clean");
    Directory.CreateDirectory(root);
    for(int i=1;i<=50;i++)foreach(var v in new[]{4,5}){
      string n="MT"+v+"-"+i.ToString("00");
      var copy=new Instance{Name=n,Kind=v==4?Kind.MT4:Kind.MT5,Dir=Path.Combine(root,n)};
      StudentDirectory.Prepare(settings,Environment.GetEnvironmentVariable("MF_BASE"+v),copy,
         delegate{return new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace<1400L*1048576;},true);
      if(i%10==0 && v==5)Note("Prepared","n="+(2*i)+" atMs="+elapsed.ElapsedMilliseconds+" freeDiskMiB="+new DriveInfo(Path.GetPathRoot(root)).AvailableFreeSpace/1048576);
    }
    var type=typeof(Account).Assembly.GetType("MTManager.MainForm");
    main=(Form)Activator.CreateInstance(type,new object[]{settings,accounts});
    main.Show();
    for(int i=0;i<60;i++){Application.DoEvents();Thread.Sleep(30);}
    var targets=((List<Instance>)type.GetField("copies",fields).GetValue(main)).OrderBy(x=>x.Name.Substring(4)).ThenBy(x=>x.Name).ToList();
    if(targets.Count!=100 || targets.Any(c=>accounts.Get(c.Name)!=null))throw new InvalidOperationException("Unexpected inventory");
    copies=targets.ToDictionary(c=>c.Exe,c=>c,StringComparer.OrdinalIgnoreCase);
    Note("Manager","version="+type.Assembly.GetName().Version+" copies="+targets.Count+" isolation="+SandboxLaunch.IsEnabled(settings)+" delay="+settings.DelaySeconds+" energy="+settings.LowPriority+" normalRights="+settings.NormalTerminalRights+" authorized_accounts=none");
    var launch=type.GetField("startTerminal",fields);
    var orig=(Func<Instance,StartResult>)launch.GetValue(main);
    Func<Instance,StartResult> measured=delegate(Instance c){
       lock(gate){if(!requested.ContainsKey(c.Name))requested[c.Name]=0;requested[c.Name]++;}
       try{
         var x=orig(c);
         lock(gate){if(x.Process!=null){created[c.Name]=x.Process.Id;starts[c.Name]=x.Process;}if(x.Sandboxed)isolated.Add(c.Name);}
         return x;
       }catch(Exception e){lock(gate){errors[c.Name]=e.GetBaseException().GetType().Name;}throw;}
    };
    launch.SetValue(main,measured);
    start=DateTime.UtcNow;sw.Start();
    var worker=new Thread(Watch){IsBackground=true};worker.Start();
    type.GetMethod("RequestManualLaunch",fields).Invoke(main,new object[]{targets,true});
    while(!Volatile.Read(ref done)){Application.DoEvents();Thread.Sleep(8);}
    worker.Join();Environment.Exit(result);return result;
  }catch(Exception e){var cause=e.GetBaseException();Note("Exception",cause.GetType().Name+" @ "+cause.TargetSite.Name);return 3;}
 }
}

// Optional second measurement: dismiss blank first-run prompts only inside
// the disposable test where no accounts exist. No text is entered or saved.
static class BlankSetup {
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetWindowText(IntPtr hwnd,System.Text.StringBuilder buf,int n);
    [System.Runtime.InteropServices.DllImport("user32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int GetClassName(IntPtr hwnd,System.Text.StringBuilder buf,int n);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd,uint msg,IntPtr wp,IntPtr lp);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool EnumWindows(Visit cb,IntPtr data);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd,out int pid);
    [System.Runtime.InteropServices.DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    delegate bool Visit(IntPtr hwnd,IntPtr data);
    static readonly HashSet<string> Titles=new HashSet<string>(new[]{"Open an Account","Login","Authorization","Login to Trade Account"},StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<int> requested=new HashSet<int>();
    static int messages;
    internal static string Stats {get{return " cancelRequests="+messages+" uniqueTargets="+requested.Count;}}
    internal static void Clear(IEnumerable<int> pids){
        if(Environment.GetEnvironmentVariable("RUNNER_ENVIRONMENT")!="github-hosted")return;
        var ids=new HashSet<int>(pids);
        var b=new System.Text.StringBuilder(128);
        EnumWindows(delegate(IntPtr h,IntPtr ignore){
           int pid; GetWindowThreadProcessId(h,out pid);
           if(!ids.Contains(pid)||!IsWindowVisible(h))return true;
           if(GetClassName(h,b,b.Capacity)==0||b.ToString()!="#32770")return true;
           if(GetWindowText(h,b,b.Capacity)>0 && Titles.Contains(b.ToString()) && PostMessage(h,0x111,new IntPtr(2),IntPtr.Zero)){
                messages++;requested.Add(pid);
           }
           return true;
        },IntPtr.Zero);
    }
}
