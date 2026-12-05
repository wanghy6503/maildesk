using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Compose;

/// <summary>回覆與全部回覆的收件者與副本，以及兩者之間的互轉。</summary>
public static class ReplyRecipients
{
    /// <summary>
    /// 回覆的收件者：來源有回覆地址而且第一個不是我時為回覆地址；否則來源的寄件者是我時為來源的收件者
    /// （回覆自己寄出的郵件）；否則為來源的寄件者。以等價形式去重。
    /// </summary>
    public static IReadOnlyList<EmailAddress> ForReply(SourceMessage source, MyAddresses me) => Reply(source, me).To;

    /// <summary>
    /// 全部回覆：收件者同 <see cref="ForReply"/>。副本在使用回覆地址或寄件者時是來源的收件者加副本，
    /// 回覆自己寄出的郵件時是來源的副本；再去掉我的位址、與來源寄件者等價的位址與已在收件者中的位址，以等價形式去重。
    /// 密件副本一律是空的。
    /// </summary>
    public static DraftAddresses ForReplyAll(SourceMessage source, MyAddresses me)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(me);
        (IReadOnlyList<EmailAddress> to, bool fromMe) = Reply(source, me);
        IEnumerable<EmailAddress> candidates = fromMe ? source.Cc : source.To.Concat(source.Cc);
        HashSet<string> excluded = new(to.Select(address => AddressEquivalence.Normalize(address.Address)), StringComparer.Ordinal);
        if (source.From is { } from)
        {
            excluded.Add(AddressEquivalence.Normalize(from.Address));
        }

        IReadOnlyList<EmailAddress> cc = AddressEquivalence.Deduplicate(
            candidates.Where(address => !me.IsMe(address) && !excluded.Contains(AddressEquivalence.Normalize(address.Address))));
        return new DraftAddresses(to, cc, []);
    }

    /// <summary>
    /// 可以全部回覆：全部回覆的收件者超過一位，或副本不是空的。不可以時全部回覆的命令不可用
    /// （原因是這封郵件沒有其他收件者）。
    /// </summary>
    public static bool CanReplyAll(SourceMessage source, MyAddresses me)
    {
        DraftAddresses all = ForReplyAll(source, me);
        return all.To.Count > 1 || all.Cc.Count > 0;
    }

    /// <summary>
    /// 把既有的回覆或全部回覆草稿轉為另一種：
    /// 回覆轉全部回覆時，把全部回覆比回覆多出來、而且不在草稿任何欄位中的位址加進副本（只增加，不移除）；
    /// 全部回覆轉回覆時，從收件者與副本去掉只屬於全部回覆的位址，但使用者手動加入的位址不去掉。
    /// 種類相同或不是這兩種之間的轉換時原樣傳回。比較一律使用等價形式。
    /// </summary>
    /// <param name="current">草稿目前的收件者、副本與密件副本。</param>
    /// <param name="manualAddresses">使用者手動加入的位址。</param>
    /// <param name="from">草稿目前的種類。</param>
    /// <param name="to">要轉成的種類。</param>
    /// <param name="source">草稿的來源郵件。</param>
    /// <param name="me">我的位址。</param>
    public static DraftAddresses Convert(
        DraftAddresses current,
        IEnumerable<string> manualAddresses,
        DraftKind from,
        DraftKind to,
        SourceMessage source,
        MyAddresses me)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(manualAddresses);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(me);

        HashSet<string> replyTo = new(ForReply(source, me).Select(address => AddressEquivalence.Normalize(address.Address)), StringComparer.Ordinal);
        DraftAddresses all = ForReplyAll(source, me);
        List<EmailAddress> extras = [.. all.To.Concat(all.Cc).Where(address => !replyTo.Contains(AddressEquivalence.Normalize(address.Address)))];

        if (from == DraftKind.Reply && to == DraftKind.ReplyAll)
        {
            HashSet<string> present = new(current.All.Select(address => AddressEquivalence.Normalize(address.Address)), StringComparer.Ordinal);
            List<EmailAddress> added = [.. extras.Where(address => !present.Contains(AddressEquivalence.Normalize(address.Address)))];
            return current with { Cc = [.. current.Cc, .. added] };
        }

        if (from == DraftKind.ReplyAll && to == DraftKind.Reply)
        {
            HashSet<string> manual = new(manualAddresses.Select(AddressEquivalence.Normalize), StringComparer.Ordinal);
            HashSet<string> removable = new(
                extras.Select(address => AddressEquivalence.Normalize(address.Address)).Where(address => !manual.Contains(address)),
                StringComparer.Ordinal);
            bool Keep(EmailAddress address) => !removable.Contains(AddressEquivalence.Normalize(address.Address));
            return current with { To = [.. current.To.Where(Keep)], Cc = [.. current.Cc.Where(Keep)] };
        }

        return current;
    }

    private static (IReadOnlyList<EmailAddress> To, bool FromMe) Reply(SourceMessage source, MyAddresses me)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(me);
        if (source.ReplyTo.Count > 0 && !me.IsMe(source.ReplyTo[0]))
        {
            return (AddressEquivalence.Deduplicate(source.ReplyTo), false);
        }

        if (source.From is { } from && me.IsMe(from))
        {
            return (AddressEquivalence.Deduplicate(source.To), true);
        }

        return (source.From is { } sender ? [sender] : [], false);
    }
}
