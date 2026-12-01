using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Tests.Commands;

namespace MailDesk.Presentation.Tests.Feedback;

public sealed class ConfirmationServiceTests
{
    private readonly RecordingConfirmationPresenter _presenter = new();
    private readonly ConfirmationService _confirmations;

    public ConfirmationServiceTests() => _confirmations = new ConfirmationService(_presenter);

    [Fact]
    public async Task Requests_are_shown_one_at_a_time_in_the_order_they_were_made()
    {
        Task<ConfirmationResult> first = _confirmations.ConfirmAsync(Request("First"));
        Task<ConfirmationResult> second = _confirmations.ConfirmAsync(Request("Second"));
        Task<ConfirmationResult> third = _confirmations.ConfirmAsync(Request("Third"));

        Assert.Equal(["First"], _presenter.Shown.Select(shown => shown.Dialog.Title));

        _presenter.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        await first;
        Assert.Equal(["First", "Second"], _presenter.Shown.Select(shown => shown.Dialog.Title));

        _presenter.Shown[1].Result.SetResult(ConfirmationResult.Cancelled);
        await second;
        Assert.Equal(["First", "Second", "Third"], _presenter.Shown.Select(shown => shown.Dialog.Title));

        _presenter.Shown[2].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Secondary, false));
        Assert.Equal(ConfirmationChoice.Secondary, (await third).Choice);
    }

    [Fact]
    public void A_destructive_confirmation_makes_cancel_the_default_button()
    {
        _confirmations.ConfirmAsync(Request("Delete") with { IsDestructive = true });

        Assert.Equal(ConfirmationChoice.Cancel, _presenter.Shown.Single().Dialog.DefaultChoice);
        Assert.True(_presenter.Shown.Single().Dialog.IsDestructive);
    }

    [Fact]
    public void A_confirmation_that_is_not_destructive_makes_the_primary_action_the_default_button()
    {
        _confirmations.ConfirmAsync(Request("Move"));

        Assert.Equal(ConfirmationChoice.Primary, _presenter.Shown.Single().Dialog.DefaultChoice);
    }

    [Fact]
    public void The_cancel_text_defaults_to_cancel_and_the_optional_parts_pass_through()
    {
        using var culture = new UiCultureScope("en");

        _confirmations.ConfirmAsync(Request("Close") with { SecondaryText = "Close without saving", DontAskAgainText = "Don't ask again" });
        _confirmations.ConfirmAsync(Request("Other") with { CancelText = "Keep editing" });
        _presenter.Shown[0].Result.SetResult(ConfirmationResult.Cancelled);

        ConfirmationDialog first = _presenter.Shown[0].Dialog;
        Assert.Equal(("Cancel", "Close without saving", "Don't ask again"), (first.CancelText, first.SecondaryText, first.DontAskAgainText));
        Assert.Equal("Keep editing", _presenter.Shown[1].Dialog.CancelText);
    }

    [Fact]
    public async Task The_users_choice_and_the_dont_ask_again_box_are_returned()
    {
        Task<ConfirmationResult> result = _confirmations.ConfirmAsync(Request("Delete") with { DontAskAgainText = "Don't ask again" });

        _presenter.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, true));

        Assert.Equal(new ConfirmationResult(ConfirmationChoice.Primary, true), await result);
    }

    [Fact]
    public async Task Cancelling_never_reports_dont_ask_again()
    {
        Task<ConfirmationResult> result = _confirmations.ConfirmAsync(Request("Delete") with { DontAskAgainText = "Don't ask again" });

        _presenter.Shown[0].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Cancel, true));

        Assert.Equal(ConfirmationResult.Cancelled, await result);
    }

    [Fact]
    public async Task A_presentation_that_ends_as_cancelled_is_a_cancel()
    {
        Task<ConfirmationResult> result = _confirmations.ConfirmAsync(Request("Delete"));

        _presenter.Shown[0].Result.SetCanceled(TestContext.Current.CancellationToken);

        Assert.Equal(ConfirmationResult.Cancelled, await result);
    }

    [Fact]
    public async Task A_failed_presentation_fails_its_request_without_blocking_the_next_one()
    {
        Task<ConfirmationResult> failing = _confirmations.ConfirmAsync(Request("First"));
        Task<ConfirmationResult> next = _confirmations.ConfirmAsync(Request("Second"));

        _presenter.Shown[0].Result.SetException(new InvalidOperationException("The window is closing."));

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing);
        Assert.Equal(2, _presenter.Shown.Count);
        _presenter.Shown[1].Result.SetResult(new ConfirmationResult(ConfirmationChoice.Primary, false));
        Assert.Equal(ConfirmationChoice.Primary, (await next).Choice);
    }

    private static ConfirmationRequest Request(string title) => new(title, "This cannot be undone.", "Delete 3 conversations");
}
