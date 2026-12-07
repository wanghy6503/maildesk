using System.Globalization;
using MailDesk.Core.Backup;
using MailDesk.Core.Sending;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Backup;

/// <summary>盤點與估計中的一列：資料的種類與數量的文字。</summary>
/// <param name="Label">種類，例如「草稿」。</param>
/// <param name="Value">數量的文字，例如「3」或「2（排程中 1、待送出 1）」。</param>
public sealed record BackupCountRow(string Label, string Value);

/// <summary>設定中心的「備份」與「還原」頁：識別碼、分類、順序與可以搜尋的項目。</summary>
public static class BackupSettingsPages
{
    public const string BackupPageId = "backup";

    public const string RestorePageId = "restore";

    /// <summary>「備份」頁的範圍選擇。</summary>
    public const string ScopeItem = "scope";

    /// <summary>「備份」頁的建立備份。</summary>
    public const string CreateItem = "create";

    /// <summary>「還原」頁的選擇備份檔。</summary>
    public const string FileItem = "file";

    /// <summary>「還原」頁的目標選擇。</summary>
    public const string TargetItem = "target";

    /// <summary>分類「資料與維護」的第一頁（順序 100）。</summary>
    public static SettingsCenterPageDescriptor Backup { get; } = new(
        BackupPageId,
        SettingsCategory.DataAndMaintenance,
        100,
        () => BackupStrings.Get("Backup.Title"),
        () =>
        [
            Entry(ScopeItem, "Backup.Scope.Label", "Backup.Scope.Description", "Backup.Scope.Keywords"),
            Entry(CreateItem, "Backup.Create.Title", "Backup.Create.Description", "Backup.Create.Keywords"),
        ]);

    /// <summary>分類「資料與維護」的第二頁（順序 200）。</summary>
    public static SettingsCenterPageDescriptor Restore { get; } = new(
        RestorePageId,
        SettingsCategory.DataAndMaintenance,
        200,
        () => BackupStrings.Get("Restore.Title"),
        () =>
        [
            Entry(FileItem, "Restore.File.Title", "Restore.File.Description", "Restore.File.Keywords"),
            Entry(TargetItem, "Restore.Target.Title", "Restore.Target.Description", "Restore.Target.Keywords"),
        ]);

    private static SettingsSearchEntry Entry(string id, string title, string description, string keywords) =>
        new(id, BackupStrings.Get(title), BackupStrings.Get(description), BackupStrings.Get(keywords).Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
}

/// <summary>啟動時換入還原資料的結果要告訴使用者的通知。</summary>
public static class RestoreSwapNotices
{
    /// <summary>通知的識別碼。</summary>
    public const string NotificationId = "backup.restoreSwap";

    /// <summary>
    /// 換入成功時說明原有的檔案保留在哪裡；換入失敗而恢復了原有的檔案時說明要再還原一次；設定檔在暫存之後有了資料而沒有換入時說明原因。
    /// 沒有等待換入的暫存區（或只是刪除沒有寫完的暫存區）時傳回 <see langword="null"/>。
    /// </summary>
    public static Notification? Create(RestoreSwapOutcome outcome)
    {
        ArgumentNullException.ThrowIfNull(outcome);
        return outcome.Status switch
        {
            RestoreSwapStatus.Applied => new Notification(
                NotificationId,
                NotificationSeverity.Success,
                BackupStrings.Get("Swap.Applied.Title"),
                BackupStrings.Format("Swap.Applied.Message", outcome.SetAsideFolder)),
            RestoreSwapStatus.RolledBack => new Notification(
                NotificationId,
                NotificationSeverity.Error,
                BackupStrings.Get("Swap.RolledBack.Title"),
                BackupStrings.Get("Swap.RolledBack.Message")),
            RestoreSwapStatus.Refused => new Notification(
                NotificationId,
                NotificationSeverity.Warning,
                BackupStrings.Get("Swap.Refused.Title"),
                BackupStrings.Get("Swap.Refused.Message")),
            _ => null,
        };
    }
}

/// <summary>兩頁共用的文字格式。</summary>
internal static class BackupText
{
    public static string Size(long bytes) => ComposeAttachmentItem.FormatSize(bytes);

    public static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);

    public static int Percent(long done, long total) => total <= 0 ? 0 : (int)Math.Clamp(done * 100 / total, 0, 100);

    /// <summary>各類資料的數量；<paramref name="outbox"/> 有內容時待寄的數量附上依狀態的明細，<paramref name="missingContent"/> 不是 <see langword="null"/> 時加上缺少的內容檔案。</summary>
    public static IReadOnlyList<BackupCountRow> Rows(BackupCounts counts, IReadOnlyList<BackupOutboxState>? outbox = null, int? missingContent = null)
    {
        List<BackupCountRow> rows =
        [
            new(BackupStrings.Get("Count.Accounts"), Number(counts.Accounts)),
            new(BackupStrings.Get("Count.Messages"), Number(counts.Messages)),
            new(BackupStrings.Get("Count.Drafts"), Number(counts.Drafts)),
            new(BackupStrings.Get("Count.Outbox"), OutboxValue(counts.Outbox, outbox)),
            new(BackupStrings.Get("Count.LocalSchedules"), Number(counts.LocalSchedules)),
            new(BackupStrings.Get("Count.Rules"), Number(counts.Rules)),
            new(BackupStrings.Get("Count.Templates"), Number(counts.Templates)),
            new(BackupStrings.Get("Count.Contacts"), Number(counts.Contacts)),
            new(BackupStrings.Get("Count.LocalArchive"), Number(counts.LocalArchiveMessages)),
        ];
        if (missingContent is { } missing)
        {
            rows.Add(new BackupCountRow(BackupStrings.Get("Count.MissingContent"), Number(missing)));
        }

        return rows;
    }

    public static string BackupFailureText(BackupFailure failure) => BackupStrings.Get("Backup.Failure." + failure);

    public static string RestoreFailureText(RestoreException exception) =>
        exception.Failure == RestoreFailure.Damaged && exception.Item is { } item
            ? BackupStrings.Format("Restore.Failure.DamagedItem", ShortItem(item))
            : BackupStrings.Get("Restore.Failure." + exception.Failure);

    public static string RestoreFailureText(RestoreFailure failure) => BackupStrings.Get("Restore.Failure." + failure);

    /// <summary>內容檔案的項目以雜湊命名，只顯示前 8 個字元就足以對照，不必列出 64 個字元。</summary>
    private static string ShortItem(string item)
    {
        const string ContentPrefix = "content/";
        const int Shown = 8;
        return item.StartsWith(ContentPrefix, StringComparison.Ordinal) && item.Length > ContentPrefix.Length + Shown
            ? string.Concat(item.AsSpan(0, ContentPrefix.Length + Shown), "…")
            : item;
    }

    private static string OutboxValue(int total, IReadOnlyList<BackupOutboxState>? states)
    {
        if (states is not { Count: > 0 })
        {
            return Number(total);
        }

        string detail = string.Join(
            BackupStrings.Get("Count.OutboxSeparator"),
            states.Select(state => BackupStrings.Format("Outbox." + StateKey(state.State), Number(state.Count))));
        return BackupStrings.Format("Count.OutboxDetail", Number(total), detail);
    }

    private static string StateKey(SubmissionState state) => state switch
    {
        SubmissionState.Scheduled => "Scheduled",
        SubmissionState.Queued => "Queued",
        SubmissionState.Submitting => "Submitting",
        SubmissionState.OutcomeUnknown => "OutcomeUnknown",
        SubmissionState.NeedsAttention => "NeedsAttention",
        _ => "Accepted",
    };
}
