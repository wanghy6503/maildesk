using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Calendar.TimeZones;
using MailDesk.Presentation.Calendar.Editing;
using MailDesk.Presentation.Feedback;
using MailDesk.WebView.Tests.Accessibility;

namespace MailDesk.WebView.Tests.Calendar.Editing;

/// <summary>
/// 在行程內承載事件編輯器：真正的檢視模型與桌面程式的檢視，放在指定寬度（右側窗格的 320 ～ 400）的欄中；服務是記憶體中的替身，
/// 時區是真正的時區清單。視窗建立在畫面之外而且不啟用，不取得前景；截圖只繪製編輯器本身，不擷取螢幕。
/// </summary>
internal sealed class CalendarEditorScreen : IAsyncDisposable
{
    /// <summary>2026-12-24（星期四）15:12，台北。</summary>
    public static readonly DateTimeOffset Now = new(2026, 12, 24, 15, 12, 0, TimeSpan.FromHours(8));

    private readonly AuditHost _host;

    private CalendarEditorScreen(AuditHost host, Editing editing, CalendarEventEditorViewModel editor, FrameworkElement view, Window window)
    {
        _host = host;
        Service = editing;
        Editor = editor;
        View = view;
        Window = window;
    }

    /// <summary>編輯服務的替身（收到的修改）。</summary>
    public Editing Service { get; }

    public CalendarEventEditorViewModel Editor { get; }

    public FrameworkElement View { get; }

    public Window Window { get; }

    /// <summary>新事件（預設值）。</summary>
    public static Task<CalendarEditorScreen> NewAsync(double width = 360) => OpenAsync(null, width);

    /// <summary>既有的事件。</summary>
    public static Task<CalendarEditorScreen> EditAsync(EditableCalendarEvent target, double width = 360) => OpenAsync(target, width);

    /// <summary>主辦人的重複事件：來賓、地點、描述、兩個提醒與自訂的規則。</summary>
    public static EditableCalendarEvent Meeting(CalendarEventRole role = CalendarEventRole.Organizer) => new()
    {
        Resource = new CalendarResourceId(5),
        Calendar = Editing.Work,
        Uid = "weekly-sync@example.com",
        Occurrence = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.FromHours(8))),
        Role = role,
        IsRecurring = true,
        CanSplit = role == CalendarEventRole.Organizer,
        CanMoveSeriesDates = true,
        RecurrenceEditable = true,
        AlarmsEditable = true,
        Fields = new CalendarEventFields
        {
            Summary = "Weekly product sync with the design and research teams",
            Location = "Room 3, 12th floor",
            Description = "Agenda:\n1. Release notes\n2. Customer feedback",
            Start = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 10, 0, 0, TimeSpan.FromHours(8))),
            End = CalendarTime.At(new DateTimeOffset(2026, 12, 22, 11, 0, 0, TimeSpan.FromHours(8))),
            TimeZone = "Asia/Taipei",
            Guests =
            [
                new CalendarAttendee(new InvitePerson("Alice Chen", "alice@example.com"), CalendarAttendeeRole.Required, InviteParticipation.Accepted),
                new CalendarAttendee(new InvitePerson("Bob Lee", "bob@example.org"), CalendarAttendeeRole.Required, InviteParticipation.Tentative),
                new CalendarAttendee(new InvitePerson(null, "carol@example.net"), CalendarAttendeeRole.Optional, InviteParticipation.NeedsAction),
            ],
            Alarms = [new CalendarAlarm(TimeSpan.FromMinutes(-10)), new CalendarAlarm(TimeSpan.FromHours(-1))],
            Recurrence = new CalendarRecurrenceRule { Frequency = CalendarFrequency.Weekly, Interval = 2, Weekdays = CalendarWeekdays.Tuesday | CalendarWeekdays.Thursday, Count = 12 },
        },
    };

    /// <summary>規則與提醒都不能以介面表示的事件。</summary>
    public static EditableCalendarEvent Unrepresentable() => Meeting() with
    {
        RecurrenceEditable = false,
        RecurrenceText = "FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1",
        AlarmsEditable = false,
        Fields = Meeting().Fields with { Recurrence = null, Guests = [] },
    };

    /// <summary>等版面完成。</summary>
    public async Task SettleAsync()
    {
        Window.UpdateLayout();
        await AuditHost.SettleAsync();
        Window.UpdateLayout();
    }

    /// <summary>只繪製編輯器本身（以 WPF 的繪製，不擷取螢幕），存成 PNG 放在建置輸出的截圖目錄下的行事曆資料夾。</summary>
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
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        string directory = Path.Combine(RepositoryRoot, "artifacts", "screenshots", "calendar");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, name + ".png");
        using FileStream file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    private static string RepositoryRoot =>
        typeof(CalendarEditorScreen).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(attribute => attribute.Key == "RepositoryRoot").Value!;

    /// <summary>編輯器的工廠：替身的編輯服務（載入 <paramref name="editing"/> 的事件）、真正的時區清單、沒有建議、確認一律取消、台北的固定時間。</summary>
    public static CalendarEventEditorFactory CreateFactory(Editing editing)
    {
        var time = new FixedTime(Now);
        return new CalendarEventEditorFactory(new CalendarEditorServices(
            editing,
            new CalendarTimeZoneCatalog(time),
            new NoSuggestions(),
            new ConfirmationService(new Cancelling()),
            time)
        {
            ProposeNewTime = _ => Task.CompletedTask,
        });
    }

    private static async Task<CalendarEditorScreen> OpenAsync(EditableCalendarEvent? target, double width)
    {
        var editing = new Editing { Loaded = target };
        CalendarEventEditorFactory factory = CreateFactory(editing);
        CalendarEventEditorViewModel editor = target is null
            ? await factory.CreateAsync(cancellationToken: TestContext.Current.CancellationToken)
            : await factory.OpenAsync(target.Resource, target.Occurrence, TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("The editor did not open.");

        var view = (FrameworkElement)Activator.CreateInstance(AuditHost.DesktopType("MailDesk.Desktop.Calendar.Editing.CalendarEventEditorView"))!;
        view.DataContext = editor;
        view.Width = width;
        view.HorizontalAlignment = HorizontalAlignment.Left;
        view.VerticalAlignment = VerticalAlignment.Top;
        var host = AuditHost.ForWindowsOnly();
        Window window = await host.HostAsync(new Grid { Children = { view } }, "MailDesk.Audit.CalendarEditor");
        window.Height = 1600;
        var screen = new CalendarEditorScreen(host, editing, editor, view, window);
        await screen.SettleAsync();
        return screen;
    }

    /// <summary>台北的固定時間。</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.FindSystemTimeZoneById("Taipei Standard Time");

        public override DateTimeOffset GetUtcNow() => now.ToUniversalTime();
    }

    /// <summary>編輯服務的替身：兩個行事曆，修改一律排入。</summary>
    internal sealed class Editing : ICalendarEditing
    {
        public static readonly CalendarId Work = new(1);

        public EditableCalendarEvent? Loaded { get; init; }

        public Task<EditableCalendarEvent?> LoadAsync(CalendarResourceId resource, CalendarTime? occurrence, CancellationToken cancellationToken = default) => Task.FromResult(Loaded);

        public Task<IReadOnlyList<CalendarInfo>> GetWritableCalendarsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CalendarInfo>>(
            [
                new(Work, new AccountId(1), "Work", "#C02A5B", false, false, CalendarOwnership.Mine),
                new(new CalendarId(2), new AccountId(2), "Family", "#FFD54F", false, false, CalendarOwnership.Mine),
            ]);

        public Task<CalendarId?> GetDefaultCalendarAsync(CancellationToken cancellationToken = default) => Task.FromResult<CalendarId?>(Work);

        public Task<CalendarEventEditResult> CreateAsync(CalendarCreateRequest request, CancellationToken cancellationToken = default) => Queued();

        public List<CalendarUpdateRequest> Updated { get; } = [];

        public Task<CalendarEventEditResult> UpdateAsync(CalendarUpdateRequest request, CancellationToken cancellationToken = default)
        {
            Updated.Add(request);
            return Queued();
        }

        public Task<CalendarEventEditResult> DeleteAsync(CalendarDeleteRequest request, CancellationToken cancellationToken = default) => Queued();

        public Task OverwriteAsync(CalendarChangeId change, CancellationToken cancellationToken = default) => Task.CompletedTask;

        private static Task<CalendarEventEditResult> Queued() => Task.FromResult(new CalendarEventEditResult(CalendarEditOutcome.Queued));
    }

    private sealed class NoSuggestions : IRecipientSuggestions
    {
        public Task<IReadOnlyList<RecipientSuggestion>> FindAsync(IReadOnlyList<AccountId> accounts, string query, int limit, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RecipientSuggestion>>([]);
    }

    private sealed class Cancelling : IConfirmationPresenter
    {
        public Task<ConfirmationResult> ShowAsync(ConfirmationDialog dialog) => Task.FromResult(ConfirmationResult.Cancelled);
    }
}
