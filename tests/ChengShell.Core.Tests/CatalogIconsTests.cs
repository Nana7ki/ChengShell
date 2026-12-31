using ChengShell.Core;
using Xunit;

namespace ChengShell.Core.Tests;

public class CatalogIconsTests
{
    const string Png = "data:image/png;base64,";
    [Fact]
    public void OnlyRegisteredImagesCanBeReadAndIdenticalImagesShareOneReference()
    {
        string original=Png+"AQID";
        var table=new CatalogIcons([original,new string(original.ToCharArray()),"",Png+"BAUG"]);
        Assert.Equal(2,table.Count);
        Assert.Equal("icon:1",table.Reference(original));
        Assert.Equal("icon:2",table.Reference(Png+"BAUG"));
        Assert.Equal(original,table.Lookup(1));
        Assert.Null(table.Lookup(0));
        Assert.Null(table.Lookup(-1));
        Assert.Null(table.Lookup(int.MaxValue));
        Assert.Equal("",table.Reference(""));
        Assert.Equal(Png+"BwgJ",table.Reference(Png+"BwgJ"));
    }

    [Fact]
    public void IndexPayloadDoesNotScaleWithTheSizeOfAppImages()
    {
        var images=Enumerable.Range(0,160)
            .Select(i=>Png+Convert.ToBase64String(Enumerable.Repeat((byte)i,32000).ToArray())).ToArray();
        var icons=new CatalogIcons(images);
        Assert.Equal(images.Length,icons.Count);
        var refs=images.Select(icons.Reference).ToArray();
        Assert.True(refs.Sum(r=>r.Length)<1500);
        Assert.Equal(images,Enumerable.Range(1,images.Length).Select(icons.Lookup));
        Assert.DoesNotContain(refs,r=>r.Contains("base64",StringComparison.Ordinal));
    }
}
