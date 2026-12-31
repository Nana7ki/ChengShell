using System.Runtime.InteropServices;
using ChengShell.Native;
using Xunit;

namespace ChengShell.Core.Tests;

public class StagePrivacyTests
{
    [DllImport("user32",CharSet=CharSet.Unicode)]
    static extern nint CreateWindowEx(int ex,string cls,string title,int style,int x,int y,int width,int height,
        nint parent,nint menu,nint instance,nint param);
    [DllImport("user32")] static extern bool DestroyWindow(nint hwnd);
    [DllImport("user32")] static extern bool SetWindowDisplayAffinity(nint hwnd,uint affinity);
    [DllImport("user32")] static extern bool GetWindowDisplayAffinity(nint hwnd,out uint affinity);

    [Theory]
    [InlineData("main")]
    [InlineData("rail")]
    [InlineData("off-page group")]
    public void PermissionChecksIncludeTitlesOutsideTheVisibleCards(string exposure)
    {
        nint h=CreateWindowEx(0x08000080,"STATIC","Offscreen title check",
            unchecked((int)0x90800101),-24000,-24000,316,202,0,0,0,0);
        Assert.NotEqual(0,h);
        try
        {
            var card=new StageCard(h,1,"Editor","Document","",null,false,0);
            var tray=card with {Id=0,Instance=0,TrayOnly=true};
            var group=new Dictionary<StageKey,bool>();
            if(exposure=="off-page group") group[new(h,1)]=true;
            var state=new StageState(exposure=="main"?card:null,
                exposure=="rail"?[tray,card]:[tray],2,0,2);
            bool Changed()=>state.PreviewAccessChanged(group,id=>WindowSnapshots.CanPreview((nint)id));
            Assert.False(Changed());
            Assert.True(SetWindowDisplayAffinity(h,17));
            Assert.True(Changed());
            var blocked=card with {PreviewBlocked=true,Title=""};
            if(group.Count!=0) group[new(h,1)]=false;
            state=state with {Main=state.Main!=null?blocked:null,Cards=exposure=="rail"?[tray,blocked]:[tray]};
            Assert.False(Changed());
            Assert.True(SetWindowDisplayAffinity(h,0));
            Assert.True(Changed());
        }
        finally { DestroyWindow(h); }
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(17u)]
    public void AnAppCanWithdrawAPreviewWithoutChangingHandles(uint affinity)
    {
        // Only our own off-screen, non-activating test window. Never sample other applications.
        nint h=CreateWindowEx(0x08000080,"STATIC","Window preview control",
            unchecked((int)0x90800101),-24000,-24000,410,245,0,0,0,0);
        Assert.NotEqual(0,h);
        try
        {
            var frames=new WindowSnapshots();
            Assert.True(GetWindowDisplayAffinity(h,out var initial));
            Assert.Equal(0u,initial);
            var prior=frames.CaptureSingle(h,1);
            Assert.NotNull(prior);
            Assert.True(SetWindowDisplayAffinity(h,affinity));
            Assert.True(GetWindowDisplayAffinity(h,out var current));
            Assert.Equal(affinity,current);
            Assert.True(frames.CaptureSingle(h,1)==null,"A protected window must not return a cached frame.");
            Assert.True(frames.CaptureSingle(h,2)==null,"A protected window must not trigger a new capture.");
            Assert.True(SetWindowDisplayAffinity(h,0));
            Assert.NotNull(frames.CaptureSingle(h,1));
        }
        finally { DestroyWindow(h); }
    }
}
