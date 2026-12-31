using Xunit;

namespace ChengShell.Core.Tests;

public class StageModelTests
{
    [Fact]
    public void MruOrdersBackgroundWindowsAndExcludesMain()
    {
        var order = new StageOrder();
        var w1 = new StageWindowInfo(1, 1, "浏览器", "首页", "", null, Active: true, Minimized: false);
        var w2 = new StageWindowInfo(2, 2, "微信", "群聊", "", Source.Weixin, Active: false, Minimized: false);
        var w3 = new StageWindowInfo(3, 3, "QQ", "好友", "", Source.QQ, Active: false, Minimized: false);
        var w4 = new StageWindowInfo(4, 4, "终端", "shell", "", null, Active: false, Minimized: false);
        var w5 = new StageWindowInfo(5, 5, "记事本", "a.txt", "", null, Active: false, Minimized: false);
        var w6 = new StageWindowInfo(6, 6, "资源管理器", "文档", "", null, Active: false, Minimized: false);

        order.Touch(3, 3);
        order.Touch(2, 2);

        var state = order.Build([w1, w2, w3, w4, w5, w6]);
        Assert.Equal(1, state.Main?.Id);
        Assert.Equal(4, state.Cards.Length);
        Assert.Equal(2, state.Cards[0].Id);
        Assert.Equal(3, state.Cards[1].Id);
        Assert.Equal(1, state.OverflowCount);
        Assert.Equal(2, state.PageCount);

        var page2 = order.Build([w1, w2, w3, w4, w5, w6], page: 1);
        Assert.Single(page2.Cards);
        Assert.Equal(1, page2.Page);
    }

    [Fact]
    public void UnreadMessengerRisesFirstAndTrayFallbackSurfacesWhenClosed()
    {
        var order = new StageOrder();
        var main = new StageWindowInfo(10, 1, "浏览器", "工作区", "", null, Active: true, Minimized: false);
        var term = new StageWindowInfo(11, 2, "终端", "ps", "", null, Active: false, Minimized: false);

        var unread = new Dictionary<Source, int> { [Source.Weixin] = 3, [Source.QQ] = 1 };
        var meta = new Dictionary<Source, (string Name, string Icon)> { [Source.Weixin] = ("微信", "wx.png") };

        var state = order.Build([main, term], unread, meta);
        Assert.Equal(3, state.Cards.Length);
        Assert.True(state.Cards[0].TrayOnly);
        Assert.True(state.Cards[1].TrayOnly);
        Assert.Contains(state.Cards, c => c.Source == Source.Weixin && c.UnreadCount == 3 && c.Icon == "wx.png");
        Assert.Contains(state.Cards, c => c.Source == Source.QQ && c.UnreadCount == 1);
    }

    [Fact]
    public void SideRevealTriggersAtEdgeAndHoldsThroughProtection()
    {
        var reveal = new SideReveal();
        // Far from left edge: stays hidden
        Assert.False(reveal.Sample(100, false, 400, 400, 1920, 1080, 1.0, 216));
        // Touch left edge (x < 3 DIP): opens
        Assert.True(reveal.Sample(200, false, 1, 400, 1920, 1080, 1.0, 216));
        // Move away immediately within protection window: stays open
        Assert.True(reveal.Sample(500, false, 600, 400, 1920, 1080, 1.0, 216));
        // After protection + leave grace: collapses
        Assert.True(reveal.Sample(950, false, 600, 400, 1920, 1080, 1.0, 216));
        Assert.False(reveal.Sample(1400, false, 600, 400, 1920, 1080, 1.0, 216));
        // Return inside catch window: re-opens immediately without needing x < 3
        Assert.True(reveal.Sample(1550, false, 80, 400, 1920, 1080, 1.0, 216));

        // Right edge check
        reveal.Reset();
        Assert.True(reveal.Sample(2000, true, 1919, 500, 1920, 1080, 1.0, 216));
    }

    [Fact]
    public void StageLayoutSplitsMainAreaRespectingStageReserve()
    {
        var screen = new StageRect(0, 0, 1920, 1080);
        var main = StageLayout.MainWorkspace(screen, reserveStage: true, rightSide: false, stageReservePx: 234, topReservePx: 40, bottomReservePx: 12);
        Assert.Equal(234, main.Left);
        Assert.Equal(1920, main.Right);
        Assert.Equal(40, main.Top);
        Assert.Equal(1068, main.Bottom);

        var (a, b) = StageLayout.SplitTwo(main, gapPx: 8);
        Assert.Equal(main.Left, a.Left);
        Assert.Equal(main.Right, b.Right);
        Assert.Equal(8, b.Left - a.Right);

        var (p, tr, br) = StageLayout.SplitThree(main, gapPx: 8);
        Assert.Equal(p.Top, tr.Top);
        Assert.Equal(p.Bottom, br.Bottom);
        Assert.Equal(8, br.Top - tr.Bottom);
    }

    [Fact]
    public void WatchdogFrameRoundTripsStageReserveDips()
    {
        var cmd = new WatchdogCommand(true, true, true, true, 83, 40, false, 234, 0);
        var frame = new WatchdogFrame(7, cmd);
        var bytes = frame.Encode();
        Assert.Equal(WatchdogFrame.Size, bytes.Length);
        Assert.Equal(WatchdogFrame.Size, WatchdogFrame.Consume(bytes, out var decoded));
        Assert.Equal(frame, decoded);
        Assert.Equal((ushort)234, decoded.Command.StageLeftDip);
        Assert.Equal((ushort)0, decoded.Command.StageRightDip);
    }

    [Fact]
    public void StageSettingsClampSafely()
    {
        var clamped = new Settings { StageSide = "invalid", StageWidth = 999 }.ClampValues();
        Assert.Equal("left", clamped.StageSide);
        Assert.Equal(272, clamped.StageWidth);
        var right = new Settings { StageSide = "right", StageWidth = 40 }.ClampValues();
        Assert.Equal("right", right.StageSide);
        Assert.Equal(176, right.StageWidth);
    }

    [Theory]
    [InlineData(1920, 1200, 1.0, false, true)]
    [InlineData(1920, 1200, 1.25, false, true)]
    [InlineData(2560, 1440, 1.5, false, false)]
    [InlineData(1920, 1200, 1.25, true, true)]
    public void StageBoxMetricsAlignsRailAndMainSlotToExactPixels(int sw, int sh, double scale, bool rightSide, bool dockAutoHide)
    {
        var geo = StageBoxMetrics.Compute(sw, sh, scale, 252, rightSide, dockAutoHide, 48);

        // Left rail and right main slot MUST share identical physical Top and Bottom (0px drift).
        Assert.Equal(geo.MainSlot.Top, geo.RailRect.Top);
        Assert.Equal(geo.MainSlot.Bottom, geo.RailRect.Bottom);

        // Watchdog SPI_SETWORKAREA TargetArea formula MUST reproduce MainSlot identically.
        int wdLeft = StageBoxMetrics.ScaleDip(geo.WorkLeftDip, scale);
        int wdRight = sw - StageBoxMetrics.ScaleDip(geo.WorkRightDip, scale);
        int wdTop = StageBoxMetrics.ScaleDip(geo.WorkTopDip, scale);
        int wdBottom = sh - StageBoxMetrics.ScaleDip(geo.WorkBottomDip, scale);
        Assert.Equal(geo.MainSlot.Left, wdLeft);
        Assert.Equal(geo.MainSlot.Right, wdRight);
        Assert.Equal(geo.MainSlot.Top, wdTop);
        Assert.Equal(geo.MainSlot.Bottom, wdBottom);

        // Both RailRect and MainSlot must fit cleanly inside OuterBox with no overlap.
        Assert.True(geo.RailRect.Left >= geo.OuterBox.Left);
        Assert.True(geo.RailRect.Right <= geo.OuterBox.Right);
        Assert.True(geo.MainSlot.Left >= geo.OuterBox.Left);
        Assert.True(geo.MainSlot.Right <= geo.OuterBox.Right);
        if (!rightSide) Assert.True(geo.RailRect.Right < geo.MainSlot.Left);
        else Assert.True(geo.MainSlot.Right < geo.RailRect.Left);

        // High screen efficiency when dock auto-hides (>95% width, >93% height).
        if (dockAutoHide)
        {
            Assert.True(geo.OuterBox.Width >= sw * 0.96);
            Assert.True(geo.OuterBox.Height >= sh * 0.93);
        }
    }
}
