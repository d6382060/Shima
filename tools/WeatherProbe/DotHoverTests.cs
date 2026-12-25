using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Shima;
using Shima.Contracts;
using Shima.Core;
using Shima.Rendering;

namespace WeatherProbe;

/// <summary>
/// 灵动点模式（Dot mode）磁吸热区、离场滞后迟滞、防重触冷却、播放时保持细条与 STA 形态稳定自检套件。
/// </summary>
public static class DotHoverTests
{
    public static bool Run(string? shotDir = null)
    {
        Console.WriteLine("=== 灵动点模式悬停防抖与磁吸热区自检（DotHoverPolicy + STA IslandWindow）===");
        var pass = 0;
        var fail = 0;

        void Check(string name, bool ok, string detail)
        {
            if (ok) { pass++; Console.WriteLine($"  ✓ {name}"); }
            else { fail++; Console.WriteLine($"  ✗ {name} —— {detail}"); }
        }

        const double winWidth = 880.0;
        const double topMargin = 6.0;

        // ---- 1. 核心灵动点磁吸区：贴顶 y=0，避开浏览器标签区 ----
        var coreRect = DotHoverPolicy.ComputeCoreDotHitRect(winWidth);
        var topEdgeCenterHit = DotHoverPolicy.IsInsideCoreDotZone(new Point(440.0, 0.0), winWidth);
        var topEdgeLeftHit = DotHoverPolicy.IsInsideCoreDotZone(new Point(coreRect.Left, 0.0), winWidth);
        var topEdgeRightHit = DotHoverPolicy.IsInsideCoreDotZone(new Point(coreRect.Right, 0.0), winWidth);
        var coreBottomHit = DotHoverPolicy.IsInsideCoreDotZone(new Point(440.0, coreRect.Bottom), winWidth);
        var coreOutside = !DotHoverPolicy.IsInsideCoreDotZone(new Point(440.0, coreRect.Bottom + 0.5), winWidth)
            && !DotHoverPolicy.IsInsideCoreDotZone(new Point(440.0, -0.5), winWidth)
            && !DotHoverPolicy.IsInsideCoreDotZone(new Point(coreRect.Left - 0.5, 10.0), winWidth)
            && !DotHoverPolicy.IsInsideCoreDotZone(new Point(coreRect.Right + 0.5, 10.0), winWidth);
        var browserTabsUncovered = Enumerable.Range(18, 19)
            .All(y => !DotHoverPolicy.IsInsideCoreDotZone(new Point(440.0, y), winWidth));

        Check("核心灵动点磁吸区贴顶且为 76×16 DIP，浏览器标签区域 y=18..36 不命中",
            coreRect.Top == 0.0
            && coreRect.Width == 76.0 && DotHoverPolicy.CoreHitWidth == 76.0
            && coreRect.Height == 16.0 && DotHoverPolicy.CoreHitHeight == 16.0
            && Math.Abs((coreRect.Left + coreRect.Right) / 2.0 - (winWidth / 2.0)) < 0.001
            && topEdgeCenterHit && topEdgeLeftHit && topEdgeRightHit && coreBottomHit && coreOutside
            && browserTabsUncovered,
            $"rect={coreRect}, topHits=({topEdgeCenterHit},{topEdgeLeftHit},{topEdgeRightHit},{coreBottomHit}), out={coreOutside}");

        const double alternateTopMargin = 9.0;
        var alternateCore = DotHoverPolicy.ComputeCoreDotHitRect(winWidth, alternateTopMargin);
        var alternateZone = DotHoverPolicy.ComputeHoverZoneSize(300, 40, alternateTopMargin, dotHoverEngaged: false, winWidth);
        Check("改变顶边距后仍贴顶，仅覆盖细条及底部 2 DIP 容错",
            alternateCore.Top == 0 && alternateCore.Width == 76.0 && alternateCore.Bottom == alternateTopMargin + 10.0
            && alternateZone == alternateCore.Size
            && DotHoverPolicy.IsInsideCoreDotZone(new Point(440.0, alternateTopMargin + 8.0), winWidth, alternateTopMargin)
            && !DotHoverPolicy.IsInsideCoreDotZone(new Point(440.0, alternateCore.Bottom + 0.5), winWidth, alternateTopMargin),
            $"core={alternateCore}, hover={alternateZone}");

        // ---- 2. HoverZone 尺寸随状态平滑外扩与收回 ----
        var restingHz = DotHoverPolicy.ComputeHoverZoneSize(68, 8, topMargin, dotHoverEngaged: false, winWidth);
        var morphEarlyHz = DotHoverPolicy.ComputeHoverZoneSize(100, 12, topMargin, dotHoverEngaged: true, winWidth);
        var pillHz = DotHoverPolicy.ComputeHoverZoneSize(300, 40, topMargin, dotHoverEngaged: true, winWidth);
        var twoLineHz = DotHoverPolicy.ComputeHoverZoneSize(340, 54, topMargin, dotHoverEngaged: true, winWidth);
        var collapsingHz = DotHoverPolicy.ComputeHoverZoneSize(300, 40, topMargin, dotHoverEngaged: false, winWidth);

        Check("HoverZone 尺寸待机维持核心磁吸区，悬停展开平滑外扩含迟滞边距，收回即刻收紧",
            restingHz.Width == DotHoverPolicy.CoreHitWidth && restingHz.Height == DotHoverPolicy.CoreHitHeight
            && morphEarlyHz.Width >= DotHoverPolicy.CoreHitWidth && morphEarlyHz.Height >= DotHoverPolicy.CoreHitHeight
            && Math.Abs(pillHz.Width - (300 + (DotHoverPolicy.LeavePadX * 2))) < 0.001
            && Math.Abs(pillHz.Height - (topMargin + 40 + DotHoverPolicy.LeavePadBottom)) < 0.001
            && Math.Abs(twoLineHz.Width - (340 + (DotHoverPolicy.LeavePadX * 2))) < 0.001
            && Math.Abs(twoLineHz.Height - (topMargin + 54 + DotHoverPolicy.LeavePadBottom)) < 0.001
            && collapsingHz == restingHz,
            $"rest={restingHz}, early={morphEarlyHz}, pill={pillHz}, 2line={twoLineHz}, collapse={collapsingHz}");

        // ---- 3. 膨胀离场边界（含左右 16px、底 14px、顶缘 y=0 与 Split 气泡扩展）----
        var padded = DotHoverPolicy.ComputePaddedHoverBounds(winWidth, topMargin, bodyWidth: 300, bodyHeight: 40);
        var inCenter = DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(440, 26), winWidth, topMargin, 300, 40);
        var inTopEdge = DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(440, 0), winWidth, topMargin, 300, 40);
        var inLeftPad = DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(290 - DotHoverPolicy.LeavePadX, 26), winWidth, topMargin, 300, 40);
        var inRightPad = DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(590 + DotHoverPolicy.LeavePadX, 26), winWidth, topMargin, 300, 40);
        var inBottomPad = DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(440, topMargin + 40 + DotHoverPolicy.LeavePadBottom), winWidth, topMargin, 300, 40);
        var outLeft = !DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(290 - DotHoverPolicy.LeavePadX - 0.5, 26), winWidth, topMargin, 300, 40);
        var outRight = !DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(590 + DotHoverPolicy.LeavePadX + 0.5, 26), winWidth, topMargin, 300, 40);
        var outBottom = !DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(440, topMargin + 40 + DotHoverPolicy.LeavePadBottom + 0.5), winWidth, topMargin, 300, 40);
        var outAbove = !DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(440, -1.0), winWidth, topMargin, 300, 40);
        var splitRightIn = DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(640, 26), winWidth, topMargin, 300, 40, rightExtra: 42);
        var splitRightOut = !DotHoverPolicy.IsInsidePaddedHoverBounds(new Point(649, 26), winWidth, topMargin, 300, 40, rightExtra: 42);

        Check("胶囊膨胀离场边界覆盖 y=0..60 与左右+16px/底+14px 缓冲及右侧 Split 扩展",
            padded.Top == 0.0
            && Math.Abs(padded.Left - 274.0) < 0.001
            && Math.Abs(padded.Right - 606.0) < 0.001
            && Math.Abs(padded.Bottom - 60.0) < 0.001
            && inCenter && inTopEdge && inLeftPad && inRightPad && inBottomPad
            && outLeft && outRight && outBottom && outAbove
            && splitRightIn && splitRightOut,
            $"padded={padded}, in=({inCenter},{inTopEdge},{inLeftPad},{inRightPad},{inBottomPad}), out=({outLeft},{outRight},{outBottom},{outAbove}), split=({splitRightIn},{splitRightOut})");

        // ---- 4. 主动收回防重触冷却判据 ----
        const long tCollapse = 10_000;
        var allowNoCollapse = DotHoverPolicy.ShouldAllowDotEnter(new Point(440, 0), winWidth, tCollapse, null);
        var blockEdgeWithoutCollapse = !DotHoverPolicy.ShouldAllowDotEnter(new Point(440, 18), winWidth, tCollapse, null);
        var blockEdgeDuringCooldown = !DotHoverPolicy.ShouldAllowDotEnter(new Point(560, 25), winWidth, tCollapse + 50, tCollapse);
        var blockBelowDuringCooldown = !DotHoverPolicy.ShouldAllowDotEnter(new Point(440, 42), winWidth, tCollapse + 120, tCollapse);
        var blockNullDuringCooldown = !DotHoverPolicy.ShouldAllowDotEnter(null, winWidth, tCollapse + DotHoverPolicy.CollapseRetriggerCooldownMs - 1, tCollapse);
        var blockCoreDuringCooldown = !DotHoverPolicy.ShouldAllowDotEnter(new Point(440, 8), winWidth, tCollapse + 40, tCollapse);
        var afterCooldown = tCollapse + DotHoverPolicy.CollapseRetriggerCooldownMs;
        var allowAfterCooldown = DotHoverPolicy.ShouldAllowDotEnter(new Point(440, 8), winWidth, afterCooldown, tCollapse)
            && !DotHoverPolicy.ShouldAllowDotEnter(new Point(560, 25), winWidth, afterCooldown, tCollapse)
            && !DotHoverPolicy.ShouldAllowDotEnter(null, winWidth, afterCooldown, tCollapse);

        Check("收缩期间阻止外缘重触，冷却结束后进入仍须命中细条核心区",
            allowNoCollapse
            && blockEdgeWithoutCollapse
            && blockEdgeDuringCooldown
            && blockBelowDuringCooldown
            && blockNullDuringCooldown
            && blockCoreDuringCooldown
            && allowAfterCooldown,
            $"noCollapse={allowNoCollapse}, blockEdge={blockEdgeDuringCooldown}, blockBelow={blockBelowDuringCooldown}, blockNull={blockNullDuringCooldown}, after={allowAfterCooldown}");

        // ---- 5. STA IslandWindow 完整交互状态机与零空闲 CPU 验证 ----
        string? staError = null;
        bool normalClickThroughOk = false;
        bool dotInitOk = false;
        bool scaledHitOk = false;
        bool hoverIntentOk = false;
        bool clickDuringDelayOk = false;
        bool inactiveDotOk = false;
        bool hoverExpandOk = false;
        bool handoffAndGraceOk = false;
        bool paddedHoldOk = false;
        bool collapseAndAntiRetriggerOk = false;
        bool classicDotOk = false;
        bool lifecycleCleanupOk = false;
        string staDiag = "";

        var sta = new Thread(() =>
        {
            try
            {
                if (Application.Current is null)
                {
                    var app = new Application
                    {
                        ShutdownMode = ShutdownMode.OnExplicitShutdown,
                    };
                    app.Resources["IconFont"] = new System.Windows.Media.FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets");
                    app.Resources["UiFont"] = new System.Windows.Media.FontFamily("Microsoft YaHei UI, Segoe UI");
                }

                var win = new IslandWindow();
                var closed = false;
                try
                {
                    long clockMs = 10_000;
                    Point? cursor = new Point(440, 300);
                    win.ClockMsOverrideForTest = () => clockMs;
                    win.CursorPositionOverrideForTest = () => cursor;

                    void HoverUntilConfirmed()
                    {
                        win.SimulatePointerEnterForTest(fromZone: true);
                        clockMs += DotHoverPolicy.EnterDelayMs;
                        win.TriggerDotEnterTickForTest();
                    }

                    win.SetActivityForTest(new IslandActivity
                    {
                        Id = "media:dothover",
                        ProviderId = "media",
                        Priority = ActivityPriority.Normal,
                        Glyph = "\uE8D6",
                        Title = "Smooth Hover Track",
                        Subtitle = "Shima",
                        WantsMainSlot = true,
                    });

                    // 5a. 非灵动点普通 Pill / Expanded 态：HoverZone 必须保持关闭，保障圆角外点击穿透
                    StepUntilRest(win);
                    var pillNoHit = win.CurrentVisualState == IslandVisualState.Pill
                        && !win.IsHoverZoneHitTestVisible
                        && !win.IsRenderHooked;

                    win.ToggleExpanded();
                    StepUntilRest(win);
                    var expandedNoHit = win.CurrentVisualState == IslandVisualState.Expanded
                        && !win.IsHoverZoneHitTestVisible
                        && !win.IsRenderHooked;

                    win.ToggleExpanded();
                    StepUntilRest(win);
                    normalClickThroughOk = pillNoHit && expandedNoHit;

                    // 5b. 待机热区紧贴细条，停稳后摘除渲染循环。
                    win.SetDotMode(true);
                    StepUntilRest(win);
                    var dotHz = win.CurrentHoverZoneSizeForTest;
                    dotInitOk = win.CurrentVisualState == IslandVisualState.Dot
                        && Math.Abs(win.CurrentWidth - 68.0) < 0.5
                        && Math.Abs(win.CurrentHeight - 8.0) < 0.5
                        && win.IsHoverZoneHitTestVisible
                        && win.HoverZone.VerticalAlignment == VerticalAlignment.Top
                        && Math.Abs(win.HoverScale.CenterY) < 0.001
                        && dotHz == new Size(76, 16)
                        && !win.IsRenderHooked;

                    // 同时核对窗口坐标、逻辑坐标和渲染出的 alpha，防止透明底板仍拦截下层标签。
                    scaledHitOk = true;
                    foreach (var preset in new[] { IslandScalePreset.Compact, IslandScalePreset.Large, IslandScalePreset.Standard })
                    {
                        win.SetIslandScalePreset(preset);
                        var scale = win.IslandScaleTransform.ScaleY;
                        var center = win.Width / 2;
                        var barBottom = win.WindowDipToLogicalRoot(new Point(center, 14 * scale));
                        var tab = win.WindowDipToLogicalRoot(new Point(center, 18));
                        scaledHitOk &= win.IsCursorInsideCurrentDotHoverBoundsForTest(barBottom)
                            && !win.IsCursorInsideCurrentDotHoverBoundsForTest(tab)
                            && win.CurrentHoverZoneSizeForTest.Height * scale < 18
                            && HasClearTabStrip(win);
                    }

                    // 5c. 快速划过会取消确认，重新进入后须连续停留完整延迟。
                    cursor = new Point(440, 0);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    var waitingAtTop = win.IsDotEnterTimerRunning && !win.IsDotHoverEngaged
                        && win.CurrentVisualState == IslandVisualState.Dot && win.CurrentHoverZoneSizeForTest == dotHz;
                    clockMs += DotHoverPolicy.EnterDelayMs / 2;
                    cursor = new Point(440, 18);
                    win.SimulatePointerLeaveForTest(fromZone: true);
                    clockMs += DotHoverPolicy.EnterDelayMs;
                    win.TriggerDotEnterTickForTest();
                    var crossingCancelled = !win.IsDotEnterTimerRunning && !win.IsDotHoverEngaged
                        && win.CurrentVisualState == IslandVisualState.Dot;

                    cursor = new Point(440, 8);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    clockMs += DotHoverPolicy.EnterDelayMs;
                    cursor = new Point(440, 25);
                    win.TriggerDotEnterTickForTest();
                    var staleEnterCancelled = !win.IsDotEnterTimerRunning && !win.IsDotHoverEngaged;

                    cursor = new Point(440, 0);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    clockMs += DotHoverPolicy.EnterDelayMs / 2;
                    cursor = new Point(440, 8);
                    win.SimulatePointerLeaveForTest(fromZone: true);
                    win.SimulatePointerEnterForTest(fromZone: false);
                    clockMs += DotHoverPolicy.EnterDelayMs - DotHoverPolicy.EnterDelayMs / 2 - 1;
                    win.TriggerDotEnterTickForTest();
                    var notYetConfirmed = win.IsDotEnterTimerRunning && !win.IsDotHoverEngaged;
                    clockMs++;
                    win.TriggerDotEnterTickForTest();
                    var confirmed = !win.IsDotEnterTimerRunning && win.CurrentVisualState == IslandVisualState.Pill
                        && win.IsDotHoverEngaged
                        && win.IsHoverZoneHitTestVisible;
                    hoverIntentOk = waitingAtTop && crossingCancelled && staleEnterCancelled && notYetConfirmed && confirmed;
                    var pillTargetWidth = win.TargetWidthForTest;

                    StepUntilRest(win);
                    var expandedHz = win.CurrentHoverZoneSizeForTest;
                    var settledPillWidth = win.CurrentWidth;
                    hoverExpandOk = confirmed
                        && win.CurrentVisualState == IslandVisualState.Pill
                        && settledPillWidth >= 190.0
                        && Math.Abs(win.CurrentHeight - 40.0) < 0.5
                        && Math.Abs(win.TargetWidthForTest - pillTargetWidth) < 0.01
                        && win.IsHoverZoneHitTestVisible
                        && expandedHz.Width >= settledPillWidth + (DotHoverPolicy.LeavePadX * 2.0) - 0.5
                        && expandedHz.Height >= topMargin + 40.0 + DotHoverPolicy.LeavePadBottom - 0.5
                        && !win.IsRenderHooked;

                    // 5d. 5c 结束时指针在 IslandBody，先离开岛体，再交替进入顶缝和岛体。
                    var zeroOscillation = true;
                    cursor = new Point(440, 24);
                    for (var i = 0; i < 5; i++)
                    {
                        var leaveZone = (i % 2) == 1;
                        win.SimulatePointerLeaveForTest(fromZone: leaveZone);
                        if (win.CurrentVisualState != IslandVisualState.Pill
                            || !win.IsDotHoverEngaged
                            || !win.IsDotLeaveTimerRunning
                            || !win.IsHoverZoneHitTestVisible
                            || Math.Abs(win.TargetWidthForTest - pillTargetWidth) > 0.01)
                        {
                            zeroOscillation = false;
                            break;
                        }

                        win.StepRenderFrameForTest(0.016);

                        win.SimulatePointerEnterForTest(fromZone: !leaveZone);
                        if (win.CurrentVisualState != IslandVisualState.Pill
                            || !win.IsDotHoverEngaged
                            || win.IsDotLeaveTimerRunning
                            || Math.Abs(win.CurrentWidth - settledPillWidth) > 0.5
                            || Math.Abs(win.TargetWidthForTest - pillTargetWidth) > 0.01)
                        {
                            zeroOscillation = false;
                            break;
                        }
                    }
                    handoffAndGraceOk = zeroOscillation;

                    // 5e. 离开 IslandBody 但真实光标仍在底缘膨胀迟滞缓冲内（y=56 <= 60）：宽限到期复核后继续稳住胶囊
                    cursor = new Point(440, 56);
                    win.SimulatePointerLeaveForTest(fromZone: false);
                    win.SimulatePointerLeaveForTest(fromZone: true);
                    win.TriggerDotLeaveGraceTickForTest();
                    paddedHoldOk = win.CurrentVisualState == IslandVisualState.Pill
                        && win.IsDotHoverEngaged
                        && win.IsDotLeaveTimerRunning
                        && win.IsHoverZoneHitTestVisible;

                    // 5f. 真实光标移出膨胀边界（y=90）并持续满宽限期：干净收回至 Dot、阻断收缩期边缘扫过重触、停稳 0 CPU
                    cursor = new Point(440, 90);
                    clockMs = 11_000;
                    win.TriggerDotLeaveGraceTickForTest();

                    var collapsedStarted = win.CurrentVisualState == IslandVisualState.Dot
                        && !win.IsDotHoverEngaged
                        && !win.IsDotLeaveTimerRunning
                        && Math.Abs(win.CurrentHoverZoneSizeForTest.Width - DotHoverPolicy.CoreHitWidth) < 0.5
                        && Math.Abs(win.CurrentHoverZoneSizeForTest.Height - DotHoverPolicy.CoreHitHeight) < 0.5;

                    // 模拟收回途中（+50ms，胶囊尚未缩完）边缘扫过外侧光标 (560, 25)：必须被冷却期拦截
                    for (var f = 0; f < 4; f++) win.StepRenderFrameForTest(0.016);
                    clockMs = 11_050;
                    cursor = new Point(560, 25);
                    win.SimulatePointerEnterForTest(fromZone: false);
                    var blockedDuringCollapse = win.CurrentVisualState == IslandVisualState.Dot
                        && !win.IsDotHoverEngaged && !win.IsDotEnterTimerRunning
                        && win.CurrentHoverZoneSizeForTest == dotHz;
                    // 即使仍在同一个收缩中的岛体内，移入和移出核心都要及时更新意图。
                    cursor = new Point(440, 8);
                    win.SimulatePointerMoveForTest();
                    var armedOnMove = win.IsDotEnterTimerRunning;
                    cursor = new Point(440, 23);
                    win.SimulatePointerMoveForTest();
                    blockedDuringCollapse &= armedOnMove && !win.IsDotEnterTimerRunning && !win.IsDotHoverEngaged;
                    win.SimulatePointerLeaveForTest(fromZone: false);

                    // 推进至完全静止：回到 68×8 且 UnhookRender() 达到 0 空闲 CPU
                    StepUntilRest(win);
                    var restedAtDot = win.CurrentVisualState == IslandVisualState.Dot
                        && Math.Abs(win.CurrentWidth - 68.0) < 0.5
                        && Math.Abs(win.CurrentHeight - 8.0) < 0.5
                        && !win.IsRenderHooked;

                    // 冷却期内开始停留，悬停延迟先到期时仍保持细条，直到冷却也到期。
                    clockMs = 11_060;
                    cursor = new Point(440, 8);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    clockMs = 11_000 + DotHoverPolicy.CollapseRetriggerCooldownMs - 1;
                    win.TriggerDotEnterTickForTest();
                    var coreWaitedForCooldown = win.CurrentVisualState == IslandVisualState.Dot
                        && !win.IsDotHoverEngaged && win.IsDotEnterTimerRunning;
                    clockMs++;
                    win.TriggerDotEnterTickForTest();
                    var reenteredAfterCooldown = win.CurrentVisualState == IslandVisualState.Pill
                        && win.IsDotHoverEngaged;

                    collapseAndAntiRetriggerOk = collapsedStarted
                        && blockedDuringCollapse
                        && restedAtDot
                        && coreWaitedForCooldown
                        && reenteredAfterCooldown;

                    // 5f2. 音乐活动只影响悬停展开的胶囊，灵动点保持原有 68 × 8 轮廓。
                    win.SetDotMode(true);
                    cursor = new Point(440, 200);
                    win.SimulatePointerLeaveForTest(fromZone: true);
                    win.TriggerDotLeaveGraceTickForTest();
                    StepUntilRest(win);

                    var playingAct = new IslandActivity
                    {
                        Id = "media:dothover",
                        ProviderId = "media",
                        Priority = ActivityPriority.Normal,
                        Glyph = "\uE8D6",
                        Title = "過去を喰らう",
                        Subtitle = "花譜 KAF",
                        IsPlaying = true,
                        AccentColor = Color.FromRgb(0xFF, 0x9F, 0xC4),
                        WantsMainSlot = true,
                    };
                    win.SetActivityForTest(playingAct);
                    StepUntilRest(win);

                    bool IsRestingDot() => win.CurrentVisualState == IslandVisualState.Dot
                        && win.BodyShape.Opacity > 0.99
                        && Math.Abs(win.CurrentWidth - 68.0) < 0.5
                        && Math.Abs(win.CurrentHeight - 8.0) < 0.5
                        && !win.IsRenderHooked;
                    var foregroundDot = IsRestingDot();

                    if (!string.IsNullOrWhiteSpace(shotDir))
                    {
                        Directory.CreateDirectory(shotDir);
                        win.SetLightSurfaceForTest(light: false, immediate: true);
                        win.StepRenderFrameForTest(0.016);
                        SaveDotShot(win, Path.Combine(shotDir, "01-classic-dot-light-bg.png"), Color.FromRgb(0xF3, 0xF2, 0xEC));

                        win.SetLightSurfaceForTest(light: true, immediate: true);
                        win.StepRenderFrameForTest(0.016);
                        SaveDotShot(win, Path.Combine(shotDir, "02-classic-dot-dark-bg.png"), Color.FromRgb(0x16, 0x18, 0x22));

                        win.SetLightSurfaceForTest(light: false, immediate: true);
                        win.StepRenderFrameForTest(0.016);
                    }

                    // 悬停仍然展开完整胶囊。
                    clockMs = 12_000;
                    cursor = new Point(440, 4);
                    HoverUntilConfirmed();
                    StepUntilRest(win);
                    var hoverPill = win.CurrentVisualState == IslandVisualState.Pill
                        && win.BodyShape.Opacity > 0.99 && win.CurrentHeight > 8.5;

                    // 离开后收回细条。
                    cursor = new Point(440, 140);
                    win.SimulatePointerLeaveForTest(fromZone: true);
                    clockMs = 12_500;
                    win.TriggerDotLeaveGraceTickForTest();
                    StepUntilRest(win);
                    var returnDot = IsRestingDot();

                    win.SetActivityForTest(playingAct with { IsPlaying = false });
                    StepUntilRest(win);
                    var pausedDot = IsRestingDot();

                    // 其他活动占主位时，后台音乐和频谱开关均不得改变灵动点。
                    win.SetActivityForTest(new IslandActivity
                    {
                        Id = "clock:now",
                        ProviderId = "clock",
                        Priority = ActivityPriority.Normal,
                        Title = "16:40",
                        WantsMainSlot = true,
                    });
                    win.SetBackgroundMediaPulseForTest(playing: true, accent: Color.FromRgb(0x63, 0xD2, 0xFF));
                    StepUntilRest(win);
                    var backgroundDot = IsRestingDot();

                    win.SetMediaPulseEnabled(false);
                    StepUntilRest(win);
                    var disabledDot = IsRestingDot();
                    win.SetMediaPulseEnabled(true);
                    win.SetBackgroundMediaPulseForTest(playing: null);
                    win.SetActivityForTest(playingAct with { IsPlaying = false });
                    StepUntilRest(win);

                    classicDotOk = foregroundDot && hoverPill && returnDot && pausedDot && backgroundDot && disabledDot;

                    // 5g. 意图计时中主动点击立即响应，并停止等待。
                    clockMs = 13_000;
                    cursor = new Point(440, 8);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    var leftWasPending = win.IsDotEnterTimerRunning;
                    win.SimulateHoverZoneLeftClickForTest();
                    var leftResponded = leftWasPending && !win.IsDotEnterTimerRunning
                        && win.CurrentVisualState == IslandVisualState.Expanded;

                    win.SetDotMode(true);
                    StepUntilRest(win);
                    win.BindViews([new IslandView("\uE823", "时钟", "clock", () => null)]);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    var rightWasPending = win.IsDotEnterTimerRunning;
                    win.SimulateHoverZoneRightClickForTest();
                    var rightResponded = rightWasPending && !win.IsDotEnterTimerRunning
                        && win.IsDotHoverEngaged && win.CurrentVisualState == IslandVisualState.Pill
                        && win.IsToolbarOpenForTest;
                    clickDuringDelayOk = leftResponded && rightResponded;
                    win.BindViews([]);

                    // 5h. 活动消失时取消计时，保留的点击入口至多覆盖紧凑核心区。
                    win.SetDotMode(true);
                    StepUntilRest(win);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    var activityWasPending = win.IsDotEnterTimerRunning;
                    win.SetActivityForTest(null);
                    var clearedOnActivityRemoval = !win.IsDotEnterTimerRunning;
                    win.SimulatePointerEnterForTest(fromZone: true);
                    clockMs += DotHoverPolicy.EnterDelayMs;
                    win.TriggerDotEnterTickForTest();
                    inactiveDotOk = activityWasPending && clearedOnActivityRemoval && !win.IsDotEnterTimerRunning
                        && !win.IsDotHoverEngaged && win.CurrentVisualState == IslandVisualState.Dot
                        && (!win.IsHoverZoneHitTestVisible || win.CurrentHoverZoneSizeForTest == dotHz);

                    win.SetActivityForTest(playingAct);
                    StepUntilRest(win);

                    // 5i. 模式切换和窗口关闭时清理悬停计时器及渲染钩子。
                    clockMs = 13_500;
                    cursor = new Point(440, 8);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    var enterArmedBeforeDisable = win.IsDotEnterTimerRunning;
                    win.SetDotMode(false);
                    var enterCleanedOnDisable = enterArmedBeforeDisable && !win.IsDotEnterTimerRunning;

                    win.SetDotMode(true);
                    cursor = new Point(440, 8);
                    HoverUntilConfirmed();
                    cursor = new Point(440, 120);
                    win.SimulatePointerLeaveForTest(fromZone: true);
                    var timerArmedBeforeDisable = win.IsDotLeaveTimerRunning;
                    win.SetDotMode(false);
                    var cleanedOnDisable = timerArmedBeforeDisable
                        && !win.IsDotLeaveTimerRunning
                        && !win.IsDotHoverEngaged
                        && win.CurrentVisualState == IslandVisualState.Pill
                        && !win.IsHoverZoneHitTestVisible;

                    win.SetDotMode(true);
                    clockMs = 14_000;
                    cursor = new Point(440, 10);
                    win.SimulatePointerEnterForTest(fromZone: true);
                    var timerArmedBeforeClose = win.IsDotEnterTimerRunning;
                    win.Close();
                    closed = true;
                    var cleanedOnClose = timerArmedBeforeClose
                        && !win.IsDotEnterTimerRunning
                        && !win.IsDotLeaveTimerRunning
                        && !win.IsRenderHooked;

                    lifecycleCleanupOk = enterCleanedOnDisable && cleanedOnDisable && cleanedOnClose;

                    staDiag = $"clickThrough={normalClickThroughOk}, dotInit={dotInitOk}(hz={dotHz.Width:F0}x{dotHz.Height:F0}), "
                        + $"expand={hoverExpandOk}(w={settledPillWidth:F0},hz={expandedHz.Width:F0}x{expandedHz.Height:F0}), "
                        + $"intent=({waitingAtTop},{crossingCancelled},{staleEnterCancelled},{notYetConfirmed},{confirmed}), "
                        + $"click=({leftResponded},{rightResponded}), inactive={inactiveDotOk}, "
                        + $"grace={handoffAndGraceOk}, padHold={paddedHoldOk}, "
                        + $"collapse={collapseAndAntiRetriggerOk}(start={collapsedStarted},block={blockedDuringCollapse},rest={restedAtDot},cooldown={coreWaitedForCooldown},reenter={reenteredAfterCooldown}), "
                        + $"dot=({foregroundDot},{hoverPill},{returnDot},{pausedDot},{backgroundDot},{disabledDot}), "
                        + $"cleanup={lifecycleCleanupOk}(entry={enterCleanedOnDisable},dis={cleanedOnDisable},cls={cleanedOnClose})";
                }
                finally
                {
                    if (!closed) win.Close();
                }
            }
            catch (Exception ex)
            {
                staError = ex.ToString();
            }
        });
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        if (!sta.Join(15_000))
            staError = "STA 线程超时";

        Check("STA：普通 Pill/Expanded 态保持 HoverZone 关闭，不破坏圆角外点击穿透",
            staError is null && normalClickThroughOk,
            staError ?? staDiag);

        Check("STA：灵动点初始 68×8、贴顶热区 76×16 且静止摘除渲染循环",
            staError is null && dotInitOk,
            staError ?? staDiag);

        Check("STA：90% / 100% / 115% 缩放下顶边可命中，y=18..36 的像素完全透明",
            staError is null && scaledHitOk,
            staError ?? staDiag);

        Check("STA：划过或计时到期时光标已离开均取消，跨热区和岛体持续停留满延迟才展开",
            staError is null && hoverIntentOk,
            staError ?? staDiag);

        Check("STA：悬停确认期间主动左键或右键立即响应并清理计时器",
            staError is null && clickDuringDelayOk,
            staError ?? staDiag);

        Check("STA：活动消失后取消悬停确认，点击入口至多保留核心区",
            staError is null && inactiveDotOk,
            staError ?? staDiag);

        Check("STA：顶缘 y=0 悬停平滑展开 Dot→Pill、感应区无缝外扩且无 PeekScale 宽度跳变",
            staError is null && hoverExpandOk,
            staError ?? staDiag);

        Check("STA：HoverZone↔IslandBody 交接及宽限期内频繁进出保持胶囊稳如磐石（零鬼畜振荡）",
            staError is null && handoffAndGraceOk,
            staError ?? staDiag);

        Check("STA：真实光标停留于膨胀迟滞缓冲内时宽限复核继续保持胶囊不收回",
            staError is null && paddedHoldOk,
            staError ?? staDiag);

        Check("STA：持续移出边界后干净收回 Dot、冷却期阻断收缩边缘重触、停稳 0 空闲 CPU 且冷却后可再展开",
            staError is null && collapseAndAntiRetriggerOk,
            staError ?? staDiag);

        Check("STA：灵动点始终保持 68×8 实心细条，覆盖前后台播放、悬停、收回、暂停和关闭频谱，静止时摘除渲染钩子",
            staError is null && classicDotOk,
            staError ?? staDiag);

        Check("STA：切换模式和关闭窗口时清理悬停计时器与渲染循环",
            staError is null && lifecycleCleanupOk,
            staError ?? staDiag);

        Console.WriteLine($"  {pass} 项通过，{fail} 项失败");
        return fail == 0;
    }

    private static bool HasClearTabStrip(IslandWindow win)
    {
        var root = (FrameworkElement)win.Content;
        var size = new Size(win.Width, win.Height);
        root.Measure(size);
        root.Arrange(new Rect(size));
        root.UpdateLayout();
        var width = (int)win.Width;
        var image = new RenderTargetBitmap(width, 37, 96, 96, PixelFormats.Pbgra32);
        image.Render(root);
        var pixels = new byte[width * 37 * 4];
        image.CopyPixels(pixels, width * 4, 0);
        if (pixels[(width / 2) * 4 + 3] == 0) return false;
        for (var i = 18 * width * 4 + 3; i < pixels.Length; i += 4)
            if (pixels[i] != 0) return false;
        return true;
    }

    private static void SaveDotShot(IslandWindow win, string path, Color backdropColor)
    {
        var w = 560.0;
        var h = Math.Max(140.0, win.CanvasHeight);
        win.IslandBody.Measure(new Size(w, h));
        win.IslandBody.Arrange(new Rect(0, 0, w, h));
        win.IslandBody.UpdateLayout();

        const int shotW = 140;
        const int shotH = 44;
        var cropX = (w - shotW) * 0.5;
        var cropY = (h - shotH) * 0.5;
        var rtb = new RenderTargetBitmap(shotW * 2, shotH * 2, 192, 192, PixelFormats.Pbgra32);
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var bg = new SolidColorBrush(backdropColor);
            bg.Freeze();
            dc.DrawRectangle(bg, null, new Rect(0, 0, shotW, shotH));
            var vb = new VisualBrush(win.IslandBody)
            {
                ViewboxUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(cropX, cropY, shotW, shotH),
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
            };
            dc.DrawRectangle(vb, null, new Rect(0, 0, shotW, shotH));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void StepUntilRest(IslandWindow win, int maxFrames = 240)
    {
        for (var i = 0; i < maxFrames && win.IsRenderHooked; i++)
        {
            win.StepRenderFrameForTest(0.016);
        }
    }
}
