using MailDesk.Presentation.Shell;

namespace MailDesk.Presentation.Tests.Shell;

public sealed class WindowPlacementTests
{
    private const double TaskBarHeight = 40;
    private const double MinWidth = 960;
    private const double MinHeight = 600;
    private const double TitleBarHeight = 40;

    // 主要螢幕 1920×1080，底部有工作列
    private static readonly ScreenArea Primary = new(0, 0, 1920, 1080 - TaskBarHeight);

    // 右側第二台螢幕比較矮，而且靠下對齊：外接矩形的右上角因此是沒有任何螢幕的空白
    private static readonly ScreenArea Secondary = new(1920, 480, 1280, 720);

    private static IReadOnlyList<ScreenArea> Both => [Primary, Secondary];

    private static IReadOnlyList<ScreenArea> Only => [Primary];

    private static WindowPlacement Saved(double left, double top, double width = 1280, double height = 800) =>
        new() { Left = left, Top = top, Width = width, Height = height };

    private static WindowPlacement? Restore(WindowPlacement? saved, IReadOnlyList<ScreenArea> screens) =>
        WindowPlacements.Restore(saved, screens, Primary, MinWidth, MinHeight, TitleBarHeight);

    private static (double Left, double Top) CenteredOnPrimary(double width, double height) =>
        (Primary.Left + ((Primary.Width - width) / 2), Primary.Top + ((Primary.Height - height) / 2));

    [Fact]
    public void Nothing_saved_leaves_the_position_to_the_system()
    {
        Assert.Null(Restore(null, Only));
    }

    [Fact]
    public void A_half_saved_position_is_not_restored()
    {
        Assert.Null(Restore(new WindowPlacement { Left = 100, Top = 100, Width = 1280 }, Only));
    }

    [Fact]
    public void A_position_on_a_screen_that_is_still_there_is_kept()
    {
        WindowPlacement? restored = Restore(Saved(200, 150), Only);

        Assert.Equal(Saved(200, 150), restored);
    }

    [Fact]
    public void A_title_bar_in_the_empty_part_of_the_bounding_box_of_two_screens_is_brought_back()
    {
        // 第二台螢幕右上方的空白：在外接矩形之內，卻不在任何一台螢幕上
        WindowPlacement saved = Saved(2000, 60);

        WindowPlacement? restored = Restore(saved, Both);

        (double left, double top) = CenteredOnPrimary(1280, 800);
        Assert.Equal(left, restored!.Left);
        Assert.Equal(top, restored.Top);
    }

    [Fact]
    public void A_position_on_the_second_screen_is_kept_while_it_is_connected_and_brought_back_once_it_is_gone()
    {
        WindowPlacement saved = Saved(2000, 600);

        WindowPlacement? connected = Restore(saved, Both);
        WindowPlacement? unplugged = Restore(saved, Only);

        Assert.Equal(2000, connected!.Left);
        Assert.Equal(600, connected.Top);
        (double left, double top) = CenteredOnPrimary(1280, 800);
        Assert.Equal(left, unplugged!.Left);
        Assert.Equal(top, unplugged.Top);
    }

    [Fact]
    public void A_title_bar_that_only_covers_the_task_bar_is_brought_back()
    {
        // 工作列不屬於工作區；標題列整個落在工作列上時使用者抓不到視窗
        WindowPlacement saved = Saved(400, Primary.Bottom + 1);

        WindowPlacement? restored = Restore(saved, Only);

        (double _, double top) = CenteredOnPrimary(1280, 800);
        Assert.Equal(top, restored!.Top);
    }

    [Fact]
    public void A_window_hanging_off_an_edge_stays_where_it_is_while_part_of_the_title_bar_is_on_a_work_area()
    {
        WindowPlacement? restored = Restore(Saved(1800, Primary.Bottom - 10), Only);

        Assert.Equal(1800, restored!.Left);
        Assert.Equal(Primary.Bottom - 10, restored.Top);
    }

    [Fact]
    public void A_size_larger_than_its_screen_is_reduced_and_a_tiny_one_is_grown()
    {
        WindowPlacement? huge = Restore(Saved(0, 0, 9000, 9000), Only);
        WindowPlacement? tiny = Restore(Saved(0, 0, 10, 10), Only);

        Assert.Equal(Primary.Width, huge!.Width);
        Assert.Equal(Primary.Height, huge.Height);
        Assert.Equal(MinWidth, tiny!.Width);
        Assert.Equal(MinHeight, tiny.Height);
    }

    [Fact]
    public void The_size_is_limited_by_the_screen_the_window_is_on_not_by_the_largest_one()
    {
        WindowPlacement? restored = Restore(Saved(1920, 600, 1800, 700), Both);

        Assert.Equal(Secondary.Width, restored!.Width);
        Assert.Equal(700, restored.Height);
    }

    [Fact]
    public void Being_maximized_is_restored_along_with_the_bounds_it_returns_to()
    {
        WindowPlacement? restored = Restore(
            new WindowPlacement { Left = 100, Top = 100, Width = 1280, Height = 800, IsMaximized = true },
            Only);

        Assert.True(restored!.IsMaximized);
        Assert.Equal(1280, restored.Width);
    }
}
