using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

    /// <summary>日與週檢視中每小時的高度（與檢視相同）。</summary>
    private const double CalendarScreenHourHeight = 48;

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

    [Fact]
    public async Task The_same_event_keeps_its_element_after_a_query_and_between_the_week_and_the_day()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());
            Button review = EventButton(screen, "Design review");
            Button holiday = EventButton(screen, "Year-end holiday");

            screen.Fakes.Query.RaiseChanged();
            await Dispatcher.Yield(DispatcherPriority.Background);
            await screen.SettleAsync();
            Assert.Same(review, EventButton(screen, "Design review"));
            Assert.Same(holiday, EventButton(screen, "Year-end holiday"));

            // 日檢視（同一天）與回到週檢視：同一天的同一個事件是同一個元素
            screen.Calendar.GoToDate(new DateOnly(2026, 12, 22));
            screen.Calendar.Mode = CalendarViewMode.Day;
            await screen.SettleAsync();
            Assert.Same(review, EventButton(screen, "Design review"));

            screen.Calendar.Mode = CalendarViewMode.Week;
            await screen.SettleAsync();
            Assert.Same(review, EventButton(screen, "Design review"));
            Assert.Same(holiday, EventButton(screen, "Year-end holiday"));
        });
    }

    [Fact]
    public async Task Switching_periods_reuses_the_elements_and_their_names_and_selection_follow_the_events()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            List<Core.Calendar.CalendarOccurrence> data =
            [
                .. CalendarScreen.Synthetic(new DateOnly(2026, 12, 20), 7, 300),
                .. CalendarScreen.Synthetic(new DateOnly(2026, 12, 27), 7, 300).Select(item => item with { Resource = new(item.Resource.Value + 1_000), Uid = item.Uid + "-next" }),
            ];
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(data);
            screen.Calendar.GoNext();
            await screen.SettleAsync();
            screen.Calendar.GoPrevious();
            await screen.SettleAsync();
            HashSet<Button> elements = AllEventButtons(screen);

            for (int step = 0; step < 6; step++)
            {
                if (step % 2 == 0)
                {
                    screen.Calendar.GoNext();
                }
                else
                {
                    screen.Calendar.GoPrevious();
                }

                await screen.SettleAsync();
                Assert.Subset(elements, AllEventButtons(screen));
            }

            // 選取下一週的一個事件：畫面上顯示它的元素有選取的外框，名稱是它的名稱
            screen.Calendar.GoNext();
            await screen.SettleAsync();
            CalendarEventItemViewModel target = screen.Calendar.Segments.First(segment => segment.Item is not null).Item!;
            screen.Calendar.Select(target);
            await screen.SettleAsync();

            List<Button> shown = [.. AllEventButtons(screen).Where(button => button.IsVisible)];
            Assert.Equal(screen.Calendar.Segments.Count(segment => segment.Item is not null) + screen.Calendar.Days.Sum(day => day.AllDay.Count), shown.Count);
            Assert.All(shown, button =>
            {
                var item = (CalendarEventItemViewModel)button.DataContext;
                Assert.Contains(item, screen.Calendar.Items);
                Assert.Equal(item.AutomationName, UIElementAutomationPeer.CreatePeerForElement(button).GetName());
                Assert.Equal(ReferenceEquals(item, target) ? 2 : 1, ((Border)button.Template.FindName("Chip", button)).BorderThickness.Left);
            });
        });
    }

    [Fact]
    public async Task The_grid_lists_its_events_for_assistive_technology_in_the_order_of_the_view_after_reuse()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());
            screen.Calendar.Mode = CalendarViewMode.Day;
            await screen.SettleAsync();
            screen.Calendar.Mode = CalendarViewMode.Week;
            await screen.SettleAsync();

            var grid = (UIElement)screen.View.FindName("TimedEvents");
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(grid);
            peer.ResetChildrenCache();
            Assert.Equal(
                screen.Calendar.Segments.Select(segment => segment.Item?.AutomationName ?? segment.MoreText),
                peer.GetChildren().Select(child => child.GetName()));
        });
    }

    [Fact]
    public async Task Event_text_shows_only_whole_lines_and_month_lines_start_with_the_start_time()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());

            // 一小時、帶標示的事件放不下三行：標題與時間完整顯示，第三行整行不顯示（排成沒有大小，整行被裁掉）
            Button lunch = EventButton(screen, "Lunch with Alice");
            List<FrameworkElement> lines = [.. Lines(lunch).Where(line => line.Visibility == Visibility.Visible)];
            var lunchItem = (CalendarEventItemViewModel)lunch.DataContext;
            Assert.Equal([lunchItem.Title, lunchItem.TimeText, lunchItem.MarksText], lines.Select(TextOf));
            Assert.Equal([true, true, false], lines.Select(line => !IsCutAway(line)));

            // 每個事件中的每一行不是完整顯示就是整行不顯示，沒有只露出一半的行；比一行還矮的事件（15 分鐘）改用精簡的一行，
            // 選取時也是（選取的外框不吃掉標題的高度）
            Button standUp = EventButton(screen, "Daily stand-up");
            Assert.True((bool)standUp.GetValue(CalendarTimeGridPanelIsCompact));
            screen.Calendar.Select((CalendarEventItemViewModel)standUp.DataContext);
            await screen.SettleAsync();
            foreach (Button chip in AllEventButtons(screen).Where(button => button.IsVisible))
            {
                foreach (FrameworkElement line in Lines(chip).Where(line => line.IsVisible && !IsCutAway(line)))
                {
                    var border = (Border)chip.Template.FindName("Chip", chip);
                    Rect bounds = line.TransformToAncestor(chip).TransformBounds(new Rect(line.RenderSize));
                    Assert.True(
                        bounds.Top >= border.BorderThickness.Top - 0.5 && bounds.Bottom <= chip.ActualHeight - border.BorderThickness.Bottom + 0.5,
                        $"\"{TextOf(line)}\" in {((CalendarEventItemViewModel)chip.DataContext).Title} spans {bounds.Top:0.#} to {bounds.Bottom:0.#} of {chip.ActualHeight:0.#}");
                }
            }

            screen.Calendar.Mode = CalendarViewMode.Month;
            await screen.SettleAsync();
            Button retrospective = EventButton(screen, "Retrospective");
            TextBlock text = AuditHost.Descendants(retrospective).OfType<TextBlock>().Single();
            Assert.Equal(new DateTime(2026, 12, 26, 15, 0, 0).ToString("t", CultureInfo.CurrentCulture) + " Retrospective", text.Text);
            Button holiday = EventButton(screen, "Year-end holiday");
            Assert.Equal("Year-end holiday", AuditHost.Descendants(holiday).OfType<TextBlock>().Single().Text);
        });
    }

    /// <summary>格線與議程中的事件的文字行：標題、時間與標示（月檢視與全天列的事件只有一行，沒有這些）。</summary>
    private static IEnumerable<FrameworkElement> Lines(Button chip) =>
        new[] { "Title", "Time", "Marks" }.Select(name => chip.Template.FindName(name, chip)).OfType<FrameworkElement>();

    private static string TextOf(FrameworkElement line) => (string)line.GetType().GetProperty("Text")!.GetValue(line)!;

    /// <summary>畫面上顯示某個事件的按鈕（同一個事件跨日時是第一個）。</summary>
    private static Button EventButton(CalendarScreen screen, string title) =>
        AllEventButtons(screen).First(button => button.IsVisible && button.DataContext is CalendarEventItemViewModel item && item.Title == title);

    [Fact]
    public async Task Switching_away_from_the_agenda_and_back_keeps_its_rows()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarScreen screen = await CalendarScreen.OpenAsync(CalendarScreen.SampleWeek());
            screen.Calendar.Mode = CalendarViewMode.Agenda;
            await screen.SettleAsync();
            HashSet<Button> rows = [.. AllEventButtons(screen).Where(button => button.IsVisible)];
            Assert.NotEmpty(rows);

            screen.Calendar.Mode = CalendarViewMode.Week;
            await screen.SettleAsync();
            screen.Calendar.Mode = CalendarViewMode.Agenda;
            await screen.SettleAsync();

            HashSet<Button> again = [.. AllEventButtons(screen).Where(button => button.IsVisible)];
            Assert.Equal(rows.Count, again.Count);
            Assert.Subset(rows, again);
            Assert.All(again, button => Assert.Contains((CalendarEventItemViewModel)button.DataContext, screen.Calendar.Items));
        });
    }

    /// <summary>格線設定給事件的「比一行還矮」的標示。</summary>
    private static DependencyProperty CalendarTimeGridPanelIsCompact =>
        (DependencyProperty)AuditHost.DesktopType("MailDesk.Desktop.Calendar.CalendarTimeGridPanel").GetField("IsCompactProperty")!.GetValue(null)!;

    /// <summary>整行被版面裁掉（排成沒有大小）。</summary>
    private static bool IsCutAway(FrameworkElement element) =>
        LayoutInformation.GetLayoutClip(element) is { } clip && (clip.Bounds.Width <= 0 || clip.Bounds.Height <= 0);

    /// <summary>檢視中所有事件的按鈕，包括收起來備用的。</summary>
    private static HashSet<Button> AllEventButtons(CalendarScreen screen) =>
        [.. AuditHost.Descendants(screen.View).OfType<Button>().Where(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "MailDesk.Calendar.Event")];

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

                    // 一小時的事件（其中一個帶標示，三行放不下）放大：只顯示完整的行
                    ((ScrollViewer)screen.View.FindName("TimeScroll")).ScrollToVerticalOffset(9 * CalendarScreenHourHeight);
                    await screen.SettleAsync();
                    written.Add(screen.CaptureAround(
                        $"calendar-hour-events-{name}",
                        [.. new[] { "Design review", "Budget planning", "Customer call", "Lunch with Alice" }.Select(title => EventButton(screen, title))]));
                    written.Add(screen.Capture($"calendar-week-morning-{name}"));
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
