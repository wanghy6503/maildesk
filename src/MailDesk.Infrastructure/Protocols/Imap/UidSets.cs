using MailDesk.Core.Sync;

namespace MailDesk.Infrastructure.Protocols.Imap;

/// <summary>
/// UID 集合的壓縮與拆分。送往伺服器的集合壓縮成區間、一律寫出明確的上下界（不使用 <c>*</c>），
/// 並拆成多個命令，讓每個命令不超過 8,000 位元組（伺服器普遍接受的命令長度），涵蓋的 UID 數也不超過伺服器的 MESSAGELIMIT。
/// </summary>
public static class UidSets
{
    /// <summary>
    /// 一個命令中 UID 集合寫法的上限。命令的其餘部分（tag、命令名稱、抓取項目與 CHANGEDSINCE）不超過數百位元組，
    /// 保留 1,000 位元組給它們，整個命令就不會超過 8,000 位元組。
    /// </summary>
    public const int MaxSetLength = 7000;

    /// <summary>把 UID 壓縮成由小到大、互不相鄰的區間；重複的 UID 只算一次。</summary>
    /// <exception cref="ArgumentOutOfRangeException">含有 0：0 不是合法的 UID。</exception>
    public static IReadOnlyList<UidRange> Compress(IEnumerable<uint> uids)
    {
        ArgumentNullException.ThrowIfNull(uids);
        uint[] sorted = [.. uids.Distinct().Order()];
        if (sorted.Length > 0 && sorted[0] == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(uids), "0 is not a valid UID.");
        }

        var ranges = new List<UidRange>();
        int start = 0;
        for (int i = 1; i <= sorted.Length; i++)
        {
            if (i == sorted.Length || sorted[i] != sorted[i - 1] + 1)
            {
                ranges.Add(new UidRange(sorted[start], sorted[i - 1]));
                start = i;
            }
        }

        return ranges;
    }

    /// <summary>IMAP 的序列集合寫法，例如 <c>1:5,7,9:12</c>。</summary>
    public static string Format(IReadOnlyList<UidRange> ranges)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        return string.Join(',', ranges.Select(r => r.ToString()));
    }

    /// <summary>
    /// 把由小到大的區間拆成多段，每段的寫法不超過 <paramref name="maxLength"/> 個字元、涵蓋的 UID 數不超過
    /// <paramref name="maxUids"/>（超過的區間會被切開）。各段依序排列，合起來與原本的集合相同。
    /// </summary>
    /// <param name="ranges">由小到大、互不重疊的區間，例如 <see cref="Compress"/> 的結果。</param>
    /// <param name="maxLength">每段寫法的字元上限；至少要容納一個最長的區間（21 個字元）。</param>
    /// <param name="maxUids">每段涵蓋的 UID 數上限；沒有限制時為 <see langword="null"/>。</param>
    public static IReadOnlyList<IReadOnlyList<UidRange>> Split(IReadOnlyList<UidRange> ranges, int maxLength, uint? maxUids)
    {
        ArgumentNullException.ThrowIfNull(ranges);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxLength, 21);
        if (maxUids == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxUids), "A UID limit is a positive number.");
        }

        var chunks = new List<IReadOnlyList<UidRange>>();
        var current = new List<UidRange>();
        int length = 0;
        ulong count = 0;
        foreach (UidRange original in ranges)
        {
            UidRange? remaining = original;
            while (remaining is { } range)
            {
                // 這一段的 UID 數已達上限時，區間只放得下剩餘的額度，其餘留給下一段
                UidRange piece = range;
                remaining = null;
                if (maxUids is { } limit)
                {
                    ulong room = limit - count;
                    if (room == 0)
                    {
                        Flush();
                        room = limit;
                    }

                    if (range.Count > room)
                    {
                        uint last = range.First + (uint)room - 1;
                        piece = new UidRange(range.First, last);
                        remaining = new UidRange(last + 1, range.Last);
                    }
                }

                int pieceLength = piece.ToString().Length + (current.Count > 0 ? 1 : 0);
                if (current.Count > 0 && length + pieceLength > maxLength)
                {
                    Flush();
                    remaining = range;
                    continue;
                }

                current.Add(piece);
                length += pieceLength;
                count += piece.Count;
            }
        }

        Flush();
        return chunks;

        void Flush()
        {
            if (current.Count > 0)
            {
                chunks.Add(current);
                current = [];
            }

            length = 0;
            count = 0;
        }
    }

}
