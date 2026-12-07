using MailDesk.Core.Mailbox;
using MailDesk.Presentation.LocalArchive;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.LocalArchive;

/// <summary>
/// 上傳目的地的選擇器：一開始反白第一個目的地，選定、確定或取消各讓結果完成一次，第一個決定的結果不會被之後的改變取代。
/// </summary>
public sealed class UploadDestinationPickerViewModelTests : IDisposable
{
    private static readonly UploadDestination Inbox = new(new AccountId(1), "工作", new FolderId(11), "收件匣");
    private static readonly UploadDestination Archive = new(new AccountId(1), "工作", new FolderId(12), "封存");

    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void The_first_destination_is_highlighted_and_can_be_uploaded_to()
    {
        var picker = new UploadDestinationPickerViewModel([Inbox, Archive]);

        Assert.Equal(Inbox, picker.Selected);
        Assert.True(picker.CanUpload);
        Assert.False(picker.Result.IsCompleted);
        Assert.NotEmpty(picker.Title);
        Assert.NotEmpty(picker.Message);
    }

    [Fact]
    public async Task Confirming_the_highlighted_destination_completes_the_result_with_it()
    {
        var picker = new UploadDestinationPickerViewModel([Inbox, Archive]) { Selected = Archive };

        Assert.True(picker.Confirm());

        Assert.Equal(Archive, await picker.Result);
    }

    [Fact]
    public async Task Choosing_a_destination_completes_the_result_and_later_changes_do_not_replace_it()
    {
        var picker = new UploadDestinationPickerViewModel([Inbox, Archive]);

        picker.Choose(Archive);
        picker.Selected = Inbox;
        picker.Cancel();

        Assert.Equal(Archive, await picker.Result);
    }

    [Fact]
    public async Task Cancelling_completes_the_result_without_a_destination()
    {
        var picker = new UploadDestinationPickerViewModel([Inbox, Archive]);

        picker.Cancel();
        picker.Confirm();

        Assert.Null(await picker.Result);
    }

    [Fact]
    public void A_picker_without_destinations_is_refused()
    {
        Assert.Throws<ArgumentException>(() => new UploadDestinationPickerViewModel([]));
    }
}
