namespace ChengShell.Core;

public sealed record WorkLink(string Path,bool Folder);

public static class Workspace
{
    public const int Limit=24;
    public const string Files="*.exe;*.lnk;*.pdf;*.doc;*.docx;*.xlsx;*.xls;*.ppt;*.pptx;*.txt;*.md;*.csv;*.png;*.jpg;*.jpeg;*.webp;*.zip;*.sln;*.code-workspace";
    static readonly HashSet<string> extensions=new(Files.Split(';').Select(s=>s[1..]),StringComparer.OrdinalIgnoreCase);

    public static WorkLink? Resolve(string? path)
    {
        if(string.IsNullOrWhiteSpace(path) || path.Length<3 || !char.IsAsciiLetter(path[0]) ||
            path[1]!=':' || path[2] is not ('\\' or '/') || path.AsSpan(2).Contains(':') || path.Any(char.IsControl)) return null;
        try
        {
            var full=Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            if(Directory.Exists(full)) return new(Path.GetFullPath(path),true);
            if(extensions.Contains(Path.GetExtension(full)) && File.Exists(full)) return new(full,false);
        }
        catch(Exception e) when(e is IOException or ArgumentException or NotSupportedException) { }
        return null;
    }
    public static WorkLink[] Normalize(IEnumerable<WorkLink> entries,IEnumerable<string> legacy)=>
        entries.Concat(legacy.Select(x=>new WorkLink(x,true)))
            .Where(x=>x!=null).Select(x=>Resolve(x.Path) is {} link && link.Folder==x.Folder?link:null)
            .OfType<WorkLink>().DistinctBy(x=>Path.TrimEndingDirectorySeparator(x.Path),StringComparer.OrdinalIgnoreCase).Take(Limit).ToArray();

    public static Settings Replace(Settings config,WorkLink[] items)=>config with
    {
        Workspace=items,Folders=items.Where(x=>x.Folder).Select(x=>x.Path).ToArray()
    };

    public static Settings Add(Settings config,IEnumerable<string> paths)
    {
        var seen=config.Workspace.Select(x=>Path.TrimEndingDirectorySeparator(x.Path)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var added=paths.Select(Resolve).OfType<WorkLink>().Where(x=>seen.Add(Path.TrimEndingDirectorySeparator(x.Path)))
            .Take(Math.Max(0,Limit-config.Workspace.Length)).ToArray();
        return added.Length==0?config:Replace(config,[..added,..config.Workspace]);
    }

    public static Settings Manage(Settings config,string path,bool remove)
    {
        var item=config.Workspace.FirstOrDefault(x=>x.Path==path);
        if(item==null) return config;
        var others=config.Workspace.Where(x=>x!=item);
        return Replace(config,remove?others.ToArray():[item,..others]);
    }
}
