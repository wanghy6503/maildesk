using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Accounts;
using MailDesk.Core.Ai;
using MailDesk.Core.Settings;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Presentation.Ai;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.WebView.Tests.AiSettings;

/// <summary>
/// AI 管理視窗的檢視在產品的資源下載入並繫結到分頁的呈現模型（不顯示任何視窗）；密碼欄的金鑰只在保存時被讀取一次，
/// 保存之後欄位清除、介面只顯示金鑰的狀態，設定檔中沒有金鑰。
/// </summary>
public sealed class AiSettingsViewTests
{
    private const string Key = "key-for-tests-0001";

    [Fact]
    public async Task The_provider_page_reads_the_key_field_once_clears_it_and_shows_only_the_key_state()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            var store = new MemorySettingsStore();
            var secrets = new MemorySecretStore();
            AiSettingsServices services = Services(store, secrets);
            var page = new AiProvidersPageViewModel(services, Context());
            await page.LoadAsync();
            await page.NewProviderAsync(page.Templates.Single(template => template.Template.Id == "openai-compatible"));
            page.Provider!.Name = "Example AI";
            page.Provider.BaseAddress = "https://ai.example.com/v1";

            FrameworkElement view = Create("MailDesk.Desktop.Ai.AiProvidersPageView");
            view.DataContext = page;
            Layout(view);
            PasswordBox key = Find<PasswordBox>(view, "MailDesk.AiSettings.Provider.Key");
            key.Password = Key;
            Assert.True(page.Provider.HasKeyText);

            page.SaveProviderCommand.Execute(null);
            Layout(view);

            Assert.Equal(string.Empty, key.Password);
            Assert.Equal([Key], secrets.Values);
            Assert.All(store.Written, json => Assert.DoesNotContain(Key, json, StringComparison.Ordinal));
            Assert.Equal(AiText.KeyState(AiKeyState.Bound), Find<TextBlock>(view, "MailDesk.AiSettings.Provider.KeyStatus").Text);
            Assert.Equal(Visibility.Collapsed, key.Visibility);
            Assert.All(Descendants(view).OfType<TextBlock>(), text => Assert.DoesNotContain(Key, text.Text, StringComparison.Ordinal));
            Assert.All(Descendants(view).OfType<TextBox>(), text => Assert.DoesNotContain(Key, text.Text, StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task The_window_and_every_built_in_page_load_with_the_product_resources()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            AiSettingsServices services = Services(new MemorySettingsStore(), new MemorySecretStore());
            AiProviderSettings provider = services.Settings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", null);
            AiModelProfile model = services.Settings.AddModel(services.Catalog.CreateDraft(provider.Id, provider.Kind, "local-model"));
            services.Settings.SetDefaultModel(model.Id);

            (Type Page, string View)[] pages =
            [
                (typeof(AiProvidersPageViewModel), "MailDesk.Desktop.Ai.AiProvidersPageView"),
                (typeof(AiFeaturesPageViewModel), "MailDesk.Desktop.Ai.AiFeaturesPageView"),
                (typeof(AiDataSharingPageViewModel), "MailDesk.Desktop.Ai.AiDataSharingPageView"),
            ];
            using var settings = new AiSettingsViewModel(
            [
                context => new AiProvidersPageViewModel(services, context),
                context => new AiFeaturesPageViewModel(services, context),
                context => new AiDataSharingPageViewModel(services, context),
            ]);
            await settings.LoadAsync();

            foreach (IAiSettingsPage page in settings.Pages)
            {
                FrameworkElement view = Create(pages.Single(entry => entry.Page == page.GetType()).View);
                view.DataContext = page;
                Layout(view);
                Assert.Contains(Descendants(view).OfType<TextBlock>(), text => text.Text.Length > 0);
            }

            Type windowType = DesktopType("MailDesk.Desktop.Ai.AiSettingsWindow");
            var window = (Window)Activator.CreateInstance(
                windowType,
                settings,
                pages.Select(entry => (entry.Page, DesktopType(entry.View))),
                (Action<Task>)(_ => { }))!;
            Assert.Same(settings, window.DataContext);
            Assert.IsType<MailDesk.DesignSystem.Feedback.DialogHost>(window.Content);
        });
    }

    private static AiSettingsServices Services(MemorySettingsStore store, MemorySecretStore secrets) => new(
        new AiSettingsService(store, secrets, TimeProvider.System, NullLogger<AiSettingsService>.Instance),
        AiModelCatalog.LoadEmbedded(),
        new SilentGateway(),
        TimeProvider.System,
        new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));

    private static AiSettingsPageContext Context() => new(() => null, _ => { }, CancellationToken.None);

    private static Type DesktopType(string name) => typeof(MailDesk.Desktop.Reading.ReaderHost).Assembly.GetType(name, throwOnError: true)!;

    private static FrameworkElement Create(string name) => (FrameworkElement)Activator.CreateInstance(DesktopType(name))!;

    private static void Layout(FrameworkElement view)
    {
        view.Measure(new Size(1000, 760));
        view.Arrange(new Rect(0, 0, 1000, 760));
        view.UpdateLayout();
    }

    private static T Find<T>(DependencyObject root, string automationId)
        where T : DependencyObject =>
        Descendants(root).OfType<T>().Single(element => AutomationProperties.GetAutomationId(element) == automationId);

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

    /// <summary>以 JSON 保存每次寫入的設定，測試可以檢查設定檔的內容。</summary>
    private sealed class MemorySettingsStore : ISettingsStore
    {
        private readonly Dictionary<string, string> _sections = [];

        public List<string> Written { get; } = [];

        public SettingsRecovery? Recovery => null;

        public T Read<T>(string section, T defaultValue) =>
            _sections.TryGetValue(section, out string? json) ? JsonSerializer.Deserialize<T>(json)! : defaultValue;

        public void Write<T>(string section, T value)
        {
            string json = JsonSerializer.Serialize(value);
            _sections[section] = json;
            Written.Add(json);
        }
    }

    private sealed class MemorySecretStore : ISecretStore
    {
        private readonly Dictionary<SecretId, string> _secrets = [];

        public IReadOnlyCollection<string> Values => _secrets.Values;

        public SecretId Create(string value)
        {
            SecretId id = SecretId.New();
            _secrets[id] = value;
            return id;
        }

        public SecretReadResult Read(SecretId id) => _secrets.TryGetValue(id, out string? value) ? new SecretFound(value) : throw new KeyNotFoundException();

        public void Replace(SecretId id, string value) => _secrets[id] = value;

        public void Delete(SecretId id) => _secrets.Remove(id);
    }

    /// <summary>設定介面的閘道替身：沒有任何端點、不執行任何 AI。</summary>
    private sealed class SilentGateway : IAiGateway
    {
        public Task<IAiTask> StartTaskAsync(AiTaskDefinition definition, CancellationToken cancellationToken) => throw new InvalidOperationException("The settings must not run AI.");

        public Task<IAiCallSession> OpenSessionAsync(AiSessionOptions options, CancellationToken cancellationToken) => throw new InvalidOperationException("The settings must not run AI.");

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
}
