using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace Utopia.Folio;

// This is only a window onto the existing Utopia site. No front-end fork or
// network listener. The session cookie stays in the private WebView profile.
internal sealed class WebApp : Form
{
    private readonly WebView2 view = new() { Dock=DockStyle.Fill };
    private readonly Bridge bridge;
    private readonly TaskCompletionSource initialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal readonly TaskCompletionSource<bool> SignedIn = new(TaskCreationOptions.RunContinuationsAsynchronously);

    internal WebApp(Bridge backend,Icon icon)
    {
        bridge=backend;
        Text="Utopia";
        Icon=(Icon)icon.Clone();
        Width=1260; Height=850; MinimumSize=new Size(650,460);
        StartPosition=FormStartPosition.CenterScreen;
        Controls.Add(view);
    }

    protected override async void OnShown(EventArgs args)
    {
        base.OnShown(args);
        try
        {
            var cfg=bridge.Cfg;
            var env=await CoreWebView2Environment.CreateAsync(null,Path.Combine(cfg.Local,"WebView"));
            var options=env.CreateCoreWebView2ControllerOptions();
            options.IsInPrivateModeEnabled=true;
            await view.EnsureCoreWebView2Async(env,options);
            var browser=view.CoreWebView2;
            if(!browser.Profile.IsInPrivateModeEnabled)throw new InvalidOperationException();
            browser.Settings.IsWebMessageEnabled=false;
            browser.Settings.AreHostObjectsAllowed=false;
            browser.Settings.IsPasswordAutosaveEnabled=false;
            browser.Settings.IsGeneralAutofillEnabled=false;
            browser.Settings.IsStatusBarEnabled=false;
            bool Same(string uri)=>Uri.TryCreate(uri,UriKind.Absolute,out var address) &&
                address.GetLeftPart(UriPartial.Authority)==cfg.Origin && address.UserInfo=="";
            browser.NavigationStarting+=(_,e)=>{if(!Same(e.Uri))e.Cancel=true;};
            browser.FrameNavigationStarting+=(_,e)=>{if(!Same(e.Uri) && e.Uri!="about:blank" &&
                !e.Uri.StartsWith("blob:"+cfg.Origin+"/",StringComparison.Ordinal))e.Cancel=true;};
            browser.NewWindowRequested+=(_,e)=>{
                e.Handled=true;
                if(Same(e.Uri)) browser.Navigate(e.Uri);
                else if(e.IsUserInitiated && Uri.TryCreate(e.Uri,UriKind.Absolute,out var target)
                    && target.Scheme=="https" && !target.IsLoopback && target.UserInfo=="")
                    Program.OpenExternal(target.AbsoluteUri);
            };
            // Cookies are scoped by host, not port. Block other loopback endpoints.
            browser.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,
                CoreWebView2WebResourceRequestSourceKinds.All);
            browser.WebResourceRequested+=(_,e)=>{
                if(Uri.TryCreate(e.Request.Uri,UriKind.Absolute,out var u) &&
                    (u.Scheme=="http"||u.Scheme=="https") && !Same(e.Request.Uri) &&
                    (u.IsLoopback || u.Scheme!="https"))
                    e.Response=env.CreateWebResourceResponse(null,403,"Blocked","");
            };
            browser.WebResourceResponseReceived+=(_,e)=>{
                if(e.Request.Uri==cfg.ApiRoot+"/auth/me" && e.Response.StatusCode==200)SignedIn.TrySetResult(true);
            };
            browser.DocumentTitleChanged+=(_,_)=>{
                var title=browser.DocumentTitle;
                Text=string.IsNullOrEmpty(title)?"Utopia":title.Contains("Utopia")?title:title+" · Utopia";
            };
            initialized.TrySetResult();
        }
        catch(Exception ex){initialized.TrySetException(ex);}
    }

    internal async Task Navigate(string route)
    {
        if(!ShellLink.Valid(route)||!route.StartsWith('/')) throw new ArgumentException();
        await initialized.Task.WaitAsync(TimeSpan.FromSeconds(25));
        var session=await Task.Run(()=>bridge.Api.Session());
        if(IsDisposed)return;
        var cookies=view.CoreWebView2.CookieManager;
        var cookie=cookies.CreateCookie("utopia_token",session,"127.0.0.1","/");
        cookie.IsHttpOnly=true;
        cookie.IsSecure=false;
        cookie.SameSite=CoreWebView2CookieSameSiteKind.Lax;
        cookies.AddOrUpdateCookie(cookie);
        view.CoreWebView2.Navigate(bridge.Cfg.Origin+route);
    }
}
