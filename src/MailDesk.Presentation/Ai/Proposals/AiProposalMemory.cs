using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Proposals;

/// <summary>
/// 「這次對話中同類的動作不再詢問」：以（用戶端、對話或工作階段、帳號、種類）為範圍，只保存在記憶體，應用程式結束時消失。
/// 只接受整理類；草稿與寄送類一律逐次確認。可以從任何執行緒呼叫。
/// </summary>
/// <remarks>
/// 記住的提案仍經過同一個執行路徑（再次檢查存取政策、記錄結果、可以復原），只是不再等使用者按下「採用」。
/// </remarks>
public sealed class AiProposalMemory
{
    private readonly Lock _gate = new();
    private readonly HashSet<Key> _remembered = [];

    /// <summary>記住一個範圍。</summary>
    /// <exception cref="ArgumentException"><paramref name="kind"/> 不是整理類。</exception>
    public void Remember(AiProposalOrigin origin, AccountId account, AiProposalKind kind)
    {
        ArgumentNullException.ThrowIfNull(origin);
        if (!AiProposalRules.IsOrganize(kind))
        {
            throw new ArgumentException($"Only organizing proposals can be remembered, not {kind}.", nameof(kind));
        }

        lock (_gate)
        {
            _remembered.Add(new Key(origin.Client, origin.SessionId, account, kind));
        }
    }

    /// <summary>提案落在記住的範圍內：整理類，而且同一個用戶端、對話、帳號與種類已記住。</summary>
    public bool Covers(AiProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (!proposal.IsOrganize)
        {
            return false;
        }

        lock (_gate)
        {
            return _remembered.Contains(new Key(proposal.Origin.Client, proposal.Origin.SessionId, proposal.Account, proposal.Kind));
        }
    }

    /// <summary>對話或工作階段結束：忘記它所有記住的範圍。</summary>
    public void Forget(AiClientKind client, string sessionId)
    {
        ArgumentNullException.ThrowIfNull(sessionId);
        lock (_gate)
        {
            _remembered.RemoveWhere(key => key.Client == client && key.SessionId == sessionId);
        }
    }

    private readonly record struct Key(AiClientKind Client, string SessionId, AccountId Account, AiProposalKind Kind);
}
