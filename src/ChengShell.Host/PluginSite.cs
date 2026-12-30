using System.Text;

namespace ChengShell.Host;

// WebView2's folder mapping bypasses WebResourceRequested. Serve this view's
// two virtual origins ourselves so there is no unfiltered plugins/ fallback.
internal sealed class PluginSite
{
    const string Origin="https://plugins.chengshell.local";
    const string ShellOrigin="https://chengshell.local";
    public static string Entry(Plugin p)=>$"{Origin}/{p.Id}/{p.Entry}";
    public Dictionary<string,Plugin> Enabled {get;set;}=[];
    public static string Script(string name)
    {
        using var reader=new StreamReader(typeof(PluginSite).Assembly.GetManifestResourceStream($"ChengShell.Host.{name}.js")!);
        return reader.ReadToEnd();
    }
    static readonly string bootstrap="<!doctype html><meta charset=utf-8><script>"+Script("WidgetApi")+"</script>";
    readonly Dictionary<string,CoreWebView2Frame> frames=[];
    public async Task<string?> Inspect(string id,string script)=>
        frames.TryGetValue(id,out var frame)?await frame.ExecuteScriptAsync(script):null;

    public void Bind(CoreWebView2 browser,CoreWebView2Environment env,string root)
    {
        browser.Settings.AreDefaultScriptDialogsEnabled=false;
        browser.Settings.IsGeneralAutofillEnabled=false;
        browser.Settings.IsPasswordAutosaveEnabled=false;
        browser.LaunchingExternalUriScheme+=(_,e)=>e.Cancel=true;
        browser.FrameCreated+=(_,e)=>{
            var frame=e.Frame;
            string? id=null;
            frame.NavigationStarting+=(_,nav)=>{
                // Only a new, host-created frame may load an enabled entry.
                var plugin=Enabled.Values.FirstOrDefault(p=>Entry(p)==nav.Uri);
                if(id!=null || plugin==null || nav.IsRedirected) { nav.Cancel=true; return; }
                id=plugin.Id;
                frames[id]=frame;
            };
            frame.Destroyed+=(_,_)=>{
                if(id!=null && frames.GetValueOrDefault(id)==frame) frames.Remove(id);
            };
        };
        browser.AddWebResourceRequestedFilter("*",CoreWebView2WebResourceContext.All,CoreWebView2WebResourceRequestSourceKinds.All);
        browser.WebResourceRequested+=async (_,e)=>{
            var deferral=e.GetDeferral();
            try
            {
                var url=e.Request.Uri;
                var document=e.ResourceContext==CoreWebView2WebResourceContext.Document;
                if(e.Request.Method!="GET") throw new InvalidDataException();
                var uri=new Uri(url);
                var parts=uri.AbsolutePath.Split('/',3);
                if(parts.Length!=3 || uri.Query!="" || uri.Fragment!="") throw new InvalidDataException();
                string id=parts[1],path=parts[2],extra="";
                string mime=Path.GetExtension(path).ToLowerInvariant() switch
                {
                    ".html" when document=>"text/html; charset=utf-8",
                    ".js" when !document=>"text/javascript; charset=utf-8",
                    ".css" when !document=>"text/css; charset=utf-8",
                    ".svg" when !document=>"image/svg+xml",
                    ".png" when !document=>"image/png",
                    ".jpg" or ".jpeg" when !document=>"image/jpeg",
                    ".webp" when !document=>"image/webp",
                    ".woff2" when !document=>"font/woff2",
                    _=>throw new InvalidDataException()
                };
                bool shell=url==ShellOrigin+uri.AbsolutePath && id is "desktop-widgets" or "shared";
                if(!shell)
                {
                    if(url!=Origin+uri.AbsolutePath || !Enabled.TryGetValue(id,out var plugin) ||
                        document && url!=Entry(plugin)) throw new InvalidDataException();
                    var scope=$"{Origin}/{id}/";
                    // The opaque frame cannot read storage or a sibling widget.
                    extra="Content-Security-Policy: sandbox allow-scripts; default-src 'none'; base-uri 'none'; "+
                        $"frame-ancestors {ShellOrigin}; form-action 'none'; script-src 'unsafe-inline' {scope}; "+
                        $"style-src 'unsafe-inline' {scope}; img-src {scope} data:; font-src {scope}; "+
                        "connect-src 'none'; frame-src 'none'; worker-src 'none'; object-src 'none'\r\n"+
                        "Referrer-Policy: no-referrer\r\nX-DNS-Prefetch-Control: off\r\n"+
                        "Permissions-Policy: camera=(), microphone=(), geolocation=(), display-capture=(), payment=(), usb=()\r\n";
                    if(!document) extra+="Access-Control-Allow-Origin: null\r\n";
                }
                var directory=Path.Combine(root,shell?"web":"plugins");
                var bytes=await Task.Run(()=>Plugin.ReadResource(directory,id,path,document?1024*1024:4*1024*1024));
                if(document)
                {
                    var html=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF');
                    html=shell ? html.Replace("frame-src 'none'","frame-src "+Origin,StringComparison.Ordinal)
                               : bootstrap+html;
                    bytes=Encoding.UTF8.GetBytes(html);
                }
                e.Response=env.CreateWebResourceResponse(new MemoryStream(bytes),200,"OK",
                    $"Content-Type: {mime}\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\n"+extra);
            }
            catch(Exception ex)
            {
                if(ex is not InvalidDataException) Program.Log(ex);
                e.Response=env.CreateWebResourceResponse(null,403,"Forbidden","Cache-Control: no-store");
            }
            finally { deferral.Complete(); }
        };
    }
}
