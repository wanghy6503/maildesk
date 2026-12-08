using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Settings;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Integration;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Startup;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;
using DesktopSettingsCenter = MailDesk.Desktop.SettingsCenter.SettingsCenter;

namespace MailDesk.WebView.Tests.SettingsCenterHosting;

/// <summary>
/// 設定中心第一次真正載入每個已登錄頁面的檢視：以桌面程式真正的組合根（與啟動流程相同的註冊）列舉登錄的頁面，
/// 逐一建立頁面的 ViewModel、讀取、建立它的檢視並排版，斷言沒有任何繫結錯誤、每個可以搜尋的項目都在檢視中有標示的元素。
/// 也以同樣的頁面建立設定中心的視窗（不顯示）並切到每一頁。不需要前景、不顯示任何視窗。
/// </summary>
public sealed class SettingsCenterViewTests : IDisposable
{
    private static readonly TimeSpan LoadTimeout = TimeSpan.FromSeconds(15);

    private readonly string _profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_profileDirectory))
        {
            Directory.Delete(_profileDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task The_binding_error_capture_reports_a_wrong_binding_path()
    {
        await RegionApp.InvokeAsync(async _ =>
        {
            using var errors = BindingErrors.Capture();
            var text = new TextBlock { DataContext = new { Present = "x" } };
            text.SetBinding(TextBlock.TextProperty, new Binding("Missing"));
            await Layout(text);

            Assert.Contains(errors.Messages, message => message.Contains("Missing", StringComparison.Ordinal));
        });
    }

    [Fact]
    public async Task A_missing_static_resource_fails_while_the_view_is_created()
    {
        await RegionApp.InvokeAsync(_ =>
        {
            const string Xaml = """
                <UserControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
                  <TextBlock Style="{StaticResource MailDesk.Tests.DoesNotExist}" />
                </UserControl>
                """;
            Assert.ThrowsAny<Exception>(() => System.Windows.Markup.XamlReader.Parse(Xaml));
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Every_registered_page_loads_its_view_without_binding_errors_and_marks_every_searchable_item()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using ServiceProvider provider = Build(theme, sampleData: false);
            List<Registration> pages = Registrations(provider);
            Assert.NotEmpty(pages);
            await AssertPagesLoadAsync(provider, pages);
        });
    }

    [Fact]
    public async Task Every_page_registered_with_sample_data_loads_its_view_without_binding_errors()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using ServiceProvider provider = Build(theme, sampleData: true);
            List<Registration> pages = Registrations(provider);
            Assert.NotEmpty(pages);
            await AssertPagesLoadAsync(provider, pages);
        });
    }

    [Fact]
    public async Task The_window_hosts_every_registered_page_and_names_every_category_and_page_for_assistive_technology()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using ServiceProvider provider = Build(theme, sampleData: false);
            List<Registration> pages = Registrations(provider);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            using var errors = BindingErrors.Capture();
            var center = new SettingsCenterViewModel(pages.Select(page => new SettingsCenterPageSource(page.Descriptor, context => page.Create(provider, context))));
            Window window = CreateWindow(center, pages.ToDictionary(page => page.Descriptor.Id, page => page.View));
            try
            {
                Assert.Same(center, window.DataContext);
                Assert.Equal(11, center.Categories.Count);
                Assert.NotNull(center.Confirmations);

                foreach (Registration page in pages)
                {
                    Assert.True(await center.ShowAsync(page.Descriptor.Id));
                    var view = (FrameworkElement?)window.GetType().GetProperty("CurrentView")!.GetValue(window);
                    Assert.NotNull(view);
                    Assert.IsType(page.View, view);
                    Assert.Same(center.CurrentPage, view.DataContext);
                    await Layout(view);
                }

                // 沒有頁面的分類也列出（只顯示說明）
                Assert.All(center.Categories, category => Assert.False(string.IsNullOrWhiteSpace(category.Title)));
                Assert.All(center.Pages, page => Assert.False(string.IsNullOrWhiteSpace(page.Title)));
                Assert.Empty(errors.Messages);
            }
            finally
            {
                // 視窗沒有顯示過，不經過關閉的流程：直接釋放設定中心與它建立的頁面
                center.Dispose();
            }
        });
    }

    [Fact]
    public async Task The_shown_window_navigates_from_its_lists_reverts_a_refused_switch_finds_and_highlights_every_item_and_closes()
    {
        await RegionApp.InvokeAsync(async theme =>
        {
            await using ServiceProvider provider = Build(theme, sampleData: false);

            // 兩份放行清單各有一個項目，清單項目的範本因此真的建立
            ((MailDesk.Core.Reading.IRemoteContentAllowList)provider.GetRequiredService(typeof(MailDesk.Core.Reading.IRemoteContentAllowList))).Allow("news@example.com");
            provider.GetRequiredService<MailDesk.Presentation.Reading.Links.TrustedLinkDomains>().Add("example.com");

            List<Registration> pages = Registrations(provider);
            var busy = new BusyPage();
            var descriptor = new SettingsCenterPageDescriptor(BusyPage.PageId, SettingsCategory.AccountsAndIdentities, 1_000, () => "Busy", () => []);
            Dictionary<string, Type> views = pages.ToDictionary(page => page.Descriptor.Id, page => page.View);
            views[BusyPage.PageId] = typeof(Border);
            var center = new SettingsCenterViewModel(
                [
                    .. pages.Select(page => new SettingsCenterPageSource(page.Descriptor, context => page.Create(provider, context))),
                    new SettingsCenterPageSource(descriptor, _ => busy),
                ]);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            using var errors = BindingErrors.Capture();
            Window window = CreateWindow(center, views);
            bool closed = false;
            window.Closed += (_, _) => closed = true;
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;

            // 載入時的焦點要求會啟用視窗而搶走使用者的前景：在作業系統層級停用它，邏輯焦點的斷言不受影響
            Accessibility.AuditHost.KeepInactive(window);
            try
            {
                // 以深連結開啟到某個項目：視窗載入之後邏輯焦點在那個項目，而不是搜尋框
                await center.ShowAsync(AppearancePageId, "density");
                window.Show();
                await Settle();
                FrameworkElement density = FindItem(window, "density")!;
                Assert.NotNull(density);
                Assert.True(IsWithin(FocusManager.GetFocusedElement(window) as DependencyObject, density), "The deep-linked item did not get the focus.");

                // 從分類清單切換
                var categories = (ListBox)window.FindName("CategoryList");
                SettingsCenterCategory about = center.Categories.Single(category => category.Category == SettingsCategory.About);
                Select(categories, about);
                await Settle();
                Assert.Same(about, center.SelectedCategory);

                // 不允許離開的頁面：切換被拒絕，清單的選取回到原本的分類
                await center.ShowAsync(BusyPage.PageId);
                await Settle();
                SettingsCenterCategory accounts = center.SelectedCategory!;
                busy.MayLeave = false;
                Select(categories, center.Categories[0]);
                await Settle();
                Assert.Same(accounts, center.SelectedCategory);
                Assert.Same(accounts, categories.SelectedItem);
                busy.MayLeave = true;

                // 每一頁的每個可以搜尋的項目都找得到，標示不擲出
                foreach (Registration page in pages)
                {
                    foreach (SettingsSearchEntry entry in page.Descriptor.SearchEntries())
                    {
                        Assert.True(await center.ShowAsync(page.Descriptor.Id, entry.ItemId));
                        await Settle();
                        Assert.True(FindItem(window, entry.ItemId) is not null, $"{page.Descriptor.Id}.{entry.ItemId} was not found in the shown window.");
                    }
                }

                Assert.Empty(errors.Messages);
            }
            finally
            {
                // 第一次關閉被取消，確認之後才真的關閉
                window.Close();
                await Settle();
            }

            Assert.True(closed);
            Assert.Null(center.CurrentPage);
        });
    }

    private const string AppearancePageId = "appearance";

    /// <summary>與使用者（或 UI Automation 的選取）相同的方式選擇清單項目：選取它的容器。</summary>
    private static void Select(ListBox list, object item) =>
        ((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(item)).IsSelected = true;

    private static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    private static FrameworkElement? FindItem(Window window, string itemId) =>
        (FrameworkElement?)window.GetType().GetMethod("FindItem")!.Invoke(window, [itemId]);

    private static bool IsWithin(DependencyObject? element, DependencyObject ancestor)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, ancestor))
            {
                return true;
            }
        }

        return false;
    }

    private static async Task AssertPagesLoadAsync(ServiceProvider provider, List<Registration> pages)
    {
        EnsureApplicationResources();

        // 先讓之前留下的版面與繫結工作做完，收集到的錯誤才屬於這裡建立的檢視
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        List<string> failures = [];
        foreach (Registration registration in pages)
        {
            using var errors = BindingErrors.Capture();
            string id = registration.Descriptor.Id;
            ISettingsCenterPage page;
            try
            {
                page = registration.Create(provider, Context());
            }
            catch (Exception exception)
            {
                failures.Add($"{id}: creating the page failed: {exception.GetType().Name}: {exception.Message}");
                continue;
            }

            using (page)
            {
                Assert.Equal(id, page.Id);
                try
                {
                    await page.LoadAsync().WaitAsync(LoadTimeout);
                }
                catch (Exception exception)
                {
                    failures.Add($"{id}: loading the page failed: {exception.GetType().Name}: {exception.Message}");
                }

                FrameworkElement view;
                try
                {
                    view = (FrameworkElement)Activator.CreateInstance(registration.View)!;
                }
                catch (Exception exception)
                {
                    failures.Add($"{id}: creating the view failed: {(exception.InnerException ?? exception).Message}");
                    continue;
                }

                view.DataContext = page;
                await Layout(view);
                failures.AddRange(errors.Messages.Select(message => $"{id}: {message}"));

                HashSet<string> marked = [.. Descendants(view).Select(DesktopSettingsCenter.GetItemId).OfType<string>()];
                foreach (SettingsSearchEntry entry in registration.Descriptor.SearchEntries())
                {
                    if (!marked.Contains(entry.ItemId))
                    {
                        failures.Add($"{id}: the searchable item '{entry.ItemId}' has no element marked with SettingsCenter.ItemId.");
                    }
                }
            }
        }

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    private static SettingsCenterPageContext Context() => new(() => null, (_, _) => { }, CancellationToken.None);

    private static async Task Layout(FrameworkElement view)
    {
        view.Measure(new Size(760, 2000));
        view.Arrange(new Rect(0, 0, 760, 2000));
        view.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        view.UpdateLayout();
    }

    /// <summary>與應用程式物件相同的資源：設計系統的入口字典（測試環境已合併）再加上外殼自己的轉換器。</summary>
    private static void EnsureApplicationResources()
    {
        ResourceDictionary resources = Application.Current.Resources;
        if (!resources.Contains("MailDesk.BooleanToVisibility"))
        {
            resources.Add("MailDesk.BooleanToVisibility", new BooleanToVisibilityConverter());
        }
    }

    private static Window CreateWindow(SettingsCenterViewModel center, Dictionary<string, Type> views)
    {
        EnsureApplicationResources();
        Type type = DesktopType("MailDesk.Desktop.SettingsCenter.SettingsCenterWindow");
        return (Window)Activator.CreateInstance(type, center, (IReadOnlyDictionary<string, Type>)views, (Action<Task>)(_ => { }))!;
    }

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

    private static Type DesktopType(string name) => typeof(DesktopSettingsCenter).Assembly.GetType(name, throwOnError: true)!;

    /// <summary>容器中登錄的頁面（桌面程式內部的登錄型別以反射讀取）。</summary>
    private static List<Registration> Registrations(IServiceProvider provider)
    {
        Type type = DesktopType("MailDesk.Desktop.SettingsCenter.SettingsCenterPageRegistration");
        return
        [
            .. provider.GetServices(type).Select(registration => new Registration(
                (SettingsCenterPageDescriptor)type.GetProperty("Descriptor")!.GetValue(registration)!,
                (Type)type.GetProperty("View")!.GetValue(registration)!,
                (Func<IServiceProvider, SettingsCenterPageContext, ISettingsCenterPage>)type.GetProperty("Create")!.GetValue(registration)!)),
        ];
    }

    /// <summary>與啟動流程相同的註冊；主視窗不在其中，回饋的呈現改用不顯示任何東西的替身。</summary>
    private ServiceProvider Build(ThemeService theme, bool sampleData)
    {
        string directory = Path.Combine(_profileDirectory, sampleData ? "sample" : "mail");
        Directory.CreateDirectory(directory);
        var options = new StartupOptions { ProfileDirectory = directory, Unattended = true, SampleData = sampleData };
        ProfileLayout profile = ProfileLayout.Resolve(directory);
        profile.EnsureCreated();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new Serilog.Core.LoggingLevelSwitch());
        services.AddSingleton(options);
        services.AddSingleton(profile);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(theme);
        services.AddSingleton<ISettingsStore>(new InMemorySettingsStore());
        Invoke("MailDesk.Desktop.Shell.ShellServiceCollectionExtensions", "AddShell", services, options);
        Invoke("MailDesk.Desktop.Integration.IntegrationServiceCollectionExtensions", "AddWindowsIntegration", services, AppIdentity.ForCurrentProcess(profile));
        Invoke("MailDesk.Desktop.Tray.TrayServiceCollectionExtensions", "AddTrayAndStartup", services);
        var silent = new SilentPresenter();
        services.AddSingleton<IAnnouncer>(silent);
        services.AddSingleton<IOverlayPresenter>(silent);
        services.AddSingleton<IConfirmationPresenter>(new RecordingConfirmationPresenter());
        ServiceProvider provider = services.BuildServiceProvider();
        if (!sampleData)
        {
            provider.GetRequiredService<MailDesk.Infrastructure.Storage.MigrationRunner>().Migrate();
        }

        return provider;
    }

    private static void Invoke(string type, string method, params object[] arguments)
    {
        MethodInfo add = DesktopType(type).GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type}.{method} was not found.");
        add.Invoke(null, arguments);
    }

    private sealed record Registration(
        SettingsCenterPageDescriptor Descriptor,
        Type View,
        Func<IServiceProvider, SettingsCenterPageContext, ISettingsCenterPage> Create);

    /// <summary>可以控制是否允許離開的頁面（例如備份進行中）。</summary>
    private sealed class BusyPage : ISettingsCenterPage
    {
        public const string PageId = "busyForTests";

        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged
        {
            add { }
            remove { }
        }

        public bool MayLeave { get; set; } = true;

        public string Id => PageId;

        public Task LoadAsync() => Task.CompletedTask;

        public Task<bool> ConfirmLeaveAsync() => Task.FromResult(MayLeave);

        public void Dispose()
        {
        }
    }

    private sealed class SilentPresenter : IAnnouncer, IOverlayPresenter
    {
        public void Announce(string text)
        {
        }

        public void Show(OverlayViewModel overlay)
        {
        }
    }

    /// <summary>
    /// 收集 WPF 的資料繫結錯誤（找不到屬性、型別轉換失敗等）。WPF 只在偵錯工具附加或追蹤來源被重新整理過之後才輸出繫結的追蹤，
    /// 所以先重新整理再加上收集的接聽程式；釋放時移除。
    /// </summary>
    private sealed class BindingErrors : TraceListener
    {
        private BindingErrors()
        {
        }

        public List<string> Messages { get; } = [];

        public static BindingErrors Capture()
        {
            var listener = new BindingErrors();
            PresentationTraceSources.Refresh();
            PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Error;
            PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
            return listener;
        }

        public override void Write(string? message)
        {
        }

        public override void WriteLine(string? message)
        {
            if (!string.IsNullOrWhiteSpace(message))
            {
                Messages.Add(message);
            }
        }

        protected override void Dispose(bool disposing)
        {
            PresentationTraceSources.DataBindingSource.Listeners.Remove(this);
            base.Dispose(disposing);
        }
    }
}
