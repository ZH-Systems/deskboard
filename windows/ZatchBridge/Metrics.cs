using System.Diagnostics;
using System.IO;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;

namespace ZatchBridge;
public sealed class Metrics
{
    private ulong lastIdle,lastKernel,lastUser;
    private long lastRx,lastTx,lastTick;
    public async Task<Dictionary<string,object?>> ReadAsync()
    {
        double? cpu=null;
        if(GetSystemTimes(out var idle,out var kernel,out var user))
        {
            ulong total=kernel+user,lastTotal=lastKernel+lastUser;
            if(lastTotal>0&&total>lastTotal)cpu=Math.Clamp(100.0*(1-(double)(idle-lastIdle)/(total-lastTotal)),0,100);
            (lastIdle,lastKernel,lastUser)=(idle,kernel,user);
        }
        var memory=new MEMORYSTATUSEX{dwLength=(uint)Marshal.SizeOf<MEMORYSTATUSEX>()};
        double? ram=GlobalMemoryStatusEx(ref memory)?memory.dwMemoryLoad:null;
        double? disk=null;
        try{var drive=new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);disk=100.0*(drive.TotalSize-drive.AvailableFreeSpace)/drive.TotalSize;}catch{}
        long rx=0,tx=0;
        foreach(var n in NetworkInterface.GetAllNetworkInterfaces())
        {
            if(n.OperationalStatus!=OperationalStatus.Up||n.NetworkInterfaceType==NetworkInterfaceType.Loopback)continue;
            try{var s=n.GetIPStatistics();rx+=s.BytesReceived;tx+=s.BytesSent;}catch{}
        }
        long now=Environment.TickCount64;
        double elapsed=Math.Max(.1,(now-lastTick)/1000.0);
        long rxb=lastTick==0?0:(long)Math.Max(0,(rx-lastRx)/elapsed),txb=lastTick==0?0:(long)Math.Max(0,(tx-lastTx)/elapsed);
        (lastRx,lastTx,lastTick)=(rx,tx,now);
        var (gpu,temp)=await GpuAsync();
        return new(){["cpu"]=cpu,["ram"]=ram,["disk"]=disk,["gpu"]=gpu,["temperature"]=temp,["rx_bps"]=rxb,["tx_bps"]=txb,["uptime"]=now/1000};
    }
    private static async Task<(double?,double?)> GpuAsync()
    {
        try
        {
            using var p=Process.Start(new ProcessStartInfo("nvidia-smi.exe","--query-gpu=utilization.gpu,temperature.gpu --format=csv,noheader,nounits")
                {UseShellExecute=false,RedirectStandardOutput=true,CreateNoWindow=true});
            if(p==null)return(null,null);
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
            string output=await p.StandardOutput.ReadToEndAsync(timeout.Token);
            await p.WaitForExitAsync(timeout.Token);
            var parts=output.Split('\n')[0].Split(',');
            return (double.TryParse(parts[0].Trim(),out var g)?g:null,parts.Length>1&&double.TryParse(parts[1].Trim(),out var t)?t:null);
        }catch{return(null,null);}
    }
    [StructLayout(LayoutKind.Sequential)]private struct MEMORYSTATUSEX{
        public uint dwLength,dwMemoryLoad;public ulong ullTotalPhys,ullAvailPhys,ullTotalPageFile,ullAvailPageFile,ullTotalVirtual,ullAvailVirtual,ullAvailExtendedVirtual;
    }
    [DllImport("kernel32.dll")]private static extern bool GetSystemTimes(out ulong idle,out ulong kernel,out ulong user);
    [DllImport("kernel32.dll")]private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);
}
