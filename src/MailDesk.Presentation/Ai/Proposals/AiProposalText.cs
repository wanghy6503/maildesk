using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>提案的來源、種類、狀態與失敗原因的介面文字。來源的名稱是不可信的文字，只代入格式字串。</summary>
public static class AiProposalText
{
    /// <summary>來源：「詢問信箱」的助手，或「外部代理「名稱」」。</summary>
    public static string Source(AiProposalOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        return origin.Client == AiClientKind.Mcp
            ? AiProposalStrings.Format("Source.Mcp", DisplayName(origin))
            : AiProposalStrings.Get("Source.Assistant");
    }

    /// <summary>外部代理的名稱；沒有名稱時是「外部代理」的通稱。</summary>
    public static string DisplayName(AiProposalOrigin origin)
    {
        ArgumentNullException.ThrowIfNull(origin);
        string name = origin.DisplayName.Trim();
        return name.Length == 0 ? AiProposalStrings.Get("Source.UnnamedAgent") : name;
    }

    /// <summary>種類的名稱（例如「封存」「建立回覆草稿」）。</summary>
    public static string Kind(AiProposalKind kind) => AiProposalStrings.Get("Kind." + kind);

    /// <summary>狀態：待確認、處理中、已採用、已拒絕、已過期、執行失敗與原因。</summary>
    public static string Status(AiProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (proposal.IsApplying)
        {
            return AiProposalStrings.Get("Status.Applying");
        }

        return proposal.Status == AiProposalStatus.Failed && proposal.Failure is { } failure
            ? AiProposalStrings.Format("Status.FailedBecause", Failure(failure))
            : AiProposalStrings.Get("Status." + proposal.Status);
    }

    /// <summary>失敗的原因。不允許時不說明是哪一項。</summary>
    public static string Failure(AiProposalFailure failure) => AiProposalStrings.Get("Failure." + failure);
}
