using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Core.Calendar;
using MailDesk.DesignSystem.Theming;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Localization;
using MailDesk.WebView.Tests.Accessibility;
using MailDesk.WebView.Tests.Localization;
using MailDesk.WebView.Tests.WebRegion;

namespace MailDesk.WebView.Tests.Calendar.Editing;

/// <summary>
/// 事件編輯器在行程內承載（畫面之外、不啟用）：新事件、既有事件（主辦人與來賓）、唯讀的規則與提醒，以及展開的時區搜尋、
/// 自訂的重複與範圍的詢問的自動化樹稽核；各語言在最窄的寬度（320）沒有截斷；Esc 與範圍的詢問的鍵盤處理；截圖。
/// 不擷取螢幕、不送出作業系統層級的輸入；按鍵是在檢視上引發的 WPF 事件。
/// </summary>
public sealed class CalendarEventEditorViewTests
{
    public static TheoryData<string> Cultures => ["en", "zh-TW", "qps-ploc"];

    [Fact]
    public async Task Every_state_of_the_editor_names_each_control_for_assistive_technology()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            List<AutomationFinding> findings = [];
            await foreach ((string name, CalendarEditorScreen screen) in States())
            {
                await using (screen)
                {
                    findings.AddRange(AutomationAudit.Inspect($"calendar-editor:{name}", screen.Window));
                }
            }

            Assert.True(
                findings.Count == 0,
                $"The automation tree has {findings.Count} accessibility problem(s):{Environment.NewLine}"
                    + string.Join(Environment.NewLine, findings.Select(finding => "  " + finding)));
        });
    }

    [Theory]
    [MemberData(nameof(Cultures))]
    public async Task The_editor_shows_its_text_without_truncation_at_the_narrowest_width(string culture)
    {
        await InCulture(culture, async () =>
        {
            var report = new TextFitReport();
            await foreach ((string name, CalendarEditorScreen screen) in States(width: 320))
            {
                await using (screen)
                {
                    report.Add(TextFit.Inspect(screen.View, $"calendar-editor/{name}"));
                }
            }

            Assert.True(report.Shown > 0, "No text was shown.");
            Assert.True(report.Truncated.Count == 0, $"{culture}: {report.Truncated.Count} truncated text(s):{Environment.NewLine}" + string.Join(Environment.NewLine, report.Truncated));
        });
    }

    [Fact]
    public async Task Escape_closes_the_time_zone_search_first_and_then_the_editor()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarEditorScreen screen = await CalendarEditorScreen.NewAsync();
            var search = (FrameworkElement)screen.View.FindName("TimeZoneSearch");
            screen.Editor.TimeZone.IsOpen = true;
            await screen.SettleAsync();

            Press(search, Key.Escape);
            Assert.False(screen.Editor.TimeZone.IsOpen);
            Assert.False(screen.Editor.IsClosed);

            Press(screen.View, Key.Escape);
            await screen.Editor.CurrentClose;
            Assert.True(screen.Editor.IsClosed);
        });
    }

    [Fact]
    public async Task Escape_while_a_typed_time_is_still_in_its_box_asks_first_instead_of_dropping_it()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarEditorScreen screen = await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Meeting());
            var box = (TextBox)screen.View.FindName("StartTimeBox");
            string applied = screen.Editor.StartTime;

            // 焦點沒有離開文字框：繫結還沒有把文字交給編輯器的時間
            box.Text = "11:30";
            Assert.Equal(applied, screen.Editor.StartTime);

            Press(screen.View, Key.Escape);
            await screen.Editor.CurrentClose;

            // 這個畫面的確認一律取消：編輯器保持開啟，打的字還在
            Assert.False(screen.Editor.IsClosed);
            Assert.Equal("11:30", box.Text);
        });
    }

    [Fact]
    public async Task The_scope_question_disables_the_form_and_enter_on_an_option_confirms_it()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarEditorScreen screen = await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Meeting());
            var content = (FrameworkElement)screen.View.FindName("EditorContent");
            screen.Editor.Location = "Room 9";

            Task save = screen.Editor.SaveCommand.ExecuteAsync(null);
            await screen.SettleAsync();
            Assert.True(screen.Editor.ScopePrompt.IsOpen);
            Assert.False(content.IsEnabled);
            RadioButton[] options = [.. AuditHost.Descendants((DependencyObject)screen.View.FindName("ScopeOptions")).OfType<RadioButton>()];
            Assert.Equal(3, options.Length);

            options[2].IsChecked = true;
            Assert.False(options[0].IsChecked);
            Press(options[2], Key.Enter);
            await save;
            await screen.SettleAsync();

            Assert.Equal(CalendarEditScope.AllOccurrences, Assert.Single(screen.Service.Updated).Scope);

            Assert.False(screen.Editor.ScopePrompt.IsOpen);
            Assert.True(content.IsEnabled);
            Assert.True(screen.Editor.IsClosed);
        });
    }

    [Fact]
    public async Task The_fields_come_before_the_actions_in_the_keyboard_order_and_the_caller_can_focus_the_title()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarEditorScreen screen = await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Meeting());
            List<string> order = [.. AuditHost.Descendants(screen.View).OfType<Control>().Where(control => control.Focusable && control.IsVisible)
                .Select(System.Windows.Automation.AutomationProperties.GetAutomationId)
                .Where(id => id is "MailDesk.Calendar.Editor.Close" or "MailDesk.Calendar.Editor.Summary" or "MailDesk.Calendar.Editor.Description" or "MailDesk.Calendar.Editor.Save")];

            Assert.Equal(["MailDesk.Calendar.Editor.Close", "MailDesk.Calendar.Editor.Summary", "MailDesk.Calendar.Editor.Description", "MailDesk.Calendar.Editor.Save"], order);

            AuditHost.Call(screen.View, "FocusFirstField");
            await screen.SettleAsync();
            Assert.Same(screen.View.FindName("SummaryBox"), FocusManager.GetFocusedElement(screen.Window));
        });
    }

    [Fact]
    public async Task Choosing_a_zone_from_the_list_with_enter_sets_it_and_closes_the_search()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            await using CalendarEditorScreen screen = await CalendarEditorScreen.NewAsync();
            var search = (FrameworkElement)screen.View.FindName("TimeZoneSearch");
            screen.Editor.TimeZone.IsOpen = true;
            screen.Editor.TimeZone.SearchText = "Tokyo";
            await screen.SettleAsync();

            Press(search, Key.Enter);

            Assert.Equal("Asia/Tokyo", screen.Editor.TimeZone.SelectedId);
            Assert.False(screen.Editor.TimeZone.IsOpen);
            Assert.Equal("Asia/Tokyo", screen.Editor.Build().TimeZone);
        });
    }

    /// <summary>截圖供審查：淺色與深色的新事件、既有事件、來賓、唯讀的規則與範圍的詢問。只繪製編輯器本身。</summary>
    [Fact]
    public async Task Screenshots_of_the_editor_are_written_for_review()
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
                    await foreach ((string state, CalendarEditorScreen screen) in States())
                    {
                        await using (screen)
                        {
                            written.Add(screen.Capture($"editor-{state}-{name}"));
                        }
                    }
                }
            }
            finally
            {
                theme.Apply(original);
            }

            Assert.All(written, path => Assert.True(new FileInfo(path).Length > 10_000, path));
        });
    }

    /// <summary>要稽核與截圖的狀態：每個狀態一個新的畫面，由呼叫端釋放。</summary>
    private static async IAsyncEnumerable<(string Name, CalendarEditorScreen Screen)> States(double width = 360)
    {
        yield return ("new", await CalendarEditorScreen.NewAsync(width));

        CalendarEditorScreen meeting = await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Meeting(), width);
        yield return ("existing", meeting);

        CalendarEditorScreen guest = await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Meeting(CalendarEventRole.Guest), width);
        yield return ("guest", guest);

        yield return ("read-only-rule", await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Unrepresentable(), width));

        CalendarEditorScreen zones = await CalendarEditorScreen.NewAsync(width);
        zones.Editor.TimeZone.IsOpen = true;
        zones.Editor.TimeZone.SearchText = "+8";
        await zones.SettleAsync();
        yield return ("time-zones", zones);

        CalendarEditorScreen custom = await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Meeting(), width);
        custom.Editor.Recurrence.SelectedChoice = custom.Editor.Recurrence.Choices.Single(choice => choice.Kind == CalendarRecurrenceChoiceKind.Custom);
        custom.Editor.Alarms.Rows[1].SelectedChoice = custom.Editor.Alarms.Rows[1].Choices.Single(choice => choice.IsCustom);
        await custom.SettleAsync();
        yield return ("custom", custom);

        CalendarEditorScreen scope = await CalendarEditorScreen.EditAsync(CalendarEditorScreen.Meeting(), width);
        scope.Editor.Location = "Room 9";
        _ = scope.Editor.SaveCommand.ExecuteAsync(null);
        await scope.SettleAsync();
        yield return ("scope", scope);
    }

    private static void Press(FrameworkElement target, Key key)
    {
        PresentationSource source = PresentationSource.FromVisual(target) ?? throw new InvalidOperationException("The view is not shown.");
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent });
        target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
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
