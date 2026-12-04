using System.Globalization;

namespace MailDesk.Core.Sync;

/// <summary>
/// UID 的閉區間 <c>[First, Last]</c>。送往伺服器的範圍一律寫出明確的上下界，不使用 <c>*</c>：
/// 有些伺服器對含 <c>*</c> 的範圍處理錯誤，而且資料夾是空的時候 <c>*</c> 代表哪一封並不明確。
/// </summary>
/// <remarks>預設值不是合法的範圍，只能由建構式取得。</remarks>
public readonly record struct UidRange
{
    private readonly uint _first;
    private readonly uint _last;

    /// <exception cref="ArgumentOutOfRangeException"><paramref name="first"/> 是 0，或 <paramref name="last"/> 小於 <paramref name="first"/>。</exception>
    public UidRange(uint first, uint last)
    {
        ArgumentOutOfRangeException.ThrowIfZero(first);
        ArgumentOutOfRangeException.ThrowIfLessThan(last, first);
        _first = first;
        _last = last;
    }

    /// <exception cref="InvalidOperationException">這是未經建構的預設值。</exception>
    public uint First => _first != 0 ? _first : throw Uninitialised();

    /// <exception cref="InvalidOperationException">這是未經建構的預設值。</exception>
    public uint Last => _first != 0 ? _last : throw Uninitialised();

    /// <summary>範圍涵蓋的 UID 個數；伺服器上實際存在的郵件可能比較少。</summary>
    public uint Count => Last - First + 1;

    public bool Contains(uint uid) => uid >= First && uid <= Last;

    /// <summary>IMAP 的序列集合寫法，例如 <c>7</c> 或 <c>1:1024</c>。</summary>
    public override string ToString() =>
        _first == 0 ? string.Empty
        : _first == _last ? _first.ToString(CultureInfo.InvariantCulture)
        : string.Create(CultureInfo.InvariantCulture, $"{_first}:{_last}");

    private static InvalidOperationException Uninitialised() => new("The UID range has not been initialised.");
}

/// <summary>
/// 伺服器回報的資料夾狀態：開啟資料夾（EXAMINE）或 STATUS 的結果。同步規劃以它和同步檢查點比較，決定這一輪要做的步驟。
/// </summary>
public sealed record FolderServerState
{
    /// <param name="uidValidity">UIDVALIDITY。</param>
    /// <param name="uidNext">
    /// 伺服器回報的 UIDNEXT。有些伺服器不回報或回報 0：開啟資料夾的結果改以最大的 UID 加一代替（空的資料夾是 1），
    /// 並把 <paramref name="uidNextEstimated"/> 設為 <see langword="true"/>；STATUS 的結果無法推算，為 <see langword="null"/>。
    /// </param>
    /// <param name="uidNextEstimated"><paramref name="uidNext"/> 是以最大的 UID 推算的，不是伺服器回報的。</param>
    /// <param name="highestModSeq">HIGHESTMODSEQ。伺服器沒有 CONDSTORE，或回報 0（例如第一次以 CONDSTORE 開啟的信箱）時為 <see langword="null"/>：0 不能當成基準。</param>
    /// <param name="count">郵件數。</param>
    /// <param name="unseen">未讀數；只有 STATUS 提供，開啟資料夾的結果為 <see langword="null"/>。</param>
    /// <exception cref="ArgumentException">任何一個值不合法。</exception>
    public FolderServerState(uint uidValidity, uint? uidNext, bool uidNextEstimated, ulong? highestModSeq, int count, int? unseen)
    {
        ArgumentOutOfRangeException.ThrowIfZero(uidValidity);
        if (uidNext == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(uidNext), "A UIDNEXT that is not a positive number is passed as null.");
        }

        if (uidNextEstimated && uidNext is null)
        {
            throw new ArgumentException("An estimated UIDNEXT needs its value.", nameof(uidNextEstimated));
        }

        if (highestModSeq == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(highestModSeq), "A HIGHESTMODSEQ of 0 is not a baseline and is passed as null.");
        }

        ArgumentOutOfRangeException.ThrowIfNegative(count);
        if (unseen < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(unseen), "The unseen count cannot be negative.");
        }

        UidValidity = uidValidity;
        UidNext = uidNext;
        UidNextEstimated = uidNextEstimated;
        HighestModSeq = highestModSeq;
        Count = count;
        Unseen = unseen;
    }

    public uint UidValidity { get; }

    /// <summary>下一個 UID；STATUS 沒有回報時為 <see langword="null"/>。</summary>
    public uint? UidNext { get; }

    /// <summary>
    /// <see cref="UidNext"/> 是以最大的 UID 推算的。最新的郵件被刪除時推算值會變小，所以不能以它變小判斷伺服器重建了資料夾。
    /// </summary>
    public bool UidNextEstimated { get; }

    /// <summary>HIGHESTMODSEQ；沒有可用的值時為 <see langword="null"/>。</summary>
    public ulong? HighestModSeq { get; }

    public int Count { get; }

    /// <summary>未讀數；只有 STATUS 提供。</summary>
    public int? Unseen { get; }
}

/// <summary>
/// 同步使用的伺服器能力：驗證之後伺服器宣告的能力，再套用伺服器特例的結果（例如對某些伺服器不啟用 QRESYNC）。
/// 能力只由伺服器宣告決定，不由供應者的種類推測。
/// </summary>
public sealed record ServerCapabilities
{
    private readonly uint? _messageLimit;

    /// <summary>CONDSTORE：可以取得 MODSEQ 並以 CHANGEDSINCE 只取得變更。啟用 QRESYNC 時一定也是 <see langword="true"/>。</summary>
    public bool CondStore { get; init; }

    /// <summary>QRESYNC 已在這條連線上以 ENABLE 啟用：變更的抓取可以一併取得被刪除的 UID（VANISHED）。</summary>
    public bool QResync { get; init; }

    /// <summary>ESEARCH：搜尋可以只回傳數量或最大值。</summary>
    public bool ESearch { get; init; }

    public bool Idle { get; init; }

    /// <summary>LIST-STATUS：列出資料夾時一併取得各資料夾的狀態。</summary>
    public bool ListStatus { get; init; }

    /// <summary>PREVIEW：摘要可以包含伺服器產生的預覽文字。</summary>
    public bool Preview { get; init; }

    /// <summary>Gmail 的擴充（X-GM-EXT-1）：帳號使用標籤，郵件有 X-GM-MSGID、X-GM-THRID、X-GM-LABELS。</summary>
    public bool GmailExtensions { get; init; }

    /// <summary>
    /// MOVE：一個 <c>UID MOVE</c> 就把郵件搬到另一個資料夾。沒有這個能力時只能以複製、標記刪除、
    /// 只清除指定郵件的三步代替，所以也需要 <see cref="UidPlus"/>。
    /// </summary>
    public bool Move { get; init; }

    /// <summary>
    /// UIDPLUS：<c>UID EXPUNGE</c> 只清除指定的 UID，其他用戶端剛標記刪除的郵件不受影響。
    /// 沒有這個能力時不送出任何清除命令，使用者明確確認的清空資料夾除外。
    /// </summary>
    public bool UidPlus { get; init; }

    /// <summary>單一命令可以涵蓋的 UID 數上限（MESSAGELIMIT）；沒有限制時為 <see langword="null"/>。</summary>
    /// <exception cref="ArgumentOutOfRangeException">設定為 0。</exception>
    public uint? MessageLimit
    {
        get => _messageLimit;
        init => _messageLimit = value == 0
            ? throw new ArgumentOutOfRangeException(nameof(value), "A message limit is a positive number.")
            : value;
    }
}

/// <summary>
/// 一個被同步的資料夾的同步檢查點。<c>[SyncedMinUid, UidNext)</c> 中伺服器上存在的郵件都已寫入副本；
/// 它與涵蓋的資料在同一個交易中寫入，所以重新啟動後從這裡繼續不會漏信。
/// </summary>
public sealed record SyncCheckpoint
{
    /// <param name="uidValidity">檢查點所屬的世代（UIDVALIDITY）；資料夾的每個副本都屬於這個世代。</param>
    /// <param name="uidNext">已同步範圍的上界（不含）。</param>
    /// <param name="syncedMinUid">已同步範圍的下界；1 表示回補已完成。</param>
    /// <param name="highestModSeq">已處理到的 mod-sequence；沒有基準時為 <see langword="null"/>。資料庫以有號 64 位元整數保存，所以不超過 <see cref="long.MaxValue"/>。</param>
    /// <param name="verifiedAt">最近一次完成核對掃描的時間；尚未核對時為 <see langword="null"/>。</param>
    /// <exception cref="ArgumentOutOfRangeException">任何一個值不合法，或不滿足 <c>1 ≤ syncedMinUid ≤ uidNext</c>。</exception>
    public SyncCheckpoint(uint uidValidity, uint uidNext, uint syncedMinUid, ulong? highestModSeq, DateTimeOffset? verifiedAt)
    {
        ArgumentOutOfRangeException.ThrowIfZero(uidValidity);
        ArgumentOutOfRangeException.ThrowIfZero(uidNext);
        ArgumentOutOfRangeException.ThrowIfZero(syncedMinUid);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(syncedMinUid, uidNext);
        if (highestModSeq is 0 or > long.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(highestModSeq), "A mod-sequence baseline is between 1 and 2^63 - 1.");
        }

        UidValidity = uidValidity;
        UidNext = uidNext;
        SyncedMinUid = syncedMinUid;
        HighestModSeq = highestModSeq;
        VerifiedAt = verifiedAt;
    }

    public uint UidValidity { get; }

    public uint UidNext { get; }

    public uint SyncedMinUid { get; }

    public ulong? HighestModSeq { get; }

    public DateTimeOffset? VerifiedAt { get; }

    /// <summary>已同步的範圍 <c>[SyncedMinUid, UidNext − 1]</c>；還沒有同步任何 UID 時為 <see langword="null"/>。</summary>
    public UidRange? SyncedRange => SyncedMinUid < UidNext ? new UidRange(SyncedMinUid, UidNext - 1) : null;

    /// <summary>回補已完成：已同步的範圍從 UID 1 開始。</summary>
    public bool BackfillComplete => SyncedMinUid == 1;
}
