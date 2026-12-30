using System.Text;
using System.Text.Json.Nodes;

namespace ChengShell.Host;

internal sealed record QuotaSource(string Root,string Node)
{
    internal static QuotaSource? Resolve(string data,Func<string,string?> get)
    {
        try
        {
            string? root=get("CHENGSHELL_QUOTA_ROOT"),node=get("CHENGSHELL_NODE");
            var file=Path.Combine(data,"quota-source.json");
            if(!File.Exists(file)) file=Path.Combine(data,"..",".local","quota-source.json");
            if((string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(node)) && File.Exists(file))
            {
                var config=JsonNode.Parse(File.ReadAllText(file,Encoding.UTF8));
                if(string.IsNullOrWhiteSpace(root)) root=(string?)config?["root"];
                if(string.IsNullOrWhiteSpace(node)) node=(string?)config?["node"];
            }
            if(string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root) ||
                !Directory.Exists(Path.Combine(root,"electron","providers")) ||
                !File.Exists(Path.Combine(root,"config","providers.json"))) return null;
            if(string.IsNullOrWhiteSpace(node))
                node=(get("PATH")??"").Split(Path.PathSeparator)
                    .Select(dir=>dir.Trim().Trim('"')).Where(Path.IsPathFullyQualified)
                    .Select(dir=>Path.Combine(dir,"node.exe")).FirstOrDefault(File.Exists);
            if(node==null || !Path.IsPathFullyQualified(node) || !File.Exists(node)) return null;
            return new(Path.GetFullPath(root),Path.GetFullPath(node));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or
            System.Text.Json.JsonException or InvalidOperationException or ArgumentException or FormatException)
        {
            return null;
        }
    }
}

sealed class QuotaBridge(string cachePath,Func<string,string?>? environment=null,Action<Exception>? log=null)
{
    readonly Lazy<QuotaSource?> source=new(()=>QuotaSource.Resolve(
        Path.GetDirectoryName(cachePath)!,environment??Environment.GetEnvironmentVariable));
    static JsonObject Empty()=>new(){["items"]=new JsonArray(),["configured"]=false};
    readonly SemaphoreSlim gate=new(1,1);
    JsonNode? latest;

    // Validate cached data as well as fresh output. Error text never reaches the card.
    internal static JsonNode? ReadSummary(string json)
    {
        try
        {
            var summary=JsonNode.Parse(json);
            if(summary?["items"] is not JsonArray items) return null;
            foreach(var item in items)
                if(item is not JsonObject || item["id"] is not JsonValue id || !id.TryGetValue<string>(out _))
                    return null;
            return ContainsPath(summary) ? null : summary;
        }
        catch(Exception ex) when(ex is System.Text.Json.JsonException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
    static bool ContainsPath(JsonNode? node)=>node switch
    {
        JsonObject o=>o.Any(pair=>HasPath(pair.Key) || ContainsPath(pair.Value)),
        JsonArray a=>a.Any(ContainsPath),
        JsonValue v when v.TryGetValue<string>(out var value)=>HasPath(value),
        _=>false
    };
    static bool HasPath(string value)=>value.Contains('\\') || value.Contains(":/",StringComparison.Ordinal)
        || value.StartsWith('/') || value.Contains("/Users/",StringComparison.OrdinalIgnoreCase);

    public JsonNode? Cached()
    {
        if(source.Value==null) return Empty();
        if(latest!=null) return latest;
        try
        {
            if(File.Exists(cachePath))
                latest=ReadSummary(File.ReadAllText(cachePath,Encoding.UTF8));
        }
        catch(Exception) { }
        return latest;
    }

    public async Task<JsonNode?> RefreshAsync(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(source.Value is not {} selected) return Empty();
        if(!await gate.WaitAsync(0,ct)) return Cached();
        try
        {
            const string script="""
                const fs=require('fs'),path=require('path');
                const root=process.argv[1];
                const {adapters}=require(path.join(root,'electron','providers'));
                const cfg=JSON.parse(fs.readFileSync(path.join(root,'config','providers.json'),'utf8'));
                Promise.all(adapters.map(a=>a.fetchStatus(cfg[a.id]||{},{}).catch(()=>({id:a.id,name:a.name,state:'error'}))))
                  .then(items=>process.stdout.write(JSON.stringify({
                    updatedAt:new Date().toISOString(),
                    items:items.map(r=>({
                      id:r.id,name:r.name,state:r.state||'unknown',plan:r.plan||'',
                      primary:r.primary||null,progress:typeof r.progress==='number'?r.progress:null,
                      renewal:r.renewal||null,details:Array.isArray(r.details)?r.details.slice(0,6):[],
                      message:r.state==='error'?'查询异常':null
                    }))
                  })))
                  .catch(()=>process.exit(1));
                """;
            var psi=new System.Diagnostics.ProcessStartInfo(selected.Node)
            {
                UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardOutput=true,RedirectStandardError=true,
                StandardOutputEncoding=Encoding.UTF8,StandardErrorEncoding=Encoding.UTF8
            };
            psi.ArgumentList.Add("-e");
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add(selected.Root);
            ct.ThrowIfCancellationRequested();
            using var proc=System.Diagnostics.Process.Start(psi);
            if(proc==null) return Cached();
            using var timeout=CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            // Dispose alone only closes the process handle. Stop this specific
            // child even when the WPF dispatcher is already shutting down.
            using var stop=timeout.Token.Register(()=>{
                try { if(!proc.HasExited) proc.Kill(entireProcessTree:true); }
                catch(InvalidOperationException) { }
                catch(System.ComponentModel.Win32Exception e) { log?.Invoke(e); }
            });
            var stdoutTask=proc.StandardOutput.ReadToEndAsync(timeout.Token);
            var drain=proc.StandardError.BaseStream.CopyToAsync(Stream.Null,timeout.Token);
            await Task.WhenAll(stdoutTask,drain,proc.WaitForExitAsync(timeout.Token)).ConfigureAwait(false);
            var stdout=await stdoutTask.ConfigureAwait(false);
            timeout.Token.ThrowIfCancellationRequested();
            if(proc.ExitCode==0 && !string.IsNullOrWhiteSpace(stdout))
            {
                var parsed=ReadSummary(stdout);
                if(parsed?["items"] is JsonArray)
                {
                    latest=parsed;
                    try
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(cachePath)!);
                        File.WriteAllText(cachePath,stdout,Encoding.UTF8);
                    }
                    catch(IOException) { }
                    return latest;
                }
            }
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested) { return null; }
        catch(Exception e) { log?.Invoke(e); }
        finally { gate.Release(); }
        return Cached();
    }
}
