using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using MailDesk.Core.Calendar;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Calendar;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Workspace;
using MailDesk.WebView.Tests.Accessibility;

namespace MailDesk.WebView.Tests.Calendar;

/// <summary>
/// 在行程內承載行事曆的檢視：真正的 <see cref="CalendarViewModel"/> 與桌面程式的檢視，服務是記憶體中的替身（合成的事件）。
/// 視窗建立在畫面之外而且不啟用，不取得前景；截圖只繪製這個檢視本身，不擷取螢幕。
/// </summary>
internal sealed class CalendarScreen : IAsyncDisposable
{
    public static readonly TimeZoneInfo Zone = TimeZoneInfo.CreateCustomTimeZone("Test+08", TimeSpan.FromHours(8), "Test+08", "Test+08");

    /// <summary>2026-12-24（星期四）15:30，UTC+8。</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 24, 15, 30, 0, TimeSpan.FromHours(8));

    public static readonly AccountId Work = new(1);
    public static readonly AccountId Personal = new(2);

    private readonly AuditHost _host;

    private CalendarScreen(AuditHost host, CalendarServicesFakes fakes, CalendarViewModel calendar, FrameworkElement view, Window window)
    {
        _host = host;
        Fakes = fakes;
        Calendar = calendar;
        View = view;
        Window = window;
    }

    public CalendarServicesFakes Fakes { get; }

    public CalendarViewModel Calendar { get; }

    public FrameworkElement View { get; }

    public Window Window { get; }

    /// <summary>建立檢視模型與檢視、放進畫面之外的視窗並開啟行事曆，等第一次查詢完成。</summary>
    public static async Task<CalendarScreen> OpenAsync(
        IReadOnlyList<CalendarOccurrence> occurrences,
        double width = 1232,
        double height = 760,
        CalendarEventEditorFactory? editor = null,
        Func<CalendarServices, CalendarServices>? configure = null)
    {
        var fakes = new CalendarServicesFakes(occurrences);
        configure ??= services => services;
        var calendar = new CalendarViewModel(configure(new CalendarServices(
            fakes.Query,
            fakes.Directory,
            fakes.Directory,
            fakes.Sync,
            fakes.Details,
            fakes.Accounts,
            fakes.Workspace,
            new FixedTime(Now),
            new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher))
        {
            OpenLink = _ => Task.CompletedTask,
            OpenAccountSettings = _ => { },
            Editor = editor,
        }));
        // 與應用程式物件相同的資源：設計系統的入口字典（測試環境已合併）再加上外殼自己的轉換器
        if (!Application.Current.Resources.Contains("MailDesk.BooleanToVisibility"))
        {
            Application.Current.Resources.Add("MailDesk.BooleanToVisibility", new System.Windows.Controls.BooleanToVisibilityConverter());
        }

        var view = (FrameworkElement)Activator.CreateInstance(AuditHost.DesktopType("MailDesk.Desktop.Calendar.CalendarView"))!;
        view.DataContext = calendar;
        var host = AuditHost.ForWindowsOnly();
        Window window = await host.HostAsync(view, "MailDesk.Audit.Calendar");
        window.Width = width;
        window.Height = height;
        var screen = new CalendarScreen(host, fakes, calendar, view, window);
        await calendar.ActivateAsync(CancellationToken.None);
        await calendar.CurrentCalendarsLoad;
        calendar.Open();
        await screen.SettleAsync();
        return screen;
    }

    /// <summary>等查詢、詳情與版面都完成。</summary>
    public async Task SettleAsync()
    {
        await Calendar.CurrentCalendarsLoad;
        await Calendar.CurrentLoad;
        await Calendar.CurrentDetailLoad;
        Window.UpdateLayout();
        await AuditHost.SettleAsync();
    }

    /// <summary>
    /// 只繪製受測的檢視本身（以 WPF 的繪製，不擷取螢幕），存成 PNG 放在建置輸出的截圖目錄下的行事曆資料夾。
    /// </summary>
    public string Capture(string name)
    {
        Window.UpdateLayout();
        DpiScale dpi = VisualTreeHelper.GetDpi(View);
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(View.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(View.ActualHeight * dpi.DpiScaleY),
            96 * dpi.DpiScaleX,
            96 * dpi.DpiScaleY,
            PixelFormats.Pbgra32);
        bitmap.Render(View);
        return Save(name, bitmap);
    }

    /// <summary>
    /// 放大繪製檢視中包含這些元素的一塊（外加一點邊界），供審查文字的細節；同樣只繪製受測的檢視本身。
    /// </summary>
    public string CaptureAround(string name, IEnumerable<FrameworkElement> elements, double scale = 3)
    {
        Window.UpdateLayout();
        Rect area = Rect.Empty;
        foreach (FrameworkElement element in elements)
        {
            area.Union(element.TransformToAncestor(View).TransformBounds(new Rect(element.RenderSize)));
        }

        area.Inflate(8, 8);
        area.Intersect(new Rect(View.RenderSize));
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(View.ActualWidth * scale),
            (int)Math.Ceiling(View.ActualHeight * scale),
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);
        bitmap.Render(View);
        return Save(name, new CroppedBitmap(bitmap, new Int32Rect((int)(area.X * scale), (int)(area.Y * scale), (int)(area.Width * scale), (int)(area.Height * scale))));
    }

    private static string Save(string name, BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string directory = Path.Combine(RepositoryRoot, "artifacts", "screenshots", "calendar");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name + ".png");
        using FileStream file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    public async ValueTask DisposeAsync()
    {
        Calendar.Dispose();
        await _host.DisposeAsync();
    }

    private static string RepositoryRoot =>
        typeof(CalendarScreen).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;

    /// <summary>介面中常見的一週：重疊的會議、全天與跨日的事件、已取消、尚未同步、重複太頻繁，以及另一個帳號的行事曆。</summary>
    public static List<CalendarOccurrence> SampleWeek()
    {
        var builder = new OccurrenceBuilder();
        builder.AllDay(CalendarServicesFakes.Family, "Year-end holiday", new DateOnly(2026, 12, 24), 2);
        builder.AllDay(CalendarServicesFakes.Team, "Release freeze", new DateOnly(2026, 12, 21), 4);
        builder.Timed(CalendarServicesFakes.Work, "Daily stand-up", new DateTime(2026, 12, 21, 9, 30, 0), 15, recurring: true);
        builder.Timed(CalendarServicesFakes.Work, "Daily stand-up", new DateTime(2026, 12, 22, 9, 30, 0), 15, recurring: true);
        builder.Timed(CalendarServicesFakes.Work, "Daily stand-up", new DateTime(2026, 12, 23, 9, 30, 0), 15, recurring: true);
        builder.Timed(CalendarServicesFakes.Work, "Design review", new DateTime(2026, 12, 22, 10, 0, 0), 90);
        builder.Timed(CalendarServicesFakes.Team, "Budget planning", new DateTime(2026, 12, 22, 10, 30, 0), 60);
        builder.Timed(CalendarServicesFakes.Work, "Customer call", new DateTime(2026, 12, 22, 11, 0, 0), 60, location: "https://meet.example.com/customer");
        builder.Timed(CalendarServicesFakes.Work, "Lunch with Alice", new DateTime(2026, 12, 23, 12, 0, 0), 60, status: CalendarEventStatus.Cancelled);
        builder.Timed(CalendarServicesFakes.Work, "Quarterly report", new DateTime(2026, 12, 24, 14, 0, 0), 120, unsynced: true, uid: "uid-report");
        builder.Timed(CalendarServicesFakes.Team, "Server check", new DateTime(2026, 12, 24, 16, 0, 0), 30, expansion: CalendarExpansion.Partial);
        builder.Timed(CalendarServicesFakes.Family, "Night train", new DateTime(2026, 12, 25, 22, 0, 0), 300);
        builder.Timed(CalendarServicesFakes.Work, "Retrospective", new DateTime(2026, 12, 26, 15, 0, 0), 60);
        return builder.Items;
    }

    /// <summary>效能量測的合成資料：在期間中平均分布、彼此重疊的計時事件，另有一成是全天的事件。</summary>
    public static List<CalendarOccurrence> Synthetic(DateOnly first, int days, int count)
    {
        var builder = new OccurrenceBuilder();
        var random = new Random(13);
        CalendarId[] calendars = [CalendarServicesFakes.Work, CalendarServicesFakes.Team, CalendarServicesFakes.Family];
        for (int index = 0; index < count; index++)
        {
            DateOnly day = first.AddDays(index % days);
            CalendarId calendar = calendars[index % calendars.Length];
            if (index % 10 == 9)
            {
                builder.AllDay(calendar, $"All-day {index}", day, 1 + (index % 3));
            }
            else
            {
                builder.Timed(calendar, $"Event {index}", day.ToDateTime(new TimeOnly(7 + random.Next(12), random.Next(4) * 15)), 15 + (random.Next(8) * 15));
            }
        }

        return builder.Items;
    }

    /// <summary>建立測試用的發生：時間是 UTC+8 的牆上時間。</summary>
    internal sealed class OccurrenceBuilder
    {
        private long _resource;

        public List<CalendarOccurrence> Items { get; } = [];

        public void Timed(
            CalendarId calendar,
            string summary,
            DateTime start,
            int minutes,
            bool recurring = false,
            string? location = null,
            CalendarEventStatus status = CalendarEventStatus.Confirmed,
            bool unsynced = false,
            CalendarExpansion expansion = CalendarExpansion.Complete,
            string? uid = null)
        {
            DateTimeOffset startsAt = new(start, TimeSpan.FromHours(8));
            DateTimeOffset endsAt = startsAt.AddMinutes(minutes);
            Items.Add(new CalendarOccurrence
            {
                Resource = new CalendarResourceId(++_resource),
                Calendar = calendar,
                Uid = uid ?? $"uid-{_resource}",
                Start = CalendarTime.At(startsAt),
                End = CalendarTime.At(endsAt),
                StartsAt = startsAt,
                EndsAt = endsAt,
                Summary = summary,
                Location = location ?? string.Empty,
                Status = status,
                IsRecurring = recurring || expansion != CalendarExpansion.Complete,
                Expansion = expansion,
                HasUnsyncedChange = unsynced,
            });
        }

        public void AllDay(CalendarId calendar, string summary, DateOnly day, int days)
        {
            DateTimeOffset startsAt = new(day.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8));
            Items.Add(new CalendarOccurrence
            {
                Resource = new CalendarResourceId(++_resource),
                Calendar = calendar,
                Uid = $"uid-{_resource}",
                Start = CalendarTime.OnDate(day),
                End = CalendarTime.OnDate(day.AddDays(days)),
                StartsAt = startsAt,
                EndsAt = startsAt.AddDays(days),
                Summary = summary,
            });
        }
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => Zone;

        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }
}

/// <summary>行事曆的服務替身：記憶體中的發生（依視窗篩選）、三個行事曆、同步狀態、詳情與兩個帳號。</summary>
internal sealed class CalendarServicesFakes
{
    public static readonly CalendarId Work = new(1);
    public static readonly CalendarId Team = new(2);
    public static readonly CalendarId Family = new(3);

    public CalendarServicesFakes(IReadOnlyList<CalendarOccurrence> occurrences)
    {
        Directory = new FakeDirectory();
        Query = new FakeQuery(occurrences, Directory);
    }

    public FakeQuery Query { get; }

    public FakeDirectory Directory { get; }

    public FakeSync Sync { get; } = new();

    public FakeDetails Details { get; } = new();

    public FakeAccounts Accounts { get; } = new();

    public WorkspaceContext Workspace { get; } = new(new MailboxView(MailboxViewKind.UnifiedInbox));

    internal sealed class FakeQuery(IReadOnlyList<CalendarOccurrence> data, FakeDirectory directory) : ICalendarOccurrenceQuery
    {
        public event EventHandler? Changed;

        public Task<IReadOnlyList<CalendarOccurrence>> GetOccurrencesAsync(CalendarWindow window, CalendarOccurrenceFilter filter, CancellationToken cancellationToken = default)
        {
            HashSet<CalendarId> hidden = [.. directory.Calendars.Where(calendar => calendar.IsHidden).Select(calendar => calendar.Id)];
            return Task.FromResult<IReadOnlyList<CalendarOccurrence>>([.. data
                .Where(occurrence => window.Overlaps(occurrence.StartsAt, occurrence.EndsAt) && !hidden.Contains(occurrence.Calendar))
                .OrderBy(occurrence => occurrence.StartsAt)]);
        }

        public Task<IReadOnlyList<CalendarOccurrence>> FindConflictsAsync(CalendarWindow slot, CalendarConflictCriteria criteria, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarOccurrence>>([]);

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }

    internal sealed class FakeDirectory : ICalendarDirectory, ICalendarDisplaySettings
    {
        public List<CalendarInfo> Calendars { get; } =
        [
            new(Work, CalendarScreen.Work, "Work", "#C02A5B", false, false, CalendarOwnership.Mine),
            new(Team, CalendarScreen.Work, "Team (shared)", null, false, true, CalendarOwnership.Others),
            new(Family, CalendarScreen.Personal, "Family", "#FFD54F", false, false, CalendarOwnership.Mine),
        ];

        public event EventHandler? Changed;

        public Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarInfo>>([.. Calendars]);

        public Task SetColorAsync(CalendarId calendar, string? color, CancellationToken cancellationToken = default)
        {
            Replace(calendar, info => info with { Color = color });
            return Task.CompletedTask;
        }

        public Task SetHiddenAsync(CalendarId calendar, bool hidden, CancellationToken cancellationToken = default)
        {
            Replace(calendar, info => info with { IsHidden = hidden });
            return Task.CompletedTask;
        }

        private void Replace(CalendarId calendar, Func<CalendarInfo, CalendarInfo> change)
        {
            int index = Calendars.FindIndex(info => info.Id == calendar);
            Calendars[index] = change(Calendars[index]);
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    internal sealed class FakeSync : ICalendarSync
    {
        public List<CalendarSyncStatus> Statuses { get; } = [];

        public event EventHandler? StatusChanged;

        public Task<bool> IsEnabledAsync(AccountId account, CancellationToken cancellationToken = default) => Task.FromResult(account == CalendarScreen.Work);

        public Task<CalendarEnableResult> EnableAsync(AccountId account, Uri? userUrl, string? confirmedHost, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task<CalendarDisableImpact> GetDisableImpactAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public Task DisableAsync(AccountId account, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public void SyncNow(AccountId? account = null)
        {
        }

        public void ViewOpened()
        {
        }

        public void CalendarMailArrived(AccountId account)
        {
        }

        public void ConnectivityRestored()
        {
        }

        public IReadOnlyList<CalendarSyncStatus> GetStatuses() => [.. Statuses];

        public void RaiseStatusChanged() => StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    internal sealed class FakeDetails : ICalendarEventDetailsSource
    {
        public Task<CalendarEventDetails?> GetAsync(CalendarOccurrence occurrence, CancellationToken cancellationToken = default) =>
            Task.FromResult<CalendarEventDetails?>(new CalendarEventDetails
            {
                Description = "Agenda: https://docs.example.org/agenda\nBring the draft numbers. <b>Not markup</b>",
                Organizer = new InvitePerson("Lin Mei", "lin@example.com"),
                Attendees =
                [
                    new CalendarAttendee(new InvitePerson("Alice Chen", "alice@example.com"), CalendarAttendeeRole.Required, InviteParticipation.Accepted),
                    new CalendarAttendee(new InvitePerson("Bob Lee", "bob@example.org"), CalendarAttendeeRole.Required, InviteParticipation.Tentative),
                    new CalendarAttendee(new InvitePerson(null, "carol@example.net"), CalendarAttendeeRole.Optional, InviteParticipation.NeedsAction),
                ],
                TimeZone = occurrence.Start.Instant is { } start && start.Offset != TimeSpan.FromHours(8) ? "America/New_York" : null,
                RecurrenceRule = occurrence.IsRecurring ? "FREQ=WEEKLY;BYDAY=MO,TU,WE,TH,FR" : null,
                SeriesStart = occurrence.IsRecurring ? new DateOnly(2026, 12, 1) : null,
            });
    }

    internal sealed class FakeAccounts : IMailboxDirectory
    {
        public event EventHandler? Changed;

        public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) => ValueTask.FromResult(new MailboxDirectory(
            [
                new AccountFolders(new Account(CalendarScreen.Work, "Work mail", "me@example.com", 1), []),
                new AccountFolders(new Account(CalendarScreen.Personal, "Personal", "me@example.org", 3), []),
            ],
            new Dictionary<MailboxViewKind, FolderCounts>()));

        public void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);
    }
}
