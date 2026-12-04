using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;

namespace MailDesk.Infrastructure.Tests.Protocols;

/// <summary>寫入類命令的回應碼分類，以及它們在失敗時要分辨的回應碼。</summary>
public sealed class ImapWriteCommandTests
{
    public static TheoryData<ImapOperation, string[], MailErrorReason, string> WriteResponses => new()
    {
        { ImapOperation.Copy, ["TRYCREATE"], MailErrorReason.FolderMissing, "UID COPY NO [TRYCREATE]" },
        { ImapOperation.Move, ["TRYCREATE"], MailErrorReason.FolderMissing, "UID MOVE NO [TRYCREATE]" },
        { ImapOperation.Move, ["NONEXISTENT"], MailErrorReason.FolderMissing, "UID MOVE NO [NONEXISTENT]" },
        { ImapOperation.Store, ["NOPERM"], MailErrorReason.AccessBlocked, "UID STORE NO [NOPERM]" },
        { ImapOperation.Expunge, ["NOPERM"], MailErrorReason.AccessBlocked, "EXPUNGE NO [NOPERM]" },
        { ImapOperation.Copy, ["OVERQUOTA"], MailErrorReason.ServerFailure, "UID COPY NO [OVERQUOTA]" },
        { ImapOperation.Store, ["SERVERBUG"], MailErrorReason.ServerFailure, "UID STORE NO [SERVERBUG]" },

        // 以讀寫開啟時沒有回應碼的 NO，與 EXAMINE 一樣表示資料夾不存在
        { ImapOperation.Select, [], MailErrorReason.FolderMissing, "SELECT NO" },
        { ImapOperation.Select, ["NOPERM"], MailErrorReason.AccessBlocked, "SELECT NO [NOPERM]" },
    };

    [Theory]
    [MemberData(nameof(WriteResponses))]
    public void A_no_reply_to_a_write_command_is_classified_by_its_response_code(
        ImapOperation operation,
        string[] codes,
        MailErrorReason expected,
        string diagnostic)
    {
        MailError error = ImapErrorClassifier.ClassifyResponse(operation, bad: false, codes);

        Assert.Equal(expected, error.Reason);
        Assert.Equal(diagnostic, error.Diagnostic);
    }

    [Fact]
    public void Over_quota_and_a_server_bug_share_a_reason_but_stay_apart_through_their_response_code()
    {
        MailError quota = ImapErrorClassifier.ClassifyResponse(ImapOperation.Copy, bad: false, ["OVERQUOTA"]);
        MailError bug = ImapErrorClassifier.ClassifyResponse(ImapOperation.Copy, bad: false, ["SERVERBUG"]);

        Assert.Equal(quota.Reason, bug.Reason);
        Assert.True(ImapErrorClassifier.HasResponseCode(quota, "OVERQUOTA"));
        Assert.False(ImapErrorClassifier.HasResponseCode(bug, "OVERQUOTA"));
        Assert.False(ImapErrorClassifier.HasResponseCode(new MailError(MailErrorReason.ServerFailure, null), "OVERQUOTA"));
    }
}
