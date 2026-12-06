using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Operations;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>
/// 使用者確認的參數能不能執行：搬移的目的地與標籤屬於提案的帳號、喚回時間晚於現在、收件者都是位址、寄送要求至少有一位收件者、
/// 寄件身分屬於草稿的帳號。卡片以它說明問題，執行者在改為處理中之前再檢查一次。
/// </summary>
/// <remarks>只能在介面執行緒上呼叫（讀取 <see cref="IMailOperationFacts"/>）。</remarks>
public static class AiProposalChecks
{
    /// <summary>可以執行時為 <see langword="null"/>；否則是說明問題的資源鍵（<see cref="AiProposalStrings"/>）。</summary>
    /// <param name="proposal">提案。</param>
    /// <param name="decision">使用者確認的參數與選擇。</param>
    /// <param name="facts">帳號的資料夾與標籤。</param>
    /// <param name="identities">所有啟用中帳號的寄件身分。</param>
    /// <param name="now">現在。</param>
    public static string? Find(
        AiProposal proposal,
        AiProposalDecision decision,
        IMailOperationFacts facts,
        IReadOnlyList<SendingIdentity> identities,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        ArgumentNullException.ThrowIfNull(decision);
        ArgumentNullException.ThrowIfNull(facts);
        ArgumentNullException.ThrowIfNull(identities);
        if (!AiProposalRules.Fits(proposal.Kind, decision.Parameters))
        {
            return "Invalid.Parameters";
        }

        switch (decision.Parameters)
        {
            case MoveParameters move:
                return MoveTargetsOf(proposal.Account, facts).Any(target => target.Id == move.Destination) ? null : "Invalid.Destination";

            case LabelParameters label:
                if (label.Add.Intersect(label.Remove).Any())
                {
                    return "Invalid.LabelBoth";
                }

                HashSet<FolderId> labels = [.. LabelsOf(proposal.Account, facts).Select(folder => folder.Id)];
                return label.Add.Concat(label.Remove).All(labels.Contains) ? null : "Invalid.Label";

            case SnoozeParameters snooze:
                return snooze.Until > now ? null : "Invalid.SnoozeTime";

            case DraftParameters draft:
                return Draft(proposal, draft, decision.Identity, identities);

            case ReplyDraftParameters reply:
                return proposal.Parameters is ReplyDraftParameters original && original.Message == reply.Message ? null : "Invalid.Parameters";

            default:
                return null;
        }
    }

    /// <summary>帳號可以作為搬移目的地的資料夾與標籤（與移動選擇器相同）；帳號已不存在時是空的。</summary>
    public static IReadOnlyList<MoveTarget> MoveTargetsOf(AccountId account, IMailOperationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.Account(account) is { } known ? MoveTargets.For(facts.Collections(account), known.UsesLabels, current: null) : [];
    }

    /// <summary>帳號的一般標籤（與標籤選擇器相同，不含有角色的標籤），依資料夾樹的顯示順序。</summary>
    public static IReadOnlyList<MailFolder> LabelsOf(AccountId account, IMailOperationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return [.. Flatten(facts.Collections(account)).Where(folder => folder is { IsLabel: true, Role: FolderRole.General })];
    }

    private static string? Draft(AiProposal proposal, DraftParameters draft, IdentityId? identity, IReadOnlyList<SendingIdentity> identities)
    {
        if (draft.Account != proposal.Account)
        {
            return "Invalid.Parameters";
        }

        if (!draft.To.Concat(draft.Cc).Concat(draft.Bcc).All(AiProposalDrafts.IsAddress))
        {
            return "Invalid.Recipients";
        }

        if (proposal.Kind == AiProposalKind.RequestSend && draft.To.Count == 0)
        {
            return "Invalid.NoRecipient";
        }

        if (draft.Subject.Any(char.IsControl))
        {
            return "Invalid.Subject";
        }

        List<SendingIdentity> ofAccount = [.. identities.Where(candidate => candidate.Account == proposal.Account)];
        if (ofAccount.Count == 0)
        {
            return "Invalid.NoIdentity";
        }

        return identity is { } chosen && !ofAccount.Exists(candidate => candidate.Id == chosen) ? "Invalid.Identity" : null;
    }

    private static IEnumerable<MailFolder> Flatten(IReadOnlyList<MailFolder> folders) =>
        folders.SelectMany(folder => Flatten(folder.Children).Prepend(folder));
}
