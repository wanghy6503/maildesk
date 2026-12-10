using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Localization;
using MailDesk.WebView.Tests.Accessibility;
using MailDesk.WebView.Tests.Localization;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.Calendar;

/// <summary>
/// 行事曆的檢視在行程內承載（畫面之外、不啟用）：自動化樹的稽核、各語言的文字不截斷、檢視的鍵盤處理與截圖。
/// 不擷取螢幕、不送出作業系統層級的輸入；按鍵是在檢視上引發的 WPF 事件。
/// </summary>
public sealed class CalendarViewTests
{
    public static TheoryData<string> Cultures => ["en", "zh-TW", "qps-ploc"];

    [Fact]
    public async Task Every_calendar_view_and_the_details_name_each_control_for_assistive_technology()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());
            List<AutomationFinding> findings = [];
            foreach (CalendarViewMode mode in Enum.GetValues<CalendarViewMode>())
            {
                screen.Calendar.Mode = mode;
                await screen.SettleAsync();
                findings.AddRange(AutomationAudit.Inspect($"calendar:{mode}", screen.Window));
            }

            screen.Calendar.Mode = CalendarViewMode.Week;
            await screen.SettleAsync();
            screen.Calendar.Activate(screen.Calendar.Items.First(item => item.Title == "Customer call"));
            await screen.SettleAsync();
            findings.AddRange(AutomationAudit.Inspect("calendar:details", screen.Window));

            Assert.True(
                findings.Count == 0,
                $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                    + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
        });
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public async Task The_calendar_shows_its_text_without_truncation(string culture)
    {
        await InCulture(culture, async () =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());
            var report = new TextFitReport();
            foreach (CalendarViewMode mode in Enum.GetValues<CalendarViewMode>())
            {
                screen.Calendar.Mode = mode;
                await screen.SettleAsync();
                report.Add(TextFit.Inspect(screen.Window, $"calendar/{mode}"));
            }

            screen.Calendar.Mode = CalendarViewMode.Week;
            await screen.SettleAsync();
            screen.Calendar.Activate(screen.Calendar.Items.First(item => item.Title == "Customer call"));
            await screen.SettleAsync();
            report.Add(TextFit.Inspect(screen.Window, "calendar/details"));

            Assert.True(report.Shown > 0, "No text was shown.");
            Assert.True(report.Truncated.Count == 0, $"{culture}: {report.Truncated.Count} truncated text(s):{Environment.NewLine}" + string.Join(Environment.NewLine, report.Truncated));
        });
    }

    [Fact]
    public async Task Arrow_keys_in_the_view_move_between_events_and_enter_opens_the_details()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());
            var area = (FrameworkElement)screen.View.FindName("ViewArea");

            Press(area, Key.Down);
            Assert.Equal(screen.Calendar.Items[0], screen.Calendar.SelectedItem);
            Press(area, Key.Down);
            Assert.Equal(screen.Calendar.Items[1], screen.Calendar.SelectedItem);
            Press(area, Key.Right);
            Assert.True(screen.Calendar.SelectedItem!.FirstDay > screen.Calendar.Items[1].FirstDay);
            Assert.False(screen.Calendar.IsDetailsOpen);

            Press(area, Key.Enter);
            await screen.SettleAsync();
            Assert.True(screen.Calendar.IsDetailsOpen);
            Assert.Equal(Visibility.Visible, ((FrameworkElement)screen.View.FindName("DetailsPane")).Visibility);
        });
    }

    [Fact]
    public async Task The_week_view_draws_only_the_events_of_the_period_and_the_month_limits_each_cell()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            List<Core.Calendar.CalendarOccurrence> data = CalendarScreen.Synthetic(new DateOnly(2026, 11, 29), 35, 2000);
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(data);

            // 備用的元素收起來、保留最後的內容，不算畫面上的事件
            int weekButtons = AuditHost.Descendants(screen.View).OfType<Button>().Count(button => button.DataContext is CalendarEventItemViewModel && button.IsVisible);
            Assert.InRange(weekButtons, screen.Calendar.Segments.Count, screen.Calendar.Segments.Count + screen.Calendar.Days.Sum(day => day.AllDay.Count));

            screen.Calendar.Mode = CalendarViewMode.Month;
            await screen.SettleAsync();
            int monthButtons = AuditHost.Descendants(screen.View).OfType<Button>().Count(button => button.DataContext is CalendarEventItemViewModel && button.IsVisible);
            Assert.True(monthButtons <= screen.Calendar.MonthCells.Count * screen.Calendar.MonthCellCapacity, $"{monthButtons} event buttons for {screen.Calendar.MonthCells.Count} cells");
            Assert.Contains(screen.Calendar.MonthCells, cell => cell.MoreCount > 0);
        });
    }

    /// <summary>截圖供審查：淺色與深色的週檢視、月、議程與詳情。只繪製受測的檢視。</summary>
    [Fact]
    public async Task Screenshots_of_the_calendar_are_written_for_review()
    {
        await InCulture("zh-TW", async () =>
        {
            ThemeService theme = await RegionApp.Invoke(theme => theme);
            AppearanceSettings original = theme.Settings;
            List<string> written = [];
            try
            {
                foreach ((string name, ThemePreference preference) in new[] { ("light", ThemePreference.Light), ("dark", ThemePreference.Dark) })
                {
                    theme.Apply(original with { Theme = preference });
                    await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());
                    written.Add(screen.Capture($"calendar-week-{name}"));
                    screen.Calendar.Mode = CalendarViewMode.Month;
                    await screen.SettleAsync();
                    written.Add(screen.Capture($"calendar-month-{name}"));
                    screen.Calendar.Mode = CalendarViewMode.Agenda;
                    await screen.SettleAsync();
                    written.Add(screen.Calendar.AgendaRows.Count > 0 ? screen.Capture($"calendar-agenda-{name}") : throw new InvalidOperationException("The agenda is empty."));
                    screen.Calendar.Mode = CalendarViewMode.Week;
                    await screen.SettleAsync();
                    screen.Calendar.Activate(screen.Calendar.Items.First(item => item.Title == "Quarterly report"));
                    await screen.SettleAsync();
                    written.Add(screen.Capture($"calendar-details-{name}"));
                }
            }
            finally
            {
                theme.Apply(original);
            }

            Assert.All(written, path => Assert.True(new FileInfo(path).Length > 10_000, path));
        });
    }

    private static void Press(FrameworkElement target, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("The view is not shown.");
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
    }

    /// <summary>以指定的介面文化執行（執行緒本身的文化，繫結與版面才會使用它）；結束時還原。</summary>
    private static async Task InCulture(string culture, Func<Task> action)
    {
        CultureInfo interfaceCulture = CultureInfo.GetCultureInfo(culture);
        (CultureInfo Ui, CultureInfo Format) original = await SetThreadCultureAsync(interfaceCulture, InterfaceCulture.FormattingCulture(interfaceCulture));
        try
        {
            await RegionApp.InvokeAsync(async _ => await action());
        }
        finally
        {
            await SetThreadCultureAsync(original.Ui, original.Format);
        }
    }

    private static async Task<(CultureInfo Ui, CultureInfo Format)> SetThreadCultureAsync(CultureInfo ui, CultureInfo format)
    {
        Dispatcher dispatcher = await RegionApp.Invoke(_ => Dispatcher.CurrentDispatcher);
        Task<(CultureInfo, CultureInfo)> set;
        using (ExecutionContext.SuppressFlow())
        {
            set = dispatcher.InvokeAsync(() =>
            {
                (CultureInfo, CultureInfo) previous = (CultureInfo.CurrentUICulture, CultureInfo.CurrentCulture);
                CultureInfo.CurrentUICulture = ui;
                CultureInfo.CurrentCulture = format;
                return previous;
            }).Task;
        }

        return await set;
    }
}
