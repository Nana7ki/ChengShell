using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace ChengShell.Native;

internal static class ToastXml
{
    internal static Notice? Parse(string? id,byte[] data)
    {
        if(data.Length is 0 or >1024*1024) return null;
        try
        {
            using var stream=new MemoryStream(data,false);
            var encoding=data.AsSpan().StartsWith("<\0"u8) ? Encoding.Unicode :
                data.AsSpan().StartsWith("\0<"u8) ? Encoding.BigEndianUnicode : Encoding.UTF8;
            using var text=new StreamReader(stream,encoding,true);
            string xml=text.ReadToEnd().TrimEnd('\0').Trim();
            using var reader=XmlReader.Create(new StringReader(xml),new XmlReaderSettings
            {
                DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=1024*1024
            });
            var root=XElement.Load(reader);
            if(root.Name.LocalName!="toast") return null;
            var bindings=root.Elements().Where(e=>e.Name.LocalName=="visual")
                .SelectMany(e=>e.Elements()).Where(e=>e.Name.LocalName=="binding")
                .OrderByDescending(e=>(string?)e.Attribute("template")=="ToastGeneric");
            foreach(var binding in bindings)
            {
                var parts=binding.Descendants().Where(e=>e.Name.LocalName=="text" &&
                    (string?)e.Attribute("placement")!="attribution").Select(e=>e.Value).ToArray();
                if(parts.Any(t=>!string.IsNullOrWhiteSpace(t)))
                    return FromText(Notice.Identify(id)??Source.System,parts);
            }
            return null;
        }
        catch(XmlException) { return null; }
    }

    internal static Notice FromText(Source source,IEnumerable<string> lines)
    {
        var parts=lines.Select(t=>t.Trim().ReplaceLineEndings("\n")).ToArray();
        var title=parts.FirstOrDefault();
        var body=string.Join("\n",parts.Skip(1).Where(t=>t.Length>0));
        return new(source,Channel.Toast,string.IsNullOrWhiteSpace(title) ? "新通知" : Preview(title,120),
            body.Length==0 ? "点击查看详情" : Preview(body));
    }

    internal static string Preview(string value,int limit=320)
    {
        if(value.Length<=limit) return value;
        if(char.IsHighSurrogate(value[limit-1])) limit--;
        return value[..limit]+"…";
    }
}

internal sealed class WpnFeed : IDisposable
{
    readonly object gate=new();
    readonly Action<Notice> send;
    readonly string path;
    readonly Timer timer;
    FileSystemWatcher? watcher;
    HashSet<WpnSnapshot.Key>? cursor;
    bool disposed,dirty=true;
    long nextSync;
    string status="wpndatabase 只读待检测";
    internal string Status=>Volatile.Read(ref status);
    internal volatile bool IncludeSystemNotifications;
    internal volatile bool Receiving;

    internal WpnFeed(string path,Action<Notice> send)
    {
        this.path=path;
        this.send=send;
        timer=new Timer(_=>Poll());
    }

    internal string Start()
    {
        lock(gate)
        {
            if(!disposed) { dirty=true; Poll(); }
            return Status;
        }
    }

    void Changed(object sender,FileSystemEventArgs args)
    {
        lock(gate)
        {
            if(disposed || dirty) return;
            dirty=true;
            // Coalesce a write burst without pushing the deadline forward.
            timer.Change(12,Timeout.Infinite);
        }
    }

    void Watch()
    {
        if(watcher!=null) return;
        FileSystemWatcher? candidate=null;
        try
        {
            candidate=new FileSystemWatcher(Path.GetDirectoryName(path)!,Path.GetFileName(path)+"*")
                { NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.FileName };
            candidate.Created+=Changed;
            candidate.Changed+=Changed;
            candidate.Deleted+=Changed;
            candidate.Renamed+=Changed;
            candidate.Error+=(_,_)=>{
                lock(gate)
                {
                    if(disposed || watcher!=candidate) return;
                    watcher.Dispose();
                    watcher=null;
                    dirty=true;
                    timer.Change(100,Timeout.Infinite);
                }
            };
            candidate.EnableRaisingEvents=true;
            watcher=candidate;
        }
        catch(Exception e) when(e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            candidate?.Dispose();
        }
    }

    void Poll()
    {
        lock(gate)
        {
            if(disposed) return;
            int delay=1000;
            try
            {
                Watch();
                if(!dirty && Environment.TickCount64<nextSync) return;
                var batch=WpnSnapshot.Query(WpnSnapshot.Capture(path),cursor);
                cursor=batch.Keys;
                dirty=false;
                nextSync=Environment.TickCount64+(watcher==null ? 500 : 15000);
                delay=watcher==null ? 500 : 15000;
                Receiving=true;
                status=watcher==null ? "wpndatabase 只读轮询中" : "wpndatabase 只读监听中";
                // The current island only has brand/render and focus routes for four apps.
                foreach(var notice in batch.Notices)
                    if(!disposed && (notice.Source!=Source.System || IncludeSystemNotifications)) send(notice);
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException
                or EntryPointNotFoundException or DllNotFoundException or System.ComponentModel.Win32Exception)
            {
                dirty=true;
                Receiving=false;
                status=$"wpndatabase 只读重试中 ({e.GetType().Name})";
                delay=cursor==null ? 1500 : 200;
            }
            finally { if(!disposed) timer.Change(delay,Timeout.Infinite); }
        }
    }

    public void Dispose()
    {
        lock(gate)
        {
            disposed=true;
            timer.Dispose();
            watcher?.Dispose();
            status="wpndatabase 已停止";
        }
    }
}

public sealed class ToastFeed(Action<Notice> send) : IDisposable
{
    readonly WpnFeed database=new(WpnSnapshot.SystemPath,send);
    UserNotificationListener? listener;
    bool disposed;
    string apiStatus="待检测";
    public bool Receiving=>!disposed && (database.Receiving || listener!=null);
    public string Status=>$"{database.Status} · WinRT {apiStatus}";
    public bool IncludeSystemNotifications
    {
        get=>database.IncludeSystemNotifications;
        set=>database.IncludeSystemNotifications=value;
    }

    public async Task<string> Check(bool request)
    {
        if(disposed) return Status;
        var ready=Task.Run(database.Start);
        try
        {
            var api=UserNotificationListener.Current;
            var access=request ? await api.RequestAccessAsync() : api.GetAccessStatus();
            if(access!=UserNotificationListenerAccessStatus.Allowed)
            {
                Detach();
                apiStatus=access==UserNotificationListenerAccessStatus.Denied ? "权限已拒绝" : "待授权";
            }
            else if(!disposed)
            {
                if(listener==null)
                {
                    api.NotificationChanged+=Changed;
                    listener=api;
                }
                apiStatus="已监听";
            }
        }
        catch(Exception e) { Detach(); apiStatus=$"不可用 0x{e.HResult:X}"; }
        await ready;
        return Status;
    }
    void Changed(UserNotificationListener sender,UserNotificationChangedEventArgs args)
    {
        if(disposed || args.ChangeKind!=UserNotificationChangedKind.Added) return;
        try
        {
            var n=sender.GetNotification(args.UserNotificationId);
            if(n==null) return;
            var id=n.AppInfo.AppUserModelId;
            var source=Notice.Identify(id);
            if(source==null && !Notice.IsAuxiliaryId(id)) source=Notice.Identify(n.AppInfo.DisplayInfo.DisplayName);
            if(source==null && !IncludeSystemNotifications) return;
            var parts=n.Notification.Visual.GetBinding(KnownNotificationBindings.ToastGeneric)?
                .GetTextElements().Select(x=>x.Text).ToArray()??[];
            if(parts.Any(t=>!string.IsNullOrWhiteSpace(t))) send(ToastXml.FromText(source??Source.System,parts));
        }
        catch(Exception) { /* notification removed or access revoked during read */ }
    }
    void Detach()
    {
        try { if(listener!=null) listener.NotificationChanged-=Changed; }
        catch(COMException) { /* listener already disconnected */ }
        listener=null;
    }
    public void Dispose()
    {
        disposed=true;
        database.Dispose();
        Detach();
    }
}

public sealed class SessionFeed : IDisposable
{
    readonly List<FileSystemWatcher> watchers=[];
    readonly Dictionary<string,long> offsets=new(StringComparer.OrdinalIgnoreCase);
    readonly HashSet<string> pending=new(StringComparer.OrdinalIgnoreCase);
    readonly Action<Notice> send;
    readonly object gate=new();
    bool disposed;
    volatile bool codexActive;
    readonly int debounceMs;
    readonly Timer timer;
    readonly Dictionary<string,(Notice Item,long Due)> candidates=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string,Guid> sessions=new(StringComparer.OrdinalIgnoreCase);
    public string Status=>$"Codex {(codexActive?"终态监听中":"未连接")} · AGY 走系统通知 · HSHELL_FLASH {(Windows.FlashActive?"监听中":"未连接")}";

    public SessionFeed(Action<Notice> callback) : this(callback,
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),".codex","sessions"),"") { }

    internal SessionFeed(Action<Notice> callback,string codexRoot,string agyRoot)
        : this(callback,codexRoot,agyRoot,5000) { }

    internal SessionFeed(Action<Notice> callback,string codexRoot,string agyRoot,int debounceMs)
    {
        send=callback;
        this.debounceMs=Math.Max(1,debounceMs);
        timer=new Timer(_=>Flush());
        codexActive=Watch(codexRoot,"rollout-*.jsonl");
    }

    // Independent fixed windows. Paths remain in this process, never in the bridge.
    void Queue(string file,Notice item)
    {
        long now=Environment.TickCount64;
        if(!sessions.TryGetValue(file,out var session)) sessions[file]=session=Guid.NewGuid();
        long due=now+debounceMs;
        if(candidates.TryGetValue(file,out var pendingItem))
        {
            if(pendingItem.Item.Priority>item.Priority) return;
            due=pendingItem.Due;
        }
        candidates[file]=(item with {Session=session,ObservedAt=now},due);
        Schedule();
    }
    void Schedule()
    {
        if(candidates.Count!=0)
            timer.Change(Math.Max(0,candidates.Values.Min(x=>x.Due)-Environment.TickCount64),Timeout.Infinite);
    }
    void Flush()
    {
        lock(gate)
        {
            if(disposed) return;
            var now=Environment.TickCount64;
            foreach(var (file,entry) in candidates.Where(x=>x.Value.Due<=now).ToArray())
            {
                candidates.Remove(file);
                send(entry.Item);
            }
            Schedule();
        }
    }

    bool Watch(string path,string filter)
    {
        if(!Directory.Exists(path)) return false;
        FileSystemWatcher? fs=null;
        try
        {
            fs=new FileSystemWatcher(path,filter) { IncludeSubdirectories=true,
                NotifyFilter=NotifyFilters.LastWrite|NotifyFilters.Size|NotifyFilters.FileName };
            fs.Created+=Changed;
            fs.Changed+=Changed;
            fs.Renamed+=Changed;
            fs.Deleted+=(_,e)=>{ lock(gate) { offsets.Remove(e.FullPath); sessions.Remove(e.FullPath); } };
            fs.Error+=(_,_)=>{ codexActive=false; };
            lock(gate)
            {
                var opts=new EnumerationOptions { RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint };
                foreach(var f in new DirectoryInfo(path).EnumerateFiles(filter,opts)) offsets[f.FullName]=f.Length;
                fs.EnableRaisingEvents=true;
                watchers.Add(fs);
            }
            return true;
            void Changed(object s,FileSystemEventArgs e)
            {
                lock(gate)
                    if(!disposed && pending.Add(e.FullPath)) _=ReadChanged(e.FullPath);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            fs?.Dispose();
            return false;
        }
    }
    async Task ReadChanged(string file)
    {
        // File creation often precedes the first write. Coalesce those callbacks
        // and retry short exclusive opens without blocking the watcher thread.
        for(int attempt=0;attempt<6;attempt++)
        {
            await Task.Delay(15<<attempt).ConfigureAwait(false);
            lock(gate)
            {
                if(disposed) return;
                bool retry=false;
                try
                {
                    if((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0) return;
                    Tail(file);
                    return;
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException) { retry=attempt<5; }
                finally { if(!retry) pending.Remove(file); }
            }
        }
    }
    static FileStream Shared(string file)=>new(file,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
    void Tail(string file)
    {
        using var stream=Shared(file);
        long length=stream.Length,pos=offsets.GetValueOrDefault(file);
        if(pos>length) pos=0;
        stream.Position=Math.Max(pos,length-1024*1024);
        var buf=new byte[length-stream.Position];
        stream.ReadExactly(buf);
        int start=0;
        for(int i=0;i<buf.Length;i++)
        {
            if(buf[i]!=10) continue;
            if(Parse(buf.AsMemory(start,i-start)) is {} item) Queue(file,item);
            start=i+1;
        }
        // Retain partial UTF-8 / JSON until the next newline.
        offsets[file]=length-buf.Length+start;
    }

    internal static Notice? Parse(ReadOnlyMemory<byte> line)
    {
        try
        {
            using var doc=JsonDocument.Parse(line);
            var root=doc.RootElement;
            if(root.ValueKind!=JsonValueKind.Object) return null;
            var payload=root.TryGetProperty("payload",out var p) ? p : root;
            if(payload.ValueKind!=JsonValueKind.Object) return null;
            string? Field(string key)=>payload.TryGetProperty(key,out var v) && v.ValueKind==JsonValueKind.String &&
                !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString()!.Trim() : null;
            string? kind=Field("type");
            if(kind==null && root.TryGetProperty("type",out var type) && type.ValueKind==JsonValueKind.String)
                kind=type.GetString();
            string? label=kind switch
            {
                "task_complete" or "turn_complete"=>"已完成回复",
                "turn_aborted"=>"任务已中止",
                "approval_required" or "exec_approval_request" or "apply_patch_approval_request" or "request_user_input"=>"等待你的确认",
                "turn_failed"=>"任务发生错误",
                _=>null
            };
            if(label==null) return null;
            // Do not expose command arguments, tool output or raw event JSON.
            string summary=Field("last_agent_message")??Field("summary")??Field("reason")??
                Field("message")??Field("question")??"点击返回会话";
            return new(Source.Codex,Channel.Session,label,ToastXml.Preview(summary),0,label=="已完成回复" ? 0 : 2);
        }
        catch(JsonException) { return null; }
    }
    public void Dispose()
    {
        lock(gate)
        {
            disposed=true;
            codexActive=false;
            timer.Dispose();
            candidates.Clear();
            sessions.Clear();
            pending.Clear();
            foreach(var fs in watchers) fs.Dispose();
        }
    }
}
