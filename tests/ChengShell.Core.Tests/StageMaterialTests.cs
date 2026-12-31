using System.Drawing;
using System.Drawing.Imaging;
using ChengShell.Core;
using ChengShell.Host;
using Xunit;

namespace ChengShell.Core.Tests;

public sealed class StageMaterialTests
{
    static Bitmap Surface(Color color, bool dark, bool withWallpaper=true, int w=1920, int h=1200)
    {
        using var small=new Bitmap(360,225,PixelFormat.Format32bppArgb);
        using(var src=Graphics.FromImage(small)) src.Clear(color);
        var image=new Bitmap(w,h,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(image))
            StageMaterial.Paint(g,withWallpaper?small:null,w,h,new Rgb(114,100,208),dark,84);
        return image;
    }

    [Theory]
    [InlineData(false,true)]
    [InlineData(true,true)]
    [InlineData(false,false)]
    [InlineData(true,false)]
    public void EveryOuterPixelIsOpaqueAndNoInterpolationSeamIsVisible(bool dark,bool withWallpaper)
    {
        using var image=Surface(Color.FromArgb(162,98,169),dark,withWallpaper);
        int w=image.Width,h=image.Height;
        static int Delta(Color c,Color other) => Math.Max(Math.Abs(c.R-other.R),
            Math.Max(Math.Abs(c.G-other.G),Math.Abs(c.B-other.B)));
        void Edge(int x,int y,int ix,int iy)
        {
            var p=image.GetPixel(x,y);
            Assert.Equal(255,p.A);
            Assert.InRange(Delta(p,image.GetPixel(ix,iy)),0,4);
        }
        for(int d=0;d<4;d++)
        {
            for(int x=0;x<w;x++)
            {
                Edge(x,d,x,5);
                Edge(x,h-1-d,x,h-6);
            }
            for(int y=0;y<h;y++)
            {
                Edge(d,y,5,y);
                Edge(w-1-d,y,w-6,y);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ToneMappingRetainsTheWallpaperHueWithBothBrightAndDarkExtremes(bool dark)
    {
        Color Center(Color color)
        {
            using var bmp=Surface(color,dark,true,640,400);
            return bmp.GetPixel(320,200);
        }
        var ink=Center(Color.Black);
        var paper=Center(Color.White);
        var sea=Center(Color.FromArgb(60,176,220));
        var rose=Center(Color.FromArgb(220,116,80));
        Assert.True(sea.B>sea.R+35 && rose.R>rose.B+35);
        Assert.True(paper.R>ink.R+55);
        Assert.InRange((int)ink.R,dark?8:145,dark?38:205);
        Assert.InRange((int)paper.B,dark?64:232,dark?117:255);
    }
}
