using System.Globalization;

namespace ChengShell.Core;

// One immutable table for one application scan. Only the two catalog views
// receive it. References carry no file names or paths and never open files.
public sealed class CatalogIcons
{
    readonly Dictionary<string,string> references=new(StringComparer.Ordinal);
    readonly List<string> images=[];
    public int Count=>images.Count;

    public CatalogIcons(IEnumerable<string> source)
    {
        foreach(string png in source)
        {
            if(!png.StartsWith("data:image/png;base64,",StringComparison.Ordinal) ||
                references.ContainsKey(png)) continue;
            images.Add(png);
            references.Add(png,"icon:"+images.Count.ToString(CultureInfo.InvariantCulture));
        }
    }

    // Window-specific icons that are not in the installed catalog can still
    // be sent directly in a small result set.
    public string Reference(string image)=>references.GetValueOrDefault(image,image);
    public string? Lookup(int id)=>id>0 && id<=images.Count ? images[id-1] : null;
}
