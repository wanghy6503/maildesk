using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Reading;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.AiTriage;

/// <summary>
/// 智慧整理的檢視在產品的資源下載入並繫結到呈現模型（不顯示任何視窗）：AI 管理視窗的分頁、閱讀區的卡片與每日簡報的視窗。
/// </summary>
public sealed class SmartTriageViewTests
{
    private static readonly ThreadId Thread = new(7);

    [Fact]
    public async Task The_settings_page_loads_with_the_accounts_and_the_endpoint()
    {
        await InChineseAsync(async () =>
        {
            var settings = new AiSettingsService(new MemorySettingsStore(), new MemorySecretStore(), TimeProvider.System, NullLogger<AiSettingsService>.Instance);
            var services = new AiSettingsServices(settings, AiModelCatalog.LoadEmbedded(), new SilentGateway(), TimeProvider.System, new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            using var page = new SmartTriagePageViewModel(services, new AiSettingsPageContext(() => null, _ => { }, CancellationToken.None), new StubTriageSettings(), new StubResults(), new StubDirectory());
            await page.LoadAsync();

            FrameworkElement view = Create("MailDesk.Desktop.Ai.Triage.SmartTriagePageView");
            view.DataContext = page;
            Layout(view, 1000);

            Assert.Equal(page.EndpointText, Find<TextBlock>(view, "MailDesk.AiSettings.SmartTriage.Endpoint").Text);
            Assert.Contains(Descendants(view).OfType<TextBlock>(), text => text.Text == "工作（me@example.com）");
            Assert.Equal("200", Find<Wpf.Ui.Controls.TextBox>(view, "MailDesk.AiSettings.SmartTriage.DailyLimit").Text);
            Assert.False(Find<Wpf.Ui.Controls.ToggleSwitch>(view, "MailDesk.AiSettings.SmartTriage.Enabled").IsEnabled);
        });
    }

    [Fact]
    public async Task The_reading_card_shows_the_fields_of_the_cached_card()
    {
        await InChineseAsync(async () =>
        {
            var results = new StubResults();
            results.Cards[Thread] = new SmartTriageResult(
                new MessageId(70),
                Thread,
                SmartTriageOrigin.Markup,
                null,
                AiNeedsAction.No,
                new SmartTriageCard(SmartTriageCardKind.Parcel) { Carrier = "Example Express", TrackingNumber = "EX123456789TW" },
                DateTimeOffset.UnixEpoch);
            using var card = new SmartTriageCardViewModel(results, new StubSource(), new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            await card.CurrentRefresh;

            FrameworkElement view = Create("MailDesk.Desktop.Ai.Triage.SmartTriageCard");
            view.DataContext = card;
            Layout(view, 360);

            Assert.True(card.IsVisible);
            Assert.Equal("包裹", Find<TextBlock>(view, "MailDesk.TriageCard.Title").Text);
            Assert.Contains(Descendants(view).OfType<TextBlock>(), text => text.Text == "EX123456789TW");
            Assert.Equal("取自郵件中的結構化資料", Find<TextBlock>(view, "MailDesk.TriageCard.Origin").Text);
        });
    }

    [Fact]
    public async Task The_briefing_window_loads_and_nothing_is_sent_until_the_user_asks()
    {
        await InChineseAsync(async () =>
        {
            var briefing = new StubBriefing();
            var view = new DailyBriefingViewModel(new DailyBriefingServices(
                briefing,
                new StubAvailability(),
                new StubClipboard(),
                TimeProvider.System,
                new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher)));
            var window = (Window)Activator.CreateInstance(DesktopType("MailDesk.Desktop.Ai.Triage.DailyBriefingWindow"), view)!;
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);

            Assert.Same(view, window.DataContext);
            Assert.Equal("每日簡報", window.Title);
            Assert.Equal(0, briefing.Prepares);
            window.Close();
        });
    }

    private static Task InChineseAsync(Func<Task> action) => RegionApp.InvokeAsync(async _ =>
    {
        CultureInfo original = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-TW");
        try
        {
            await action();
        }
        finally
        {
            CultureInfo.CurrentUICulture = original;
        }
    });

    private static Type DesktopType(string name) => typeof(MailDesk.Desktop.Reading.ReaderHost).Assembly.GetType(name, throwOnError: true)!;

    private static FrameworkElement Create(string name) => (FrameworkElement)Activator.CreateInstance(DesktopType(name))!;

    private static void Layout(FrameworkElement view, double width)
    {
        view.Measure(new Size(width, 2000));
        view.Arrange(new Rect(0, 0, width, 2000));
        view.UpdateLayout();
    }

    private static T Find<T>(DependencyObject root, string automationId)
        where T : DependencyObject =>
        Descendants(root).OfType<T>().First(element => AutomationProperties.GetAutomationId(element) == automationId);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private sealed class StubTriageSettings : ISmartTriageSettings
    {
        public event EventHandler? Changed;

        public bool AnyEnabled => false;

        public SmartTriageAccountSettings ForAccount(AccountId account) => new(account);

        public void Save(SmartTriageAccountSettings settings) => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class StubResults : ISmartTriageResults
    {
        public event EventHandler<SmartTriageResultsChangedEventArgs>? ResultsChanged;

        public Dictionary<ThreadId, SmartTriageResult> Cards { get; } = [];

        public Task<IReadOnlyDictionary<ThreadId, SmartTriageResult>> FindLatestAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<ThreadId, SmartTriageResult>>(new Dictionary<ThreadId, SmartTriageResult>());

        public Task<SmartTriageResult?> FindCardAsync(ThreadId thread, CancellationToken cancellationToken) => Task.FromResult(Cards.GetValueOrDefault(thread));

        public Task<IReadOnlyList<SmartTriageDay>> GetTodayAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<SmartTriageDay>>([]);

        public void Raise() => ResultsChanged?.Invoke(this, new SmartTriageResultsChangedEventArgs([]));
    }

    private sealed class StubDirectory : IMailboxDirectory
    {
        public event EventHandler? Changed;

        public ValueTask<MailboxDirectory> GetAsync(CancellationToken cancellationToken) =>
            ValueTask.FromResult(new MailboxDirectory([new AccountFolders(new Account(new AccountId(1), "工作", "me@example.com", 1), [])], new Dictionary<MailboxViewKind, FolderCounts>()));

        public void Raise() => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class StubSource : IAiReadingSource
    {
        public event EventHandler? Changed;

        public ThreadId? Thread => SmartTriageViewTests.Thread;

        public MessageId? FocusedMessage => null;

        public MessageId? LastMessage => null;

        public void Reveal(MessageId message) => Changed?.Invoke(this, EventArgs.Empty);
    }

    private sealed class StubBriefing : IDailyBriefing
    {
        public int Prepares { get; private set; }

        public Task<DailyBriefingRequest> PrepareAsync(AiOutputLanguage language, CancellationToken cancellationToken)
        {
            Prepares++;
            return Task.FromException<DailyBriefingRequest>(new DailyBriefingException(DailyBriefingProblem.NoHighlights));
        }

        public Task<IAiTask> StartAsync(DailyBriefingRequest request, CancellationToken cancellationToken) => throw new InvalidOperationException("Nothing is started in this test.");
    }

    private sealed class StubAvailability : IAiAvailability
    {
        public event EventHandler? Changed;

        public AiAvailabilityState State => AiAvailabilityState.Configured;

        public bool IsConfigured => true;

        public string? UnavailableReason => null;

        public string SetUpLabel => "設定 AI";

        public bool CanOpenSettings => true;

        public void OpenSettings() => Changed?.Invoke(this, EventArgs.Empty);

        public string? FindUnavailableReason(string commandId) => null;

        public FeedbackAction? CreateSetUpAction() => null;

        public FeedbackAction? SetUpActionFor(string reason) => null;
    }

    private sealed class StubClipboard : ITextClipboard
    {
        public bool TrySetText(string text) => true;
    }

    private sealed class SilentGateway : IAiGateway
    {
        public Task<IAiTask> StartTaskAsync(AiTaskDefinition definition, CancellationToken cancellationToken) => throw new InvalidOperationException("The view must not run AI.");

        public Task<IAiCallSession> OpenSessionAsync(AiSessionOptions options, CancellationToken cancellationToken) => throw new InvalidOperationException("The view must not run AI.");

        public AiEndpointDescription? DescribeEndpoint(AiAction action, AiModelProfileId? model = null) => null;

        public Task<IReadOnlyList<AiCachedResult?>> FindCachedResultsAsync(IReadOnlyList<AiResultLookup> lookups, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AiCachedResult?>>([]);

        public Task<int> ClearCacheAsync(CancellationToken cancellationToken) => Task.FromResult(0);

        public Task<AiModelListResult> ListModelsAsync(AiProviderId provider, CancellationToken cancellationToken) => Task.FromResult(AiModelListResult.NotSupported);

        public Task<AiConnectionTestResult> TestConnectionAsync(AiModelProfileId model, CancellationToken cancellationToken) =>
            Task.FromResult(new AiConnectionTestResult(false, null, null, false, null, new AiFailure(AiFailureReason.NotConfigured)));

        public Task<AiUsageOverview> GetUsageAsync(CancellationToken cancellationToken)
        {
            var period = new AiUsagePeriod(DateTimeOffset.UnixEpoch, 0, 0, 0m, 0);
            return Task.FromResult(new AiUsageOverview(period, period, AiBudgetSettings.None));
        }
    }

    private sealed class MemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, object?> _sections = [];

        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) => _sections.TryGetValue(section, out object? value) && value is T typed ? typed : defaultValue;

        public void Write<T>(string section, T value) => _sections[section] = value;
    }

    private sealed class MemorySecretStore : MailDesk.Core.Accounts.ISecretStore
    {
        private readonly Dictionary<MailDesk.Core.Accounts.SecretId, string> _secrets = [];

        public MailDesk.Core.Accounts.SecretId Create(string value)
        {
            var id = MailDesk.Core.Accounts.SecretId.New();
            _secrets[id] = value;
            return id;
        }

        public MailDesk.Core.Accounts.SecretReadResult Read(MailDesk.Core.Accounts.SecretId id) =>
            _secrets.TryGetValue(id, out string? value) ? new MailDesk.Core.Accounts.SecretFound(value) : throw new KeyNotFoundException();

        public void Replace(MailDesk.Core.Accounts.SecretId id, string value) => _secrets[id] = value;

        public void Delete(MailDesk.Core.Accounts.SecretId id) => _secrets.Remove(id);
    }
}
