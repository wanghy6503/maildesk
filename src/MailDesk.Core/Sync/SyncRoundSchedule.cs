using MailDesk.Core.Mailbox;

namespace MailDesk.Core.Sync;

/// <summary>一個被同步的資料夾。</summary>
/// <param name="Id">資料夾的識別碼。</param>
/// <param name="Role">
/// 角色。使用標籤的帳號只同步所有郵件、垃圾郵件與垃圾桶三個資料夾，所有郵件以 <see cref="FolderRole.General"/> 傳入。
/// </param>
/// <param name="Path">伺服器上的路徑；同一個角色的資料夾依它排列。</param>
public sealed record SyncedFolder(FolderId Id, FolderRole Role, string Path);

/// <summary>下一輪什麼時候開始。</summary>
public enum NextRoundKind
{
    /// <summary>立即開始。</summary>
    Immediately,

    /// <summary>等待 <see cref="NextRound.Delay"/> 之後開始。</summary>
    AfterDelay,

    /// <summary>等待 IDLE 的通知。</summary>
    OnIdleNotification,
}

/// <summary>下一輪的時機。</summary>
/// <param name="Kind">時機的種類。</param>
/// <param name="Delay">種類是 <see cref="NextRoundKind.AfterDelay"/> 時等待的時間；其他種類是零。</param>
public readonly record struct NextRound(NextRoundKind Kind, TimeSpan Delay);

/// <summary>一輪中資料夾的順序與下一輪的時機。</summary>
public static class SyncRoundSchedule
{
    /// <summary>沒有待做的工作時，完整的一輪之間的間隔。</summary>
    public static TimeSpan FullRoundInterval { get; } = TimeSpan.FromMinutes(2);

    /// <summary>伺服器沒有 IDLE 時，快速同步的輪詢間隔。</summary>
    public static TimeSpan QuickPollInterval { get; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 一輪中處理資料夾的順序：收件匣、寄件備份、草稿、封存、一般的資料夾（依路徑）、垃圾郵件、垃圾桶。
    /// 使用標籤的帳號因此是所有郵件、垃圾郵件、垃圾桶。同一個角色依路徑的序數比較排列，結果與輸入的順序無關。
    /// </summary>
    public static IReadOnlyList<SyncedFolder> Order(IEnumerable<SyncedFolder> folders)
    {
        ArgumentNullException.ThrowIfNull(folders);
        return [.. folders.OrderBy(folder => Rank(folder.Role)).ThenBy(folder => folder.Path, StringComparer.Ordinal).ThenBy(folder => folder.Id.Value)];
    }

    /// <summary>完整的一輪結束後：任何資料夾還有回補或到期的核對（<see cref="FolderRound.HasMoreWork"/>）時立即開始，否則 2 分鐘後。</summary>
    /// <param name="anyFolderHasMoreWork">這一輪任何一個資料夾的 <see cref="FolderRound.HasMoreWork"/>。</param>
    public static NextRound AfterFullRound(bool anyFolderHasMoreWork) =>
        anyFolderHasMoreWork
            ? new NextRound(NextRoundKind.Immediately, TimeSpan.Zero)
            : new NextRound(NextRoundKind.AfterDelay, FullRoundInterval);

    /// <summary>快速同步結束後：伺服器有 IDLE 時等下一個通知，否則 60 秒後再輪詢。</summary>
    /// <param name="idleSupported">伺服器有 IDLE，而且 IDLE 連線可以建立。</param>
    public static NextRound AfterQuickSync(bool idleSupported) =>
        idleSupported
            ? new NextRound(NextRoundKind.OnIdleNotification, TimeSpan.Zero)
            : new NextRound(NextRoundKind.AfterDelay, QuickPollInterval);

    private static int Rank(FolderRole role) => role switch
    {
        FolderRole.Inbox => 0,
        FolderRole.Sent => 1,
        FolderRole.Drafts => 2,
        FolderRole.Archive => 3,
        FolderRole.General => 4,
        FolderRole.Junk => 5,
        FolderRole.Trash => 6,
        _ => 4,
    };
}

/// <summary>帳號的孤兒現在可不可以清除，以及清除的時間界線。</summary>
/// <param name="CanSweep">每個被同步的資料夾在這次執行中都至少成功處理過一次。</param>
/// <param name="OrphanedBefore">只清除成為孤兒的時間早於這個時間的郵件；<paramref name="CanSweep"/> 是 <see langword="false"/> 時為 <see langword="null"/>。</param>
public sealed record OrphanSweepDecision(bool CanSweep, DateTimeOffset? OrphanedBefore);

/// <summary>孤兒清除的時間界線。被其他用戶端搬移的郵件，在目的資料夾被看到之前不會被清除。</summary>
public static class OrphanSweep
{
    /// <summary>孤兒至少保留這麼久。</summary>
    public static TimeSpan MinimumAge { get; } = TimeSpan.FromHours(24);

    /// <summary>
    /// 判斷帳號的孤兒現在可不可以清除。每個被同步的資料夾都要在這次執行中至少成功處理過一次
    /// （<see cref="FolderRound.CoreStepsCompleted"/>）；界線是「現在減 24 小時」與各資料夾最近一次成功的那一輪的開始時間中最早的一個。
    /// 沒有任何資料夾時不清除。
    /// </summary>
    /// <param name="now">現在時間。</param>
    /// <param name="lastSuccessfulRoundStarts">
    /// 帳號每個被同步的資料夾，這次執行中最近一次成功的那一輪的開始時間（<see cref="FolderRound.StartedAt"/>）；還沒有成功過時為 <see langword="null"/>。
    /// </param>
    public static OrphanSweepDecision Decide(DateTimeOffset now, IEnumerable<DateTimeOffset?> lastSuccessfulRoundStarts)
    {
        ArgumentNullException.ThrowIfNull(lastSuccessfulRoundStarts);
        DateTimeOffset cutoff = now - MinimumAge;
        bool any = false;
        foreach (DateTimeOffset? start in lastSuccessfulRoundStarts)
        {
            if (start is not { } started)
            {
                return new OrphanSweepDecision(false, null);
            }

            any = true;
            if (started < cutoff)
            {
                cutoff = started;
            }
        }

        return any ? new OrphanSweepDecision(true, cutoff) : new OrphanSweepDecision(false, null);
    }
}
