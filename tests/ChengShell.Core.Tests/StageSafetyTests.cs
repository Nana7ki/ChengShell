using ChengShell.Native;
using Xunit;

namespace ChengShell.Core.Tests;

public class StageSafetyTests
{
    [Fact]
    public void MissingWindowDoesNotPassGeometryVerification()
    {
        var rect = new StageRect(350, 65, 1897, 1177);
        Assert.False(WindowArranger.MatchesSlot(0, rect));
        Assert.False(WindowArranger.IsWithinSlot(0, rect));
    }

    [Fact]
    public void ClosedCardsLeaveRecentOrderEvenWhenTheWindowCountStaysConstant()
    {
        static StageWindowInfo W(long i) => new(i, i, "Test", "", "", null, i == 1, false);
        var order = new StageOrder();
        order.Touch(3, 3);
        order.Build([W(1), W(2), W(4)]);
        var result = order.Build([W(1), W(2), W(3)]);
        Assert.Equal(2, result.Cards.First().Id);
    }
    [Theory]
    [InlineData(0x16CF0000, 0x50100, "WinForms", false, true, false, true)]
    [InlineData(0x14C70000, 0x200100, "Chrome_WidgetWin_1", false, true, false, true)]
    [InlineData(0x16C80000, 0x50101, "WinForms", false, true, false, false)]
    [InlineData(0x16C90000, 0, "Fixed", false, true, false, false)]
    [InlineData(0x16CF0000, 0, "#32770", false, true, false, false)]
    [InlineData(0x16CF0000, 0, "App", true, true, false, false)]
    [InlineData(0x16CF0000, 0, "App", false, true, true, false)]
    [InlineData(0x16CF0000, 0, "App", false, false, false, false)]
    [InlineData(0x16CF0000, 8, "Overlay", false, true, false, false)]
    [InlineData(0x16CF0000, 0x80, "Tool", false, true, false, false)]
    [InlineData(0x16CF0000, 0x08000000, "Passive", false, true, false, false)]
    [InlineData(0x56CF0000, 0, "Child", false, true, false, false)]
    public void JoiningRequiresARegularPrimaryWindow(int style, int exStyle, string cls,
        bool owned, bool primary, bool elevated, bool expected) =>
        Assert.Equal(expected, StageAccess.Eligible(style, exStyle, cls, owned, primary, elevated));

    [Fact]
    public void GroupOrderAndIdentitySurviveFocusChangesButNeverHandleReuse()
    {
        StageKey[] members = [new(100, 1), new(200, 2)];
        var group = new StageGroup(members);
        members[0] = new(100, 3);
        Assert.True(group.Contains(new(100, 1)));
        Assert.False(group.Contains(members[0]));
        Assert.Throws<ArgumentException>(() => new StageGroup(new(10,1), new(10,1)));
        Assert.Throws<ArgumentException>(() => new StageGroup(new(10,1), new(0,0)));
        Assert.Throws<ArgumentException>(() => new StageGroup(new StageKey(10,1)));
    }

    [Theory]
    [InlineData(false, 92, false, false, false, StageGroupDecision.Wait)]
    [InlineData(false, 340, false, true, true, StageGroupDecision.Leave)]
    [InlineData(false, 120, true, true, true, StageGroupDecision.Keep)]
    [InlineData(false, 100, true, false, false, StageGroupDecision.Leave)]
    [InlineData(true, 400, false, false, false, StageGroupDecision.Wait)]
    [InlineData(true, 950, true, true, true, StageGroupDecision.Reflow)]
    [InlineData(true, 950, true, false, true, StageGroupDecision.Reconcile)]
    [InlineData(true, 260, true, false, false, StageGroupDecision.Leave)]
    [InlineData(true, 1200, true, false, false, StageGroupDecision.Leave)]
    [InlineData(true, 1100, false, true, true, StageGroupDecision.Leave)]
    public void ShowDesktopIsNotAnIndividualMinimizeOrAnExplicitFocusChange(bool returning,
        long elapsed, bool allVisible, bool memberFocused, bool canRestoreFocus, StageGroupDecision decision)
    {
        Assert.Equal(decision,StageGroup.Decide(returning,elapsed,allVisible,memberFocused,canRestoreFocus));
    }

    [Fact]
    public void DesktopReturnNeverTakesFocusAfterNewInputOrHandleReuse()
    {
        var group=new StageGroup(new(40,1),new(42,2));
        Assert.True(group.CanReturnTo(new(42,2),true,100,100));
        Assert.False(group.CanReturnTo(new(42,2),true,100,101));
        Assert.False(group.CanReturnTo(new(42,2),false,100,100));
        Assert.False(group.CanReturnTo(new(42,3),true,100,100));
        Assert.False(group.CanReturnTo(new(42,2),true,null,null));
        Assert.False(group.CanReturnTo(new(42,2),true,uint.MaxValue,0));
    }

    [Fact]
    public void ReturningToAGroupUsesTheExactLastEditorWithoutReorderingPanes()
    {
        StageKey a=new(8,2), b=new(9,3), c=new(10,4);
        var trio=new StageGroup(a,b,c);
        Assert.Equal(c,trio.ResumeTarget(c));
        Assert.Equal(b,trio.ResumeTarget(b));
        Assert.Equal(a,trio.ResumeTarget(null));
        Assert.Equal(a,trio.ResumeTarget(new(9,12)));
        Assert.True(trio.SuggestReturn(c,new(11,5)));
        Assert.False(trio.SuggestReturn(c,a));
        Assert.False(trio.SuggestReturn(null,b));
        Assert.False(trio.SuggestReturn(new(10,6),new(11,5)));
        Assert.False(trio.SuggestReturn(a,null));
        Assert.True(trio.Matches([a,b,c]));
        Assert.False(trio.Matches([a,c,b]));
        Assert.False(trio.Matches([a,b]));
        Assert.False(trio.Matches([a,b,new(10,5)]));
    }

    [Fact]
    public void OnlyTheExactActivePairCanGainAThirdPane()
    {
        StageKey first = new(101,2), second = new(102,3), extra = new(103,4);
        var pair = new StageGroup(first,second);
        Assert.Null(pair.WithThird([second,first],extra));
        Assert.Null(pair.WithThird([first,new(102,4)],extra));
        Assert.Null(pair.WithThird([first,second],new(102,5)));
        Assert.Null(pair.WithThird([first,second],default));
        Assert.Throws<ArgumentException>(() => new StageGroup(first,new(101,9)));
        var trio = pair.WithThird([first,second],extra)!;
        Assert.Equal(new[]{first,second},pair.Members);
        Assert.Equal(new[]{first,second,extra},trio.Members);
        Assert.Null(trio.WithThird([first,second],new(104,5)));
        foreach(int left in new[]{23,350})
        {
            var area=new StageRect(left,65,1897,1177);
            var initial=pair.Arrange(area,10)!;
            var added=trio.Arrange(area,10)!;
            Assert.Equal(initial[0],added[0]);
            Assert.Equal(initial[1].Left,added[1].Left);
            Assert.Equal(initial[1].Right,added[2].Right);
            Assert.Equal(10,added[2].Top-added[1].Bottom);
        }
    }

    [Fact]
    public void NativeMinimumWidthsRedistributeInsteadOfOverlapping()
    {
        var pair = new StageGroup(new(100, 1), new(200, 2));
        var area = new StageRect(350,65,1897,1177);
        var original = pair.Arrange(area, 8)!;
        var expected = StageLayout.SplitTwo(area);
        Assert.Equal(expected.Primary, original[0]);
        Assert.Equal(expected.Secondary, original[1]);
        var constrained = pair.Arrange(area, 8, [(380,400),(913,450)])!;
        Assert.Equal(913, constrained[1].Width);
        Assert.Equal(8, constrained[1].Left - constrained[0].Right);
        Assert.Equal(area.Right, constrained[1].Right);
        Assert.Null(pair.Arrange(area, 8, [(900,400),(913,450)]));
        Assert.Null(pair.Arrange(area, 8, [(270,1200),(320,450)]));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1.25)]
    [InlineData(1.5)]
    [InlineData(2)]
    public void ThreeWindowsRestoreAgainstTheCurrentScaleAndSide(double scale)
    {
        var trio = new StageGroup(new(100, 1), new(200, 2), new(300,3));
        foreach (bool right in new[]{false,true})
        {
            var area = StageBoxMetrics.Compute(1920,1200,scale,252,right,true,48).MainSlot;
            int gap = StageBoxMetrics.ScaleDip(8, scale);
            var rects = trio.Arrange(area, gap, [(400,460),(350,280),(420,610)])!;
            Assert.Equal(610, rects[2].Height);
            Assert.Equal(area.Bottom, rects[2].Bottom);
            Assert.Equal(area.Right, rects[1].Right);
            Assert.Equal(area.Left, rects[0].Left);
            Assert.Equal(rects[1].Left, rects[0].Right + gap);
            Assert.Equal(rects[1].Bottom + gap, rects[2].Top);
            Assert.Null(trio.Arrange(area, gap, [(380,400),(480,790),(450,600)]));
        }
    }

    [Theory]
    [InlineData(1, false, 18, 280, 52, 1182)]
    [InlineData(1.25, false, 23, 350, 65, 1177)]
    [InlineData(1.25, true, 23, 350, 65, 1082)]
    [InlineData(1.5, true, 27, 420, 78, 1059)]
    [InlineData(1.75, false, 32, 490, 91, 1168)]
    [InlineData(2, false, 36, 560, 104, 1164)]
    public void WideStageKeepsTheOriginalBoxAndRestoresTheExactPair(
        double scale, bool fixedDock, int margin, int reserved, int top, int bottom)
    {
        var group = new StageGroup(new(100, 1), new(200, 2));
        int gap = (int)Math.Ceiling(8 * scale);
        foreach (bool right in new[]{false,true})
        {
            StageBoxGeometry Measure(bool wide) =>
                StageBoxMetrics.Compute(1920,1200,scale,252,right,!fixedDock,48,wide);
            var normal = Measure(false);
            var wide = Measure(true);
            Assert.Equal(normal.OuterBox, wide.OuterBox);
            Assert.Equal(0,wide.RailRect.Width);
            Assert.Equal(18,wide.WorkLeftDip);
            Assert.Equal(18,wide.WorkRightDip);
            Assert.Equal(new StageRect(margin,top,1920-margin,bottom),wide.MainSlot);
            Assert.Equal(new StageRect(right ? margin : reserved,top,
                1920-(right ? reserved : margin),bottom),normal.MainSlot);
            var before = group.Arrange(normal.MainSlot,gap)!;
            var after = group.Arrange(wide.MainSlot,gap)!;
            Assert.Equal(margin,after[0].Left);
            Assert.Equal(gap,after[1].Left-after[0].Right);
            Assert.Equal(1920-margin,after[1].Right);
            Assert.All(after,(pane,index)=>Assert.True(pane.Width>before[index].Width));
            Assert.Equal(normal,Measure(false));
            Assert.Equal(before,group.Arrange(Measure(false).MainSlot,gap));
        }
    }

    [Theory]
    [InlineData(96)]
    [InlineData(120)]
    [InlineData(144)]
    [InlineData(192)]
    public void EmergencyRecoveryRecognizesAFullWidthStage(uint dpi)
    {
        int Px(int value)=>(int)Math.Ceiling(value*dpi/96d);
        var notch=new Taskbar.Rect {Left=Px(18),Top=Px(52),Right=1920-Px(18),Bottom=1200-Px(18)};
        Assert.True(Taskbar.IsContaminatedStageArea(notch,1920,1200,dpi));
        notch.Left=0;
        Assert.False(Taskbar.IsContaminatedStageArea(notch,1920,1200,dpi));
    }
}
