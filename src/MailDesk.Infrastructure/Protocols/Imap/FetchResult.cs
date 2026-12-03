using MailDesk.Core.Accounts;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>
/// 一次抓取的結果。抓取一定會交回收到的資料，即使途中失敗；但只有完整的結果能用來推論刪除：
/// <see cref="ExistingUids"/> 在結果不完整時擲出例外，呼叫端不可能在不完整的回應上誤判「沒有回傳的 UID 已被刪除」。
/// </summary>
/// <typeparam name="T">摘要的型別。</typeparam>
public sealed class FetchResult<T>
{
    private readonly bool _onlyChanges;

    internal FetchResult(IReadOnlyList<T> items, IReadOnlyList<uint> vanished, bool messageLimitReached, MailError? error, bool onlyChanges, Func<T, uint> uidOf)
    {
        Items = items;
        Vanished = vanished;
        MessageLimitReached = messageLimitReached;
        Error = error;
        _onlyChanges = onlyChanges;
        UidOf = uidOf;
    }

    /// <summary>
    /// 收到的摘要，依 UID 由小到大；每個 UID 最多一筆。結果不完整時是中斷前已收到的部分，仍然正確，可以寫入。
    /// </summary>
    public IReadOnlyList<T> Items { get; }

    /// <summary>
    /// 伺服器明確回報已被刪除的 UID（以 CHANGEDSINCE 抓取而 QRESYNC 已啟用時的 VANISHED），由小到大。
    /// 這是伺服器的陳述，不是推論，結果不完整時也可以套用。
    /// </summary>
    public IReadOnlyList<uint> Vanished { get; }

    /// <summary>
    /// 伺服器回應帶有 <c>[MESSAGELIMIT]</c>：它只處理了範圍的一部分。結果因此不完整；範圍要在下一次重做。
    /// </summary>
    public bool MessageLimitReached { get; }

    /// <summary>
    /// 造成結果不完整的錯誤（斷線、逾時、伺服器以 NO 或 BAD 結束等）；完整或只因 <see cref="MessageLimitReached"/> 不完整時為
    /// <see langword="null"/>。連線是否還能用看工作階段的 <see cref="ImapSession.IsConnected"/>。
    /// </summary>
    public MailError? Error { get; }

    /// <summary>伺服器的回應涵蓋了整個要求的範圍。</summary>
    public bool IsComplete => Error is null && !MessageLimitReached;

    /// <summary>
    /// 範圍內伺服器上存在的 UID：完整的結果中有摘要的 UID。範圍內本機有而這裡沒有的 UID 就是已被刪除的。
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// 結果不完整，或這是只取得變更的抓取（CHANGEDSINCE）：兩者都不能推論哪些 UID 不存在。
    /// </exception>
    public IReadOnlySet<uint> ExistingUids
    {
        get
        {
            if (!IsComplete)
            {
                throw new InvalidOperationException("The fetch result is incomplete, so missing UIDs cannot be taken as deleted.");
            }

            if (_onlyChanges)
            {
                throw new InvalidOperationException("A fetch of changes since a mod-sequence only returns changed messages, so missing UIDs cannot be taken as deleted.");
            }

            return Items.Select(UidOf).ToHashSet();
        }
    }

    private Func<T, uint> UidOf { get; }
}
