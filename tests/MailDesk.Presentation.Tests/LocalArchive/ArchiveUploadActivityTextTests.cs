using MailDesk.Core.LocalArchive;
using MailDesk.Core.Operations;
using MailDesk.Presentation.ActivityDetails;
using MailDesk.Presentation.Tests.Mailbox;

namespace MailDesk.Presentation.Tests.LocalArchive;

/// <summary>活動明細中上傳的列：動作與上傳特有的失敗原因都有自己的說明，不落到一般的說法。</summary>
public sealed class ArchiveUploadActivityTextTests : IDisposable
{
    private readonly CultureScope _culture = CultureScope.Chinese();

    public void Dispose() => _culture.Dispose();

    [Fact]
    public void The_upload_action_and_its_own_failure_reasons_have_their_own_text()
    {
        Assert.Equal("上傳到帳號", ActivityText.Action(ArchiveUploads.ActivityAction));
        string unknown = ActivityText.Reason(new ActivityError(string.Empty, "SomethingNew", null))!;

        Assert.NotEqual(unknown, ActivityText.Reason(new ActivityError(string.Empty, ArchiveUploads.ContentMissing, null)));
        Assert.Contains("Message-ID", ActivityText.Reason(new ActivityError(string.Empty, ArchiveUploads.ResultUnknown, null)), StringComparison.Ordinal);
    }
}
