using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Windows;
using static MailDesk.Presentation.Tests.Windows.Screens;

namespace MailDesk.Presentation.Tests.Windows;

public sealed class WindowLayoutRulesTests
{
    private static readonly WindowSizeLimits Limits = new(MinWidth: 480, MinHeight: 360, TitleBarHeight: 32);

    private static WindowPlacement Saved(double left, double top, double width = 900, double height = 700, bool maximized = false) =>
        new() { Left = left, Top = top, Width = width, Height = height, IsMaximized = maximized };

    [Fact]
    public void Nothing_saved_leaves_the_position_to_the_system()
    {
        Assert.Null(WindowLayoutRules.Restore(null, Layout(Primary100), Primary100, Limits));
        Assert.Null(WindowLayoutRules.Restore(new WindowPlacement { Left = 10, Top = 10, Width = 900 }, Layout(Primary100), Primary100, Limits));
    }

    [Fact]
    public void A_position_on_a_screen_that_is_still_there_is_kept_with_its_size_and_maximized_state()
    {
        WindowTarget? target = WindowLayoutRules.Restore(Saved(2200, 100, maximized: true), Layout(Primary100, Right100), Primary100, Limits);

        Assert.Equal(new WindowTarget(2200, 100, 900, 700, IsMaximized: true), target);
    }

    [Fact]
    public void A_screen_that_was_removed_brings_the_window_to_the_center_of_the_fallback_screen()
    {
        // 上次關在右側的第二台螢幕，現在只剩主要螢幕
        WindowTarget? target = WindowLayoutRules.Restore(Saved(2200, 100), Layout(Primary100), Primary100, Limits);

        Assert.Equal(new WindowTarget(510, 170, 900, 700, IsMaximized: false), target);
        AssertTitleBarReachable(target!, Layout(Primary100));
    }

    [Fact]
    public void The_fallback_screen_is_the_one_given_by_the_caller_and_not_always_the_primary()
    {
        // 主視窗在右側的螢幕上：抓不到的視窗置中在那裡
        WindowTarget? target = WindowLayoutRules.Restore(Saved(-3000, -3000), Layout(Primary100, Right100), Right100, Limits);

        Assert.Equal(1920 + 510, target!.Left);
        Assert.Equal(170, target.Top);
    }

    [Fact]
    public void A_window_larger_than_the_work_area_is_shrunk_to_it_but_not_below_its_minimum()
    {
        WindowTarget? shrunk = WindowLayoutRules.Restore(Saved(0, 0, 2400, 1400), Layout(Primary100), Primary100, Limits);
        WindowTarget? tiny = WindowLayoutRules.Restore(Saved(0, 0, 100, 100), Layout(Primary100), Primary100, Limits);

        Assert.Equal(1920, shrunk!.Width);
        Assert.Equal(1040, shrunk.Height);
        Assert.Equal(480, tiny!.Width);
        Assert.Equal(360, tiny.Height);
    }

    [Fact]
    public void Changing_the_primary_screen_moves_the_coordinates_and_an_unreachable_position_is_brought_back()
    {
        // 原本的第二台螢幕成為主要螢幕：它的左上角變成原點，原本的主要螢幕移到左側的負座標
        DisplayScreen newPrimary = Primary100;
        DisplayScreen oldPrimary = Screen(-1920, 0, 1920, 1080, 1, primary: false);
        DisplayLayout swapped = Layout(newPrimary, oldPrimary);

        // 上次關在原本的第二台螢幕（右側）：那個座標現在沒有任何螢幕
        WindowTarget? fromRight = WindowLayoutRules.Restore(Saved(2200, 100), swapped, swapped.Primary, Limits);

        // 上次關在原本的主要螢幕：座標仍然落在新的主要螢幕上
        WindowTarget? fromLeft = WindowLayoutRules.Restore(Saved(300, 200), swapped, swapped.Primary, Limits);

        Assert.Equal(new WindowTarget(510, 170, 900, 700, IsMaximized: false), fromRight);
        Assert.Equal(new WindowTarget(300, 200, 900, 700, IsMaximized: false), fromLeft);
    }

    [Fact]
    public void A_task_bar_moved_to_the_top_hides_a_title_bar_that_was_at_the_top_edge_so_it_is_brought_back_and_shrunk()
    {
        // 工作列從底部移到頂端：工作區從 y = 48 開始，高度也變小
        DisplayScreen topTaskBar = Primary100 with { WorkArea = new PixelRect(0, 48, 1920, 1032) };
        DisplayLayout layout = Layout(topTaskBar);

        WindowTarget? target = WindowLayoutRules.Restore(Saved(100, 0, 900, 1080), layout, topTaskBar, Limits);

        Assert.Equal(1032, target!.Height);
        Assert.Equal(48, target.Top);
        AssertTitleBarReachable(target, layout);
    }

    [Fact]
    public void The_size_is_saved_in_units_independent_of_the_screen_so_it_does_not_grow_or_shrink_between_screens_with_different_scales()
    {
        // 主要螢幕 100%、右側螢幕 150%：關在右側時 1350×1050 像素就是 900×700
        DisplayLayout layout = Layout(Primary100, Right150);
        var onRight = new WindowSnapshot(new PixelRect(2200, 150, 1350, 1050), Scale: 1.5, IsMaximized: false);

        WindowPlacement saved = WindowLayoutRules.Capture(onRight, layout);
        WindowTarget? backOnRight = WindowLayoutRules.Restore(saved, layout, Primary100, Limits);
        WindowTarget? onPrimaryOnly = WindowLayoutRules.Restore(saved, Layout(Primary100), Primary100, Limits);

        Assert.Equal(900, saved.Width);
        Assert.Equal(700, saved.Height);
        Assert.Equal(new WindowTarget(2200, 150, 900, 700, IsMaximized: false), backOnRight);
        Assert.Equal(900, onPrimaryOnly!.Width);
        Assert.Equal(700, onPrimaryOnly.Height);
    }

    [Fact]
    public void Positions_are_saved_in_one_coordinate_shared_by_all_screens()
    {
        // 系統縮放 125%：所有螢幕的位置都以同一個比例換算，換算回來是同一個像素位置
        DisplayLayout layout = new([Primary100 with { Scale = 1.25 }, Right150], positionScale: 1.25);
        var onRight = new WindowSnapshot(new PixelRect(2500, 250, 1350, 1050), Scale: 1.5, IsMaximized: true);

        WindowPlacement saved = WindowLayoutRules.Capture(onRight, layout);
        WindowTarget? restored = WindowLayoutRules.Restore(saved, layout, layout.Primary, Limits);

        Assert.Equal(2000, saved.Left);
        Assert.Equal(200, saved.Top);
        Assert.True(saved.IsMaximized);
        Assert.Equal(2500, restored!.Left);
        Assert.Equal(250, restored.Top);
    }

    [Fact]
    public void A_title_bar_judged_on_a_high_scale_screen_uses_that_screens_scale()
    {
        // 150% 的螢幕上 32 單位高的標題列是 48 像素：上緣在工作區上方 40 像素時仍有一部分在工作區內
        DisplayScreen right = Right150 with { WorkArea = new PixelRect(1920, 100, 2560, 1340) };
        WindowTarget? target = WindowLayoutRules.Restore(Saved(2200, 60), Layout(Primary100, right), Primary100, Limits);

        Assert.Equal(2200, target!.Left);
        Assert.Equal(60, target.Top);
    }

    [Fact]
    public void A_new_window_is_offset_from_the_last_opened_one_by_the_step_on_its_screen()
    {
        DisplayLayout layout = Layout(Primary100, Right150);
        var onPrimary = new WindowSnapshot(new PixelRect(300, 200, 900, 700), 1, IsMaximized: false);
        var onRight = new WindowSnapshot(new PixelRect(2200, 150, 1350, 1050), 1.5, IsMaximized: false);

        WindowTarget first = WindowLayoutRules.Cascade(onPrimary, Saved(10, 10), layout, Primary100, Limits);
        WindowTarget second = WindowLayoutRules.Cascade(onRight, Saved(10, 10), layout, Primary100, Limits);

        Assert.Equal(new WindowTarget(324, 224, 900, 700, IsMaximized: false), first);

        // 150% 的螢幕上 24 單位是 36 像素
        Assert.Equal(new WindowTarget(2236, 186, 900, 700, IsMaximized: false), second);
    }

    [Fact]
    public void A_new_window_that_would_leave_the_work_area_after_the_offset_goes_to_its_top_left_corner()
    {
        DisplayLayout layout = Layout(Primary100);
        var nearCorner = new WindowSnapshot(new PixelRect(1000, 330, 900, 700), 1, IsMaximized: false);

        WindowTarget target = WindowLayoutRules.Cascade(nearCorner, Saved(0, 0), layout, Primary100, Limits);

        Assert.Equal(new WindowTarget(0, 0, 900, 700, IsMaximized: false), target);
    }

    [Fact]
    public void The_offset_window_takes_the_remembered_size_and_maximized_state_of_its_kind()
    {
        var lastOpened = new WindowSnapshot(new PixelRect(100, 100, 600, 500), 1, IsMaximized: false);

        WindowTarget remembered = WindowLayoutRules.Cascade(lastOpened, Saved(0, 0, 800, 600, maximized: true), Layout(Primary100), Primary100, Limits);
        WindowTarget notYet = WindowLayoutRules.Cascade(lastOpened, new WindowPlacement(), Layout(Primary100), Primary100, Limits);

        Assert.Equal(new WindowTarget(124, 124, 800, 600, IsMaximized: true), remembered);
        Assert.Equal(new WindowTarget(124, 124, 600, 500, IsMaximized: false), notYet);
    }

    [Fact]
    public void A_last_opened_window_whose_screen_was_removed_offsets_into_the_fallback_screen()
    {
        var onRemoved = new WindowSnapshot(new PixelRect(2200, 100, 900, 700), 1, IsMaximized: false);

        WindowTarget target = WindowLayoutRules.Cascade(onRemoved, Saved(0, 0), Layout(Primary100), Primary100, Limits);

        Assert.Equal(new WindowTarget(0, 0, 900, 700, IsMaximized: false), target);
    }

    public static TheoryData<string> Changes => [.. LayoutChanges.Keys];

    [Theory]
    [MemberData(nameof(Changes))]
    public void After_any_change_of_the_screens_every_window_that_was_saved_anywhere_can_still_be_grabbed(string change)
    {
        // 改變之前視窗可能關在兩台螢幕（100% 與 150%）的任何位置，包含邊緣與已經抓不到的位置
        DisplayLayout after = LayoutChanges[change];
        double[] lefts = [-500, 0, 400, 1500, 1900, 2000, 3000, 4400, 5000];
        double[] tops = [-200, 0, 300, 1000, 1070, 1400, 2000];
        foreach (double left in lefts)
        {
            foreach (double top in tops)
            {
                WindowTarget target = WindowLayoutRules.Restore(Saved(left, top, 1000, 800), after, after.Primary, Limits)!;

                DisplayScreen? host = after.Screens.FirstOrDefault(screen => TitleBar(target, screen).Intersects(screen.WorkArea));
                Assert.NotNull(host);
                Assert.True(target.Width * host.Scale <= Math.Max(host.WorkArea.Width, Limits.MinWidth * host.Scale));
                Assert.True(target.Height * host.Scale <= Math.Max(host.WorkArea.Height, Limits.MinHeight * host.Scale));
            }
        }
    }

    private static Dictionary<string, DisplayLayout> LayoutChanges => new(StringComparer.Ordinal)
    {
        ["second screen removed"] = Layout(Primary100),
        ["primary screen changed"] = Layout(Primary100, Screen(-1920, 0, 1920, 1080, 1, primary: false)),
        ["scales swapped"] = new([Primary100 with { Scale = 1.5 }, Right150 with { Scale = 1 }], 1),
        ["task bar moved to the top"] = Layout(Primary100 with { WorkArea = new PixelRect(0, 48, 1920, 1032) }, Right150),
        ["task bar moved to the left"] = Layout(Primary100 with { WorkArea = new PixelRect(64, 0, 1856, 1080) }, Right150),
        ["smaller resolution"] = Layout(Screen(0, 0, 1280, 720, 1, primary: true)),
    };

    private static PixelRect TitleBar(WindowTarget target, DisplayScreen screen) =>
        new(target.Left, target.Top, target.Width * screen.Scale, Limits.TitleBarHeight * screen.Scale);

    private static void AssertTitleBarReachable(WindowTarget target, DisplayLayout layout) =>
        Assert.Contains(layout.Screens, screen => TitleBar(target, screen).Intersects(screen.WorkArea));
}
