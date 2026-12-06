using System.Globalization;
using System.Resources;
using MailDesk.Core.Operations;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.ActivityDetails;

/// <summary>
/// 活動明細、行內通知、狀態列與待同步標示的文字：批次的動作、狀態、最後一次的錯誤與待同步的說明。純函式。
/// </summary>
/// <remarks>
/// 動作與原因都是日誌寫下的英文識別字，不認得的識別字（未來的動作、新的錯誤原因）使用一般的說法，
/// 介面因此不會因為日誌中有舊版或新版的名稱而缺字。
/// </remarks>
public static class ActivityText
{
    private const string UnknownAction = "Action.Unknown";
    private const string UnknownReason = "Reason.Unknown";

    private static readonly StringTable Text = StringTable.For<ActivityStrings>();

    /// <summary>活動明細中「等待送出的變更」這一段的標題。</summary>
    public static string ChangesTitle => Text["ChangesTitle"];

    /// <summary>沒有任何變更等待送出或失敗時的說明。</summary>
    public static string ChangesEmpty => Text["ChangesEmpty"];

    public static string Retry => Text["Retry"];

    public static string Abandon => Text["Abandon"];

    public static string ShowMessages => Text["ShowMessages"];

    /// <summary>重試不可用的原因：失敗的原因（資料夾不存在、伺服器不支援）重試也不會消失。</summary>
    public static string RetryUnavailable => Text["RetryUnavailable"];

    /// <summary>閱讀區行內通知的標題。</summary>
    public static string NoticeTitle => Text["NoticeTitle"];

    /// <summary>重試、放棄或讀取活動明細失敗時，通知列的標題。</summary>
    public static string ActionFailedTitle => Text["ActionFailedTitle"];

    /// <summary>重試、放棄或讀取活動明細失敗時，通知列的說明。</summary>
    public static string ActionFailedMessage => Text["ActionFailedMessage"];

    /// <summary>動作的名稱；不認得的名稱是一般的「變更」。</summary>
    public static string Action(string action)
    {
        ArgumentNullException.ThrowIfNull(action);
        return Lookup("Action." + action, UnknownAction);
    }

    /// <summary>一列的說明：動作與它處理的討論串數；來信規則寫入的批次另外帶出規則的名稱。</summary>
    public static string Batch(ActivityBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return batch.RuleName is { } rule
            ? Text.Format("BatchByRule", rule, Action(batch.Action), batch.ThreadCount)
            : Text.Format("Batch", Action(batch.Action), batch.ThreadCount);
    }

    /// <summary>建立的時間，以指定的時區顯示日期與時刻。</summary>
    public static string Created(DateTimeOffset createdAt, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(zone);
        return Text.Format("Created", TimeZoneInfo.ConvertTime(createdAt, zone).ToString("g", CultureInfo.CurrentCulture));
    }

    public static string State(ActivityBatchState state) =>
        Text[state == ActivityBatchState.Failed ? "State.Failed" : "State.Pending"];

    /// <summary>錯誤的說明；沒有錯誤時為 <see langword="null"/>，不認得的原因是一般的說法。</summary>
    public static string? Reason(ActivityError? error) =>
        error is null ? null : Lookup("Reason." + error.Reason, UnknownReason);

    /// <summary>狀態列的「N 個變更等待送出」。</summary>
    public static string PendingChanges(int count) => Text.Format("StatusPendingChanges", count);

    /// <summary>待同步圖示的說明文字：變更還沒送到伺服器，加上帳號目前的狀態。</summary>
    /// <param name="accountStatus">帳號狀態的說明；空白時只有變更本身的說明。</param>
    public static string PendingSync(string? accountStatus) =>
        string.IsNullOrWhiteSpace(accountStatus)
            ? Text["PendingSync"]
            : Text.Format("PendingSyncWithStatus", Text["PendingSync"], accountStatus);

    /// <summary>閱讀區行內通知的說明：動作、討論串數與失敗的原因。</summary>
    public static string Notice(ActivityBatch batch)
    {
        ArgumentNullException.ThrowIfNull(batch);
        return Text.Format("NoticeMessage", Batch(batch), Reason(batch.LastError) ?? Text[UnknownReason]);
    }

    /// <summary>以在地化的分隔符號連接成立的項目；輔助名稱以這個方式組成。</summary>
    public static string Join(IEnumerable<string?> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        return string.Join(Text["ListSeparator"], parts.Where(part => !string.IsNullOrWhiteSpace(part)));
    }

    private static string Lookup(string key, string fallback)
    {
        try
        {
            return Text[key];
        }
        catch (MissingManifestResourceException)
        {
            return Text[fallback];
        }
    }
}
