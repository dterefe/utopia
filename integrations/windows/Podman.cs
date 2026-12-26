using System.Diagnostics;
using System.Text;

namespace Utopia.Folio;

internal static class Podman
{
    private static byte[] Run(Settings cfg,int timeout,long cap, params string[] args)
    {
        if (cfg.Podman==null) throw new InvalidOperationException("Podman control is not configured.");
        using var p=new Process {StartInfo=new ProcessStartInfo(cfg.Podman){
            UseShellExecute=false, CreateNoWindow=true, RedirectStandardOutput=true, RedirectStandardError=true }};
        foreach(var arg in args) p.StartInfo.ArgumentList.Add(arg);
        p.Start();
        using var cts=new CancellationTokenSource(TimeSpan.FromSeconds(timeout));
        try
        {
            var drain=p.StandardError.BaseStream.CopyToAsync(Stream.Null,cts.Token);
            using var output=new MemoryStream();
            var buffer=new byte[65536];
            int count;
            while((count=p.StandardOutput.BaseStream.ReadAsync(buffer.AsMemory(),cts.Token).AsTask().GetAwaiter().GetResult())>0)
            {
                if (output.Length+count>cap) throw new InvalidDataException("Unexpected response length.");
                output.Write(buffer,0,count);
            }
            p.WaitForExitAsync(cts.Token).GetAwaiter().GetResult();
            drain.GetAwaiter().GetResult();
            if (p.ExitCode!=0) throw new IOException("Podman returned "+p.ExitCode);
            return output.ToArray();
        }
        catch { try{if(!p.HasExited)p.Kill(true);}catch{} throw; }
    }

    internal static byte[] Blob(Settings cfg,string digest,long size)
        => Run(cfg,20,size,"--connection",cfg.Machine!,"exec",cfg.Container!,"cat","/app/data/files/"+digest);

    internal static void Start(Settings cfg)
    {
        string state=Encoding.UTF8.GetString(Run(cfg,18,16384,"machine","inspect","--format","{{.State}}",cfg.Machine!)).Trim();
        if (state.Equals("stopped",StringComparison.OrdinalIgnoreCase))
            Run(cfg,100,65536,"machine","start",cfg.Machine!);
        for(int tries=0; tries<10; tries++)
        {
            try { Run(cfg,30,4096,"--connection",cfg.Machine!,"start",cfg.Database!);break; }
            catch when (tries<9) {Thread.Sleep(1300);}
        }
        for(int n=0; n<30; n++)
        {
            var ready=Encoding.UTF8.GetString(Run(cfg,10,4096,"--connection",cfg.Machine!,"inspect",
                "--format","{{.State.Health.Status}}",cfg.Database!)).Trim();
            if (ready=="healthy") break;
            Thread.Sleep(1000);
        }
        Run(cfg,30,4096,"--connection",cfg.Machine!,"start",cfg.Container!);
    }
}
