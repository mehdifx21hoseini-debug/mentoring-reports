// C# 5 / .NET Framework 4.5+. Run in the launcher's Windows session.
// Never reads titles, command lines or account files. Never controls a terminal.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

public static class BatchProbe {
    public sealed class Reading {
        public int Kind, Desktop=-1, LatencyMs=-1;
        public IntPtr Window;
        public string State="no-main";
        public bool Main {get{return Window!=IntPtr.Zero;}}
        public bool Replied {get{return State=="reply";}}
    }
    public sealed class Result {
        public readonly Dictionary<int,Reading> ByPid=new Dictionary<int,Reading>();
        public int Ms, MissedDesktops, User=-1, Gdi=-1, FreeMiB=-1, CommitPct=-1, CpuPct=-1;
    }
    delegate bool Each(IntPtr h,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(Each cb,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr d,Each cb,IntPtr data);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,SetLastError=true)] static extern IntPtr OpenDesktop(string name,uint flags,bool inherit,uint access);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr d);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h,out int pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h,StringBuilder name,int cap);
    [DllImport("user32.dll",SetLastError=true,CharSet=CharSet.Unicode)] static extern IntPtr SendMessageTimeout(IntPtr w,uint msg,IntPtr wp,IntPtr lp,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr h,uint what);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    [StructLayout(LayoutKind.Sequential)] struct Perf {
        public uint Size;
        public UIntPtr Committed,Limit,Peak,Total,Free,Cache,Kernel,Paged,NonPaged,Page;
        public uint Handles,Processes,Threads;
    }
    [DllImport("psapi.dll")] static extern bool GetPerformanceInfo(out Perf p,uint n);
    static long priorIdle,priorTotal;
    static int rotate;
    static readonly object gate=new object();

    static void Counters(Result r){
        r.User=(int)GetGuiResources(new IntPtr(-2),1);
        r.Gdi=(int)GetGuiResources(new IntPtr(-2),0);
        if(r.User==0)r.User=-1;
        if(r.Gdi==0)r.Gdi=-1;
        Perf p;
        if(GetPerformanceInfo(out p,(uint)Marshal.SizeOf(typeof(Perf)))){
            r.FreeMiB=(int)((p.Free.ToUInt64()*p.Page.ToUInt64())>>20);
            if(p.Limit.ToUInt64()!=0)r.CommitPct=(int)Math.Round(100.0*p.Committed.ToUInt64()/p.Limit.ToUInt64());
        }
        lock(gate){
            long idle,kernel,user;
            if(GetSystemTimes(out idle,out kernel,out user)){
                long sum=kernel+user;
                if(priorTotal>0 && sum>priorTotal && idle>=priorIdle)
                    r.CpuPct=(int)Math.Min(100.0,Math.Max(0.0,Math.Round(100.0*(1.0-(idle-priorIdle)/(double)(sum-priorTotal)))));
                priorIdle=idle; priorTotal=sum;
            }
        }
    }

    static int KindOf(string cls){
        const string prefix="MetaQuotes::MetaTrader::";
        bool box=cls.StartsWith("Sandbox:",StringComparison.OrdinalIgnoreCase);
        if(cls.Equals(prefix+"4.00",StringComparison.OrdinalIgnoreCase) || (box && cls.EndsWith(":"+prefix+"4.00",StringComparison.OrdinalIgnoreCase)))return 4;
        if(cls.Equals(prefix+"5.00",StringComparison.OrdinalIgnoreCase) || (box && cls.EndsWith(":"+prefix+"5.00",StringComparison.OrdinalIgnoreCase)))return 5;
        return 0;
    }
    static void ReadWindows(Result result,int desk){
        var name=new StringBuilder(240);
        Each visit=delegate(IntPtr h,IntPtr unused){
            int pid;Reading row;
            if(GetWindowThreadProcessId(h,out pid)==0 || !result.ByPid.TryGetValue(pid,out row))return true;
            name.Length=0;
            if(GetClassName(h,name,name.Capacity)==0)return true;
            int kind=KindOf(name.ToString());
            if(kind==0 || row.Window==h || row.State=="multiple-main")return true;
            if(row.Main){
                row.Kind=0; row.Desktop=-1; row.Window=IntPtr.Zero; row.State="multiple-main";
                return true;
            }
            row.Kind=kind; row.Desktop=desk; row.Window=h; row.State="not-probed"; return true;
        };
        if(desk==0){
            if(!EnumWindows(visit,IntPtr.Zero))result.MissedDesktops++;
            return;
        }
        IntPtr d=OpenDesktop("MetaFactoryReports_"+desk,0,false,0x41);
        if(d==IntPtr.Zero){
            if(Marshal.GetLastWin32Error()!=2)result.MissedDesktops++;
            return;
        }
        try{if(!EnumDesktopWindows(d,visit,IntPtr.Zero))result.MissedDesktops++;}
        finally{CloseDesktop(d);}
    }
    static bool Owner(IntPtr h,int target){
        int actual;return GetWindowThreadProcessId(h,out actual)!=0 && actual==target;
    }
    public static bool Ping(IntPtr h,int pid,int timeoutMs){
        if(h==IntPtr.Zero || !Owner(h,pid))return false;
        IntPtr unused;
        return SendMessageTimeout(h,0,IntPtr.Zero,IntPtr.Zero,35,(uint)Math.Max(1,Math.Min(500,timeoutMs)),out unused)!=IntPtr.Zero && Owner(h,pid);
    }

    // Only include PIDs already attributed to this batch by the caller.
    // Worst case for non-responsive windows is bounded by the budget + one probe.
    public static Result Scan(IEnumerable<int> terminalPids,int budgetMs=1200){
        Stopwatch clock=Stopwatch.StartNew();
        var result=new Result();
        foreach(int pid in terminalPids)if(pid>0&&!result.ByPid.ContainsKey(pid))result.ByPid.Add(pid,new Reading());
        Counters(result);
        if(result.ByPid.Count>0)for(int desk=0;desk<=4;desk++)ReadWindows(result,desk);
        if(result.MissedDesktops>0)
            foreach(var row in result.ByPid.Values)if(row.State=="no-main")row.State="desktop-incomplete";
        int[] todo=result.ByPid.Where(x=>x.Value.Main).Select(x=>x.Key).OrderBy(x=>x).ToArray();
        int start=(Interlocked.Add(ref rotate,17)&int.MaxValue)%Math.Max(1,todo.Length);
        Parallel.For(0,todo.Length,new ParallelOptions{MaxDegreeOfParallelism=6},i=>{
            if(clock.ElapsedMilliseconds>=budgetMs)return;
            int pid=todo[(start+i)%todo.Length];
            Reading row=result.ByPid[pid];
            var sw=Stopwatch.StartNew();
            bool reply=Ping(row.Window,pid,250);
            row.LatencyMs=(int)sw.ElapsedMilliseconds;
            if(!Owner(row.Window,pid)){
                row.Window=IntPtr.Zero; row.State="vanished"; row.Desktop=-1;row.Kind=0;
            }else row.State=reply?"reply":"no-reply";
        });
        result.Ms=(int)clock.ElapsedMilliseconds;
        return result;
    }
}
