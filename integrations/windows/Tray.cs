using Fsp;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Utopia.Folio;

internal sealed partial class Tray : ApplicationContext
{
    private readonly Bridge b;
    private readonly Settings cfg;
    private readonly Control ui=new();
    private readonly NotifyIcon icon=new();
    private readonly ContextMenuStrip menu=new(){ShowImageMargin=false};
    private readonly Dictionary<Light,Icon> marks=Enum.GetValues<Light>().ToDictionary(s=>s,s=>Mark.Draw(s));
    private readonly System.Windows.Forms.Timer tick=new(){Interval=2000};
    private readonly CancellationTokenSource stop=new();
    private FileSystemHost? host;
    private WebApp? window;
    private bool probing,quitting,starting,paused;
    private long nextCatalog,nextHealth;
    private string? requested;
    private string mountMessage="",lastState="";
    private string StatusFile=>Path.Combine(cfg.Local,"status.json");

    internal Tray(Settings settings,string? launch)
    {
        cfg=settings;b=new Bridge(cfg);
        requested=launch;
        _=ui.Handle;
        b.Changed+=()=>Dispatch(()=>{nextCatalog=Environment.TickCount64+8000;Paint();});
        b.Warning+=s=>Dispatch(()=>Notice(s));
        icon.ContextMenuStrip=menu;
        icon.Icon=marks[Light.Working];icon.Text="Utopia · Connecting";icon.Visible=true;
        icon.MouseClick+=(_,e)=>{if(e.Button==MouseButtons.Left)Open("/");};
        menu.Opening+=(_,e)=>{RebuildMenu();e.Cancel=false;};
        menu.Items.Add("Utopia");
        tick.Tick+=(_,_)=>{Paint();if(!paused && !probing && Environment.TickCount64>=nextHealth)Probe(false);};
        tick.Start();
        _=Listen();
        if(cfg.Port==1516){
            using var state=Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Utopia\Folio");
            state.SetValue("Process",Environment.ProcessId);
            for(int i=0;i<3;i++)_=Task.Run(ServeShell);
        }
        Dispatch(()=>Probe(cfg.StartServices,true));
    }

    private void Dispatch(Action f)
    {
        if(quitting || ui.IsDisposed)return;
        try{ui.BeginInvoke(f);}catch(InvalidOperationException){}
    }
    private async Task Listen()
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                using var server=new NamedPipeServerStream(Program.Instance(cfg),PipeDirection.In,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(stop.Token).ConfigureAwait(false);
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
                deadline.CancelAfter(2000);
                var buf=new byte[300]; int n=0;
                while(n<buf.Length)
                {
                    int got=await server.ReadAsync(buf.AsMemory(n),deadline.Token).ConfigureAwait(false);
                    if(got==0)break;
                    n+=got;
                }
                var msg=Encoding.UTF8.GetString(buf,0,n);
                if(msg=="--exit") Dispatch(Quit);
                else if(msg=="--refresh")Dispatch(()=>Probe(false,true));
                else if(ShellLink.Valid(msg))Dispatch(()=>Open(msg));
            }
            catch(Exception)when(!stop.IsCancellationRequested){await Task.Delay(350).ConfigureAwait(false);}
            catch{return;}
        }
    }

    private bool appOnline;
    private async void Probe(bool mayStart,bool force=false)
    {
        if(probing||paused||quitting)return;
        probing=true;
        bool catalog=force||!b.Ready||Environment.TickCount64>=nextCatalog;
        try
        {
            try {await Task.Run(b.Api.Health);}
            catch(Exception e) when (mayStart && cfg.Podman!=null && e is HttpRequestException or TaskCanceledException)
            {
                starting=true;
                Paint();
                await Task.Run(()=>Podman.Start(cfg));
                await Task.Run(b.Api.Health);
            }
            appOnline=true;
            if(catalog)
            {
                await Task.Run(b.Refresh);
                nextCatalog=Environment.TickCount64+(b.Current.Busy>0 ? 8000 : 45000);
            }
            if(!quitting && !paused && host==null && b.Ready)Mount();
            if(catalog && host!=null && b.Ready){
                try{await Task.Run(()=>Library.Publish(cfg,b.Current));}
                catch(Exception e){b.Error(e);}
            }
        }
        catch(Exception ex)
        {
            if(!quitting)
            {
                appOnline=ex is not (HttpRequestException or TaskCanceledException or IOException);
                b.Disconnected(ex);
            }
        }
        finally
        {
            probing=false;starting=false;
            nextHealth=Environment.TickCount64+(b.Ready?7500:10000);
            Paint();
        }
        if(!quitting&&requested!=null&&b.Ready)
        {
            var route=requested;requested=null;
            Open(route);
        }
    }

    private void Mount()
    {
        mountMessage="";
        try
        {
            if(Environment.GetLogicalDrives().Any(x=>x.StartsWith(cfg.Mount,StringComparison.OrdinalIgnoreCase)))
            {
                mountMessage=cfg.Mount+" already in use";return;
            }
            var disk=new FileSystemHost(new Drive(b));
            int hr=disk.Mount(cfg.Mount,null,false,0);
            if(hr<0){disk.Dispose(); mountMessage="Drive error 0x"+hr.ToString("X8");return;}
            host=disk;
        }
        catch{mountMessage="Drive unavailable · check WinFsp";}
    }
    private void Dismount()
    {
        var old=host;host=null;
        if(old!=null){old.Unmount();old.Dispose();}
    }
    private void Toggle()
    {
        if(probing)return;
        if(!paused)
        {
            if(b.Pending>0 || b.InFlight){Notice("Wait for pending writes or inspect Recovery first.");return;}
            paused=true;b.Paused=true;Dismount();
        }
        else {paused=false;b.Paused=false;Probe(false,true);}
        Paint();
    }

    private (Light light,string label) State()
    {
        if(paused)return(Light.Paused,"Drive paused");
        if(starting)return(Light.Working,"Starting Utopia");
        if(!b.Ready)return probing?(Light.Working,"Connecting"):(Light.Offline,b.Problem==""?"Offline":b.Problem);
        if(host==null)return(Light.Attention,mountMessage==""?"Drive unavailable":mountMessage);
        if(b.Pending>0)return(Light.Working,$"{b.Pending} local writes");
        if(b.Held>0)return(Light.Attention,$"{b.Held} in Recovery");
        if(b.Problem!="")return(Light.Attention,b.Problem);
        var t=b.Current;
        if(t.Busy>0)return(Light.Working,$"{t.Busy} processing");
        if(t.Failures>0)return(Light.Attention,$"{t.Failures} document failures");
        if(t.Limited)return(Light.Attention,"Partial graph");
        return(Light.Ready,"Ready");
    }
    private void Paint()
    {
        if(quitting)return;
        var (light,label)=State();
        var t=b.Current;
        var caption=$"Utopia · {label}"+(host==null?"":" · "+cfg.Mount);
        if(caption.Length>63)caption=caption[..62]+"…";
        if(icon.Icon!=marks[light])icon.Icon=marks[light];
        if(icon.Text!=caption)icon.Text=caption;
        var state=JsonSerializer.Serialize(new{ process=Environment.ProcessId, state=light.ToString(), label,
            service=appOnline, signedIn=b.Ready, mount=host==null?null:cfg.Mount, paused, pending=b.Pending, recovery=b.Held,
            knowledgeBases=t.Kbs, documents=t.Docs, classes=t.Classes, entities=t.Entities, processing=t.Busy,
            failed=t.Failures, limited=t.Limited, tray=icon.Visible });
        if(state==lastState)return;
        try{ File.WriteAllText(StatusFile+".new",state); File.Move(StatusFile+".new",StatusFile,true); lastState=state;}catch{}
    }

    private async void Open(string route)
    {
        if(quitting)return;
        if(!ShellLink.Valid(route))return;
        if(!b.Ready)
        {
            if(probing){requested=route;return;}
            if(appOnline && route.StartsWith('/'))Program.OpenExternal(cfg.Origin+route);
            else {requested=route;Probe(true,true);}
            return;
        }
        try
        {
            if(route.StartsWith("property:"))
            {
                route="/kb/"+route.Split(':')[1]+"/ontology";
            }
            else if(!route.StartsWith('/'))
            {
                route="/kb/"+route.Split(':')[1]+"/graph";
            }
            if(window==null||window.IsDisposed)
            {
                window=new WebApp(b,marks[Light.Ready]);
                window.Show();
            }
            if(window.WindowState==FormWindowState.Minimized) window.WindowState=FormWindowState.Normal;
            window.Activate();
            await window.Navigate(route);
        }
        catch(Exception ex)
        {
            b.Error(ex);
            if(route.StartsWith('/') && !quitting)
            {
                if(window?.SignedIn.Task.IsCompletedSuccessfully!=true)window?.Close();
                Notice("The private window is unavailable. Opening Utopia in your browser.");
                Program.OpenExternal(cfg.Origin+route);
            }
            else Notice(Bridge.Describe(ex));
        }
    }
    private void Notice(string msg)
    {
        if(!quitting)icon.ShowBalloonTip(4500,"Utopia",msg,ToolTipIcon.Info);
    }
    private void RebuildMenu()
    {
        while(menu.Items.Count>0){var row=menu.Items[0];menu.Items.RemoveAt(0);row.Dispose();}
        void Item(string text,Action? action=null,bool enabled=true)
        {
            var row=menu.Items.Add(text);
            row.Enabled=action!=null&&enabled;
            if(action!=null)row.Click+=(_,_)=>{try{action();}catch(Exception e){Notice(Bridge.Describe(e));}};
        }
        var snapshot=b.Current;
        bool mounted=host!=null && b.Ready;
        Item("Utopia  ·  "+State().label);
        if(b.Ready)Item($"{snapshot.Kbs} knowledge bases   ·   {snapshot.Docs} documents   ·   {snapshot.Entities} entities");
        if(snapshot.Busy+snapshot.Failures>0)Item($"{snapshot.Busy} processing   ·   {snapshot.Failures} failed");
        menu.Items.Add(new ToolStripSeparator());
        Item("&Open Utopia",()=>Open("/"));
        Item("Open in &browser",()=>Program.OpenExternal(cfg.Origin+"/"),appOnline);
        Item("&Folio in Explorer",()=>Program.OpenFolder(Library.FilePath),File.Exists(Library.FilePath));
        Item("Utopia &objects",()=>Program.OpenFolder("shell:::"+ShellId),mounted);
        Item("&Knowledge bases",()=>Program.OpenFolder(cfg.Mount+Bridge.LibraryPath),mounted);
        foreach(var domain in new[]{"Library","Classes","Entities","Properties"})
            Item("Explore &"+domain,()=>Program.OpenFolder(cfg.Mount+Bridge.DomainPath+@"\"+domain),mounted);
        Item("Drive &guide",()=>Program.OpenExternal(cfg.Mount+@"\Drive guide.txt"),mounted);
        menu.Items.Add(new ToolStripSeparator());
        Item("&Refresh now",()=>Probe(false,true),!probing&&!paused);
        if(!appOnline && cfg.Podman!=null)Item("&Start services",()=>Probe(true,true),!probing&&!paused);
        Item(paused?"Resume &drive":"Pause &drive",Toggle,!probing);
        Item($"Reco&very  ·  {b.Held}",()=>Program.OpenFolder(b.Recovery));
        menu.Items.Add(new ToolStripSeparator());
        Item("E&xit tray and unmount",Quit);
    }

    private void Quit()
    {
        if(quitting)return;
        if(b.Pending>0 || b.InFlight)
        {
            if(MessageBox.Show("There are pending files. Quit and leave unsent data in Recovery?","Utopia",
                MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        }
        quitting=true;tick.Stop();stop.Cancel();
        icon.Visible=false;window?.Close();
        Dismount();
        try{File.Delete(StatusFile);}catch{}
        ExitThread();
    }
    protected override void Dispose(bool disposing)
    {
        if(disposing)
        {
            quitting=true;
            stop.Cancel();tick.Dispose();icon.Dispose();menu.Dispose();
            Dismount();b.Dispose();ui.Dispose();
            foreach(var m in marks.Values)m.Dispose();
        }
        base.Dispose(disposing);
    }
}
