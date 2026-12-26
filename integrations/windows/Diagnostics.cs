using Fsp;
namespace Utopia.Folio;
internal static class Diagnostics
{
    internal static int Web(Settings cfg)
    {
        using var app=new Bridge(cfg);
        using var icon=Mark.Draw(null);
        using var window=new WebApp(app,icon){Opacity=0,ShowInTaskbar=false};
        int code=1;
        var result=Path.Combine(cfg.Local,"web-check.txt");
        window.Shown+=async (_,_)=>{
            try
            {
                await window.Navigate("/");
                await window.SignedIn.Task.WaitAsync(TimeSpan.FromSeconds(25));
                File.WriteAllText(result,"Private WebView · authenticated Utopia app responded");
                code=0;
            }
            catch(Exception e){File.WriteAllText(result,e.GetType().Name+" "+e.HResult+" "+e.StackTrace);}
            finally{window.Close();}
        };
        Application.Run(window);
        return code;
    }
    internal static int Mount(string[] args)
    {
        if(args.Length<2||args[0]!="--test-mount")return 2;
        var state=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(args[1]))!,"probe.txt");
        void Say(string msg)=>File.AppendAllText(state,DateTime.Now.ToString("HH:mm:ss")+" "+msg+Environment.NewLine);
        try
        {
            var cfg=Settings.Load(args[1]);
            if(cfg.Port==1516 || cfg.StartServices || cfg.Container?.StartsWith("folio-check-")!=true)return 2;
            using var b=new Bridge(cfg);
            b.Changed+=()=>Say($"Catalog {b.Current.Kbs}/{b.Current.Docs}/{b.Current.Classes}/{b.Current.Entities}");
            b.Warning+=s=>Say(s);
            b.Refresh();
            using var host=new FileSystemHost(new Drive(b));
            int result=host.Mount(cfg.Mount,null,false,0);
            Say($"Mount {result:X8} {host.MountPoint()}");
            if(result<0)return 5;
            try
            {
                var test=Path.Combine(cfg.Local,"Folio-test.library-ms");
                Library.Publish(cfg,b.Current);
                Library.TestFile(test);
                Library.Set(test,cfg.Mount+Bridge.LibraryPath,true);
                Library.Set(test,cfg.Mount+Bridge.DomainPath,true);
                Say("Domains member="+Library.Set(test,cfg.Mount+Bridge.DomainPath,null));
                Say("Library member="+Library.Set(test,cfg.Mount+Bridge.LibraryPath,null));
            }
            catch(Exception e){Say("Library failure "+e.HResult.ToString("X8")+" "+e.Message+" "+e.StackTrace);}
            string last="";
            while(!File.Exists(state+".stop"))
            {
                if(last!=b.Problem)Say("Status "+(last=b.Problem));
                if(File.Exists(state+".refresh")) {File.Delete(state+".refresh"); b.Refresh();}
                Thread.Sleep(150);
            }
            host.Unmount();
            Say("Closed");
            return 0;
        }
        catch(Exception ex){Say(Bridge.Describe(ex)+" "+ex.StackTrace);return 1;}
    }
}
