using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Patterns;
using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests.Performance;

/// <summary>量測用的介面操作與等待。全部使用 UI Automation 的叫用、選取與設值，不送出作業系統層級的輸入。</summary>
internal static partial class PerfUi
{
    public const string SearchStatus = "MailDesk.ListPane.SearchStatus";
    public const string SearchInput = "SearchInput";
    public const string UnifiedInbox = "統一收件匣";

    /// <summary>等待一個條件成立，回傳成立當下的毫秒數；逾時回傳 <see langword="null"/>。</summary>
    public static double? Measure(Func<bool> ready, TimeSpan timeout)
    {
        long start = Stopwatch.GetTimestamp();
        var limit = Stopwatch.StartNew();
        while (limit.Elapsed < timeout)
        {
            if (ready())
            {
                return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            }
        }

        return null;
    }

    /// <summary>資料夾窗格中標籤是 <paramref name="name"/> 的項目；有未讀時輔助名稱在標籤之後加上數量。</summary>
    public static AutomationElement? NavItem(AppSession session, string name) =>
        session.FindElement(ShellIds.FolderPane)
            .FindAllDescendants(condition => condition.ByClassName("NavItem"))
            .FirstOrDefault(item => item.Name == name
                || item.Name.StartsWith(name + "，", StringComparison.Ordinal)
                || item.Name.StartsWith(name + " ", StringComparison.Ordinal));

    public static AutomationElement RequireNavItem(AppSession session, string name) =>
        Wait.Until(() => NavItem(session, name), TimeSpan.FromSeconds(30))
        ?? throw new InvalidOperationException($"The folder pane has no item named '{name}'.");

    /// <summary>清單中第一列的輔助名稱；還沒有任何列時為 <see langword="null"/>。單次尋找，可以密集輪詢。</summary>
    public static string? FirstRowName(AutomationElement rows) =>
        rows.FindFirstDescendant(condition => condition.ByClassName("MailRow"))?.Properties.Name.ValueOrDefault;

    /// <summary>閱讀區目前顯示的主旨；還沒有顯示討論串時為 <see langword="null"/>。</summary>
    public static string? ReadingSubject(AppSession session) =>
        session.TryFindElement(ShellIds.ReadingSubject, TimeSpan.Zero)?.Properties.Name.ValueOrDefault;

    public static bool IsPresent(AppSession session, string automationId) =>
        session.TryFindElement(automationId, TimeSpan.Zero) is not null;

    /// <summary>以捲動樣式把清單往下捲一頁；回傳是否已經到底。</summary>
    public static bool ScrollOnePage(AutomationElement rows)
    {
        IScrollPattern scroll = rows.Patterns.Scroll.Pattern;
        scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.LargeIncrement);
        return scroll.VerticalScrollPercent.Value >= 100;
    }

    /// <summary>把清單往下捲滾輪一格（接近使用者連續捲動的樣子）；回傳是否已經到底。</summary>
    public static bool ScrollOneNotch(AutomationElement rows)
    {
        IScrollPattern scroll = rows.Patterns.Scroll.Pattern;
        scroll.Scroll(ScrollAmount.NoAmount, ScrollAmount.SmallIncrement);
        return scroll.VerticalScrollPercent.Value >= 100;
    }

    /// <summary>
    /// 以滾輪訊息捲動：直接把訊息送給受測視窗，不經過系統的輸入佇列，因此不需要前景，
    /// 也不會影響使用者正在操作的其他程式。捲動期間完全不呼叫輔助技術，所以量到的是應用程式自己的工作。
    /// </summary>
    public static void ScrollWithWheel(nint window, int x, int y, int notches)
    {
        const uint WheelMessage = 0x020A;
        const int NotchDelta = 120;
        nint wParam = (nint)(uint)((-NotchDelta * notches) << 16);
        nint lParam = (nint)(uint)((y << 16) | (x & 0xFFFF));
        NativeMethods.PostMessage(window, WheelMessage, wParam, lParam);
    }

    /// <summary>目前已建立的郵件列（清單有虛擬化，只會列出畫面上附近的那些）。</summary>
    public static AutomationElement[] Rows(AutomationElement rows) =>
        [.. rows.FindAllDescendants(condition => condition.ByClassName("MailRow"))];

    /// <summary>把搜尋欄的文字設成 <paramref name="text"/>（等同使用者輸入到這個長度），不送出查詢。</summary>
    public static void TypeInSearchBox(AppSession session, string text) =>
        session.FindElement(SearchInput).Patterns.Value.Pattern.SetValue(text);

    /// <summary>日誌中的停頓記錄：每一筆的毫秒數與標籤。</summary>
    public static (long Milliseconds, string Activity)[] Stalls(string log)
    {
        return [.. StallPattern().Matches(log).Select(match => (
            long.Parse(match.Groups["ms"].Value, CultureInfo.InvariantCulture),
            match.Groups["activity"].Value))];
    }

    [GeneratedRegex(@"UI stall of (?<ms>\d+) ms during '(?<activity>[^']*)'")]
    private static partial Regex StallPattern();
}
