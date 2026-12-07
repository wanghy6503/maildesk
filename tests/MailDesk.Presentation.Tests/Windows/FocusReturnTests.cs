using MailDesk.Presentation.Windows;

namespace MailDesk.Presentation.Tests.Windows;

public sealed class FocusReturnTests
{
    [Theory]
    [InlineData(true, true, true, FocusReturnTarget.Opener)]
    [InlineData(true, true, false, FocusReturnTarget.Opener)]
    [InlineData(true, false, true, FocusReturnTarget.MainWindow)]
    [InlineData(true, false, false, FocusReturnTarget.None)]
    public void Closing_the_active_window_returns_to_its_opener_then_to_the_main_window_and_never_brings_back_a_hidden_one(
        bool wasActive,
        bool openerShown,
        bool mainShown,
        FocusReturnTarget expected)
    {
        Assert.Equal(expected, FocusReturn.Choose(wasActive, openerShown, mainShown));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Closing_a_window_that_was_not_active_moves_no_focus(bool openerShown, bool mainShown)
    {
        Assert.Equal(FocusReturnTarget.None, FocusReturn.Choose(closedWindowWasActive: false, openerShown, mainShown));
    }

    [Fact]
    public void A_window_opened_from_the_main_window_returns_to_it_only_while_it_is_shown()
    {
        // 開啟它的就是主視窗：主視窗縮到系統匣之後關閉這個視窗，不把主視窗叫出來
        Assert.Equal(FocusReturnTarget.Opener, FocusReturn.Choose(true, openerShown: true, mainWindowShown: true));
        Assert.Equal(FocusReturnTarget.None, FocusReturn.Choose(true, openerShown: false, mainWindowShown: false));
    }
}
