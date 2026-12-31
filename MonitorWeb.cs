using System;
using System.IO;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

internal static class MonitorSdk
{
    static Assembly Source { get { return typeof(MonitorSdk).Assembly; } }
    static bool configured;
    internal static void PrepareLoader()
    {
        if(configured) return;
        var folder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BasaltLauncher","WebView2","1.0.2903.40-x64");
        Directory.CreateDirectory(folder);
        var loader=Path.Combine(folder,"WebView2Loader.dll");
        if(!File.Exists(loader)){
            var temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
            try{
                using(var dst=File.Create(temp))
                using(var src=Source.GetManifestResourceStream("WebView2Loader.dll")) src.CopyTo(dst);
                try { File.Move(temp,loader); } catch(IOException){if(!File.Exists(loader)) throw;}
            } finally {if(File.Exists(temp)) File.Delete(temp);}
        }
        CoreWebView2Environment.SetLoaderDllFolderPath(folder);
        configured=true;
    }
}

internal sealed class MonitorWeb : UserControl
{
    const string Preview="https://basalt-monitor.invalid";
    readonly WebView2 browser=new WebView2 {Dock=DockStyle.Fill};
    Func<string> controlFolder,serviceUrl,key;
    string webFolder,target;
    object session;
    CoreWebView2Environment environment;
    internal event Action<string> SectionChanged;
    string activeSection;
    bool shellReady;

    void OnDashboardMessage(object sender,CoreWebView2WebMessageReceivedEventArgs args)
    {
        Uri uri;
        if(!Uri.TryCreate(args.Source,UriKind.Absolute,out uri) || !AllowedPage(uri) ||
           uri.GetLeftPart(UriPartial.Authority)!=target) return;
        string section;
        try { section=args.TryGetWebMessageAsString(); } catch(ArgumentException) { return; }
        if(section=="ready"){
            shellReady=true;
            browser.CoreWebView2.PostWebMessageAsString(activeSection);
            return;
        }
        if(!shellReady || (section!="req" && section!="hw" && section!="api"))return;
        if(activeSection==section)return;
        activeSection=section;
        if(SectionChanged!=null)SectionChanged(section);
    }

    internal MonitorWeb(){ Dock=DockStyle.Fill;Margin=Padding.Empty;Controls.Add(browser); }

    internal async Task Initialize(Func<string> folder,Func<string> url,Func<string> apiKey)
    {
        controlFolder=folder; serviceUrl=url; key=apiKey;
        MonitorSdk.PrepareLoader();
        string profile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "BasaltLauncher","MonitorBrowser"
        );
        environment=await CoreWebView2Environment.CreateAsync(null,profile);
        if(IsDisposed) return;
        await browser.EnsureCoreWebView2Async(environment);
        if(IsDisposed) return;
        var core=browser.CoreWebView2;
        core.Settings.IsStatusBarEnabled=false;
        core.Settings.AreHostObjectsAllowed=false;
        core.Settings.IsWebMessageEnabled=true;
        core.WebMessageReceived+=OnDashboardMessage;
        core.NewWindowRequested+=(s,e)=>e.Handled=true;
        core.NavigationStarting+=(s,e)=>{
            Uri uri;
            if(!Uri.TryCreate(e.Uri,UriKind.Absolute,out uri) || !AllowedPage(uri)) e.Cancel=true;
            else shellReady=false;
        };
        core.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All);
        core.WebResourceRequested+=RequestResource;
        using(var stream=typeof(MonitorWeb).Assembly.GetManifestResourceStream(
            "basalt-monitor.js"
        ))
        using(var reader=new StreamReader(stream,Encoding.UTF8))
            await core.AddScriptToExecuteOnDocumentCreatedAsync(reader.ReadToEnd());
    }

    internal void Display(bool details,object currentSession,string section="hw")
    {
        string service=serviceUrl();
        // The live engine serves its own version of the complete dashboard.
        string folder=service==null ? controlFolder() : null;
        string assets=folder==null ? null : Path.Combine(folder,"serve","web");
        string origin=service??Preview;
        if(target==origin && webFolder==assets && session==currentSession){
            if(activeSection==section)return;
            activeSection=section;
            if(shellReady)browser.CoreWebView2.PostWebMessageAsString(section);
            return;
        }
        session=currentSession;webFolder=assets;target=origin;
        activeSection=section;shellReady=false;
        browser.CoreWebView2.Navigate(origin+(details ? "/api-monitor" : "/#tab="+section));
    }

    bool AllowedPage(Uri uri)
    {
        var origin=uri.GetLeftPart(UriPartial.Authority);
        return (origin==Preview || origin==serviceUrl()) && (uri.AbsolutePath=="/" || uri.AbsolutePath=="/api-monitor");
    }

    CoreWebView2WebResourceResponse Reply(byte[] data,string mime,int status=200)
    {
        return environment.CreateWebResourceResponse(new MemoryStream(data,false),status,status==200?"OK":"Unavailable",
            "Content-Type: "+mime+"\r\nCache-Control: no-store");
    }
    CoreWebView2WebResourceResponse Json(string value)
    { return Reply(Encoding.UTF8.GetBytes(value),"application/json; charset=utf-8"); }

    static string Mime(string file)
    {
        switch(Path.GetExtension(file).ToLowerInvariant()){
            case ".html":return "text/html; charset=utf-8";
            case ".js":return "text/javascript; charset=utf-8";
            case ".css":return "text/css; charset=utf-8";
            case ".json":return "application/json; charset=utf-8";
            case ".svg":return "image/svg+xml";
            case ".woff2":return "font/woff2";
            case ".png":return "image/png";
            default:return "application/octet-stream";
        }
    }

    void RequestResource(object sender,CoreWebView2WebResourceRequestedEventArgs e)
    {
        var uri=new Uri(e.Request.Uri);
        string origin=uri.GetLeftPart(UriPartial.Authority);
        if(origin!=Preview){
            string token=key();
            if(origin==serviceUrl() && !string.IsNullOrEmpty(token))
                e.Request.Headers.SetHeader("Authorization","Bearer "+token);
            return;
        }
        string path=uri.AbsolutePath;
        try {
            if(e.Request.Method=="GET" && webFolder!=null && (path=="/" || path=="/api-monitor" || path.StartsWith("/web/",StringComparison.Ordinal) || path.StartsWith("/fonts/",StringComparison.Ordinal))){
                string name=path=="/" ? "index.html" : path=="/api-monitor" ? "monitor.html" : Uri.UnescapeDataString(path.StartsWith("/fonts/",StringComparison.Ordinal) ? path.Substring(1) : path.Substring(5));
                // 0.9 serves the Console and Requests from one page. Older external builds have monitor.html.
                if(path=="/api-monitor" && !File.Exists(Path.Combine(webFolder,name))) name="index.html";
                string file=Path.GetFullPath(Path.Combine(webFolder,name));
                if(file.StartsWith(webFolder+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase) && File.Exists(file)){
                    // Render an explicitly unloaded preview without
                    // opening SSE connections to the offline preview origin; real service assets are untouched.
                    if(path=="/web/topbar.js") {
                        string script=File.ReadAllText(file,Encoding.UTF8).Replace("function follow(onState) {",
                            "function follow(onState) { update({live:{state:'unloaded'},requests:[],totals:{},history:{}});return function(){};");
                        e.Response=Reply(Encoding.UTF8.GetBytes(script),Mime(file));return;
                    }
                    if(path=="/web/app.js") {
                        string script=File.ReadAllText(file,Encoding.UTF8).Replace("drawPanes(); connectState(); connectLogs();",
                            "drawPanes(); M={live:{state:'unloaded'},requests:[],totals:{},history:{}}; draw();")
                            .Replace("  connectLogs();","  /* offline preview */");
                        e.Response=Reply(Encoding.UTF8.GetBytes(script),Mime(file));return;
                    }
                    e.Response=Reply(File.ReadAllBytes(file),Mime(file));return;
                }
            }
            // The installed page can display its unloaded layout before the API starts. No hardware samples or history are fabricated.
            if(path=="/metrics"){e.Response=Json("{\"live\":{\"state\":\"unloaded\"},\"requests\":[],\"totals\":{},\"history\":{}}");return;}
            if(path=="/api/monitor"){e.Response=Json("{\"requests\":[],\"capacity\":100,\"in_flight\":0}");return;}
            if(path=="/mcp"){e.Response=Json("{\"servers\":[],\"tools\":0}");return;}
            if(path=="/health" || path=="/settings"){e.Response=Json("{}");return;}
        } catch(IOException){} catch(UnauthorizedAccessException){} catch(ArgumentException){}
        e.Response=Reply(Encoding.UTF8.GetBytes(path=="/" ? "未找到监控页面，请选择完整的推理引擎目录。" : ""),
            "text/plain; charset=utf-8",404);
    }
}
