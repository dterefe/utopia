using Fsp;
using System.Diagnostics;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Utopia.Folio;
internal static class Program
{
    internal static string Instance(Settings cfg) => "Utopia-Folio-" + cfg.Port + "-" + WindowsIdentity.GetCurrent().User!.Value;
    internal static bool Call(Settings cfg,string command)
    {
        try
        {
            using var pipe = new NamedPipeClientStream(".",Instance(cfg),PipeDirection.Out,PipeOptions.CurrentUserOnly);
            pipe.Connect(1800);
            pipe.Write(Encoding.UTF8.GetBytes(command));
            pipe.Flush();
            return true;
        }
        catch{return false;}
    }

    internal static void OpenExternal(string target)=>Process.Start(new ProcessStartInfo(target){ UseShellExecute=true });
    internal static void OpenFolder(string target)
    {
        var p=new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows),"explorer.exe")){UseShellExecute=false};
        p.ArgumentList.Add(target);
        Process.Start(p);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if(args.Length==2 && args[0]=="--test-mount")return Diagnostics.Mount(args);
        string file=Path.Combine(AppContext.BaseDirectory,"settings.json");
        try
        {
            var cfg=Settings.Load(file);
            string command=args.FirstOrDefault()??"";
            if(command=="--register"){RecordFile.Register();return 0;}
            if(command=="--record" && args.Length==2){
                try{args=["--open",RecordFile.Route(args[1])];command="--open";}
                catch{MessageBox.Show("This Utopia record is invalid or unavailable.","Utopia");return 2;}
            }
            if(command=="--exit"||command=="--refresh")return Call(cfg,command)?0:3;
            if(command=="--check")
            {
                using var b=new Bridge(cfg);
                b.Refresh();
                var status=new { connected=b.Ready, workspaces=b.Current.Nodes.Values.Count(n=>n.Workspace!=""&&n.Kind is Domain.Workspace or Domain.Workspaces),
                    kbCount=b.Current.Kbs, documents=b.Current.Docs, classes=b.Current.Classes, entities=b.Current.Entities,
                    domainRoutes=b.Current.Routes.Count};
                File.WriteAllText(Path.Combine(cfg.Local,"check.json"),JsonSerializer.Serialize(status));
                return 0;
            }
            if(command is "--attach" or "--detach" or "--attached")
            {
                string[] paths=[Library.Shelf(cfg)];
                if(command=="--attach" && (!IsOurs(cfg) || !paths.All(Directory.Exists)))return 4;
                if(command!="--attached")foreach(var path in paths)Library.Set(Library.FilePath,path,command=="--attach");
                if(command=="--attach"){
                    // Only retire the two former Utopia views after the new shelf is attached.
                    if(!Library.Set(Library.FilePath,Library.Shelf(cfg),null))return 5;
                    foreach(var former in new[]{Bridge.LibraryPath,Bridge.DomainPath})
                        Library.Set(Library.FilePath,cfg.Mount+former,false);
                }
                return paths.All(path=>Library.Set(Library.FilePath,path,null)==(command!="--detach"))?0:5;
            }
            if(command=="--test-web")return Diagnostics.Web(cfg);
            if(command!="" && command!="--startup" && command!="--open") return 2;
            string route=command=="--open" && args.Length==2?args[1]:"/";
            if(!ShellLink.Valid(route))return 2;
            using var single=new Mutex(true,@"Local\"+Instance(cfg),out bool first);
            if(!first)return command=="--startup" || Call(cfg,route)?0:3;
            using var tray=new Tray(cfg,command=="--startup"?null:route);
            Application.Run(tray);
            return 0;
        }
        catch(Exception ex)
        {
            try{File.WriteAllText(Path.Combine(AppContext.BaseDirectory,"launch.log"),
                DateTimeOffset.UtcNow.ToString("O")+" "+Bridge.Describe(ex)+"\n"+ex.StackTrace);}catch{}
            return 1;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetVolumeInformation(string name,StringBuilder label,uint labelSize,out uint serial,
        out uint max,out uint flags,StringBuilder fs,uint len);
    internal static bool IsOurs(Settings cfg)
    {
        var label=new StringBuilder(128);
        var fs=new StringBuilder(128);
        return GetVolumeInformation(cfg.Mount+@"\",label,128,out var serial,out _,out _,fs,128)
            && serial==(uint)Entry.Stable(cfg.AccountId) && fs.ToString()=="Utopia" && label.ToString()=="Utopia";
    }
}
