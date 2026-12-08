using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Core.Updates;
using MailDesk.DesignSystem.Theming;
using MailDesk.Desktop.Integration;
using MailDesk.Infrastructure.Profiles;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Startup;
using MailDesk.Presentation.Updates;
using MailDesk.WebView.Tests.ReaderHosting;
using MailDesk.WebView.Tests.WebRegion;
using Microsoft.Extensions.DependencyInjection;
using DesktopSettingsCenter = MailDesk.Desktop.SettingsCenter.SettingsCenter;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 稽核用的桌面程式組合根：與啟動流程相同的註冊，但不顯示任何視窗、不取得前景。
/// 視窗一律建立在畫面之外且不啟用，只為了讓樣板與自動化對等項真正產生。
/// </summary>
internal sealed partial class AuditHost : IAsyncDisposable
{
    /// <summary>視窗建立在使用者看不到的位置；稽核只讀取自動化對等項，不需要任何像素。</summary>
    private const double OffScreen = -20_000;

    private readonly string _profileDirectory = Path.Combine(Path.GetTempPath(), "MailDesk.Tests", Guid.NewGuid().ToString("N"));
    private readonly List<Window> _windows = [];
    private readonly List<IDisposable> _disposables = [];
    private ServiceProvider? _provider;

    public ServiceProvider Provider => _provider ?? throw new InvalidOperationException("The host has not been built yet.");

    /// <summary>只需要在畫面之外承載視窗、不需要桌面程式的服務時使用。</summary>
    public static AuditHost ForWindowsOnly() => new();

    /// <summary>
    /// 建立容器。<paramref name="shellPresenters"/> 為 <see langword="true"/> 時，回饋、覆蓋介面與確認對話框由主視窗呈現
    /// （與啟動流程相同）；否則改用不顯示任何東西的替身，不需要建立主視窗。
    /// </summary>
    /// <param name="updates">更新服務；啟動流程另外登錄它，沒有提供時與開發建置相同，「關於」頁不顯示更新的操作。</param>
    public static async Task<AuditHost> CreateAsync(ThemeService theme, bool sampleData, bool shellPresenters = false, IUpdateService? updates = null)
    {
        EnsureApplicationResources();
        var host = new AuditHost();
        host.Build(theme, sampleData, shellPresenters, updates);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        return host;
    }

    /// <summary>容器中登錄的設定中心頁面。</summary>
    public IReadOnlyList<PageRegistration> SettingsPages()
    {
        Type type = DesktopType("MailDesk.Desktop.SettingsCenter.SettingsCenterPageRegistration");
        return
        [
            .. Provider.GetServices(type).Select(registration => new PageRegistration(
                (SettingsCenterPageDescriptor)type.GetProperty("Descriptor")!.GetValue(registration)!,
                (Type)type.GetProperty("View")!.GetValue(registration)!,
                (Func<IServiceProvider, SettingsCenterPageContext, ISettingsCenterPage>)type.GetProperty("Create")!.GetValue(registration)!)),
        ];
    }

    /// <summary>建立並載入一個設定中心頁面的檢視，排版之後交給呼叫端稽核。</summary>
    public async Task<FrameworkElement> SettingsPageViewAsync(PageRegistration registration, TimeSpan loadTimeout)
    {
        ISettingsCenterPage page = registration.Create(Provider, new SettingsCenterPageContext(() => null, (_, _) => { }, CancellationToken.None));
        _disposables.Add(page);
        await page.LoadAsync().WaitAsync(loadTimeout);
        var view = (FrameworkElement)Activator.CreateInstance(registration.View)!;
        view.DataContext = page;
        await LayoutAsync(view);
        return view;
    }

    /// <summary>把一個檢視放進畫面之外、不啟用的視窗中，讓樣板與自動化對等項與真正執行時相同。</summary>
    public async Task<Window> HostAsync(FrameworkElement content, string automationId)
    {
        EnsureApplicationResources();
        var window = new Window
        {
            Content = content,
            Width = 1280,
            Height = 900,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = OffScreen,
            Top = OffScreen,
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(window, automationId);
        return await ShowAsync(window);
    }

    /// <summary>顯示一個已經建立好的視窗：位置在畫面之外、不啟用、不進工作列，因此不會取得前景。</summary>
    public async Task<Window> ShowAsync(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        EnsureApplicationResources();
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = OffScreen;
        window.Top = OffScreen;

        // 視窗位置的記憶會在來源建立時把視窗放回畫面上；在它之後再移回畫面之外，第一次繪製之前就生效。
        // 檢視載入時會把焦點放進第一個欄位，視窗因此會被啟用；由測試主機啟動的行程有前景的權限，啟用就會搶走
        // 使用者的前景。以作業系統層級停用視窗（與強制回應對話框停用擁有者的作法相同），焦點要求不會成功、
        // 視窗不會被啟用；WPF 的元素仍然是啟用的，自動化對等項讀到的狀態與真正執行時相同
        // 停用要在視窗代碼一建立就生效：有些視窗在來源初始化的過程中就已經載入並要求焦點
        KeepInactive(window);
        window.SourceInitialized += (_, _) =>
        {
            window.WindowState = WindowState.Normal;
            window.Left = OffScreen;
            window.Top = OffScreen;
        };
        _windows.Add(window);
        window.Show();
        await SettleAsync();
        if (window.IsActive || BrowserWindowKeys.IsForeground(window) || window.Left > OffScreen / 2 || window.Top > OffScreen / 2)
        {
            throw new InvalidOperationException($"An audited window was activated or moved onto the screen (active {window.IsActive}, foreground {BrowserWindowKeys.IsForeground(window)}, at {window.Left:0},{window.Top:0}).");
        }

        return window;
    }

    /// <summary>
    /// 視窗代碼一建立就在作業系統層級停用它：檢視載入時的焦點要求不會讓視窗被啟用，也就不會搶走使用者的前景。
    /// WPF 的元素仍然是啟用的，邏輯焦點與自動化對等項的狀態與真正執行時相同。
    /// </summary>
    public static void KeepInactive(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        PresentationSource.AddSourceChangedHandler(window, (_, e) =>
        {
            if (e.NewSource is HwndSource source)
            {
                EnableWindow(source.Handle, enable: false);
            }
        });
    }

    public static async Task LayoutAsync(FrameworkElement view)
    {
        ArgumentNullException.ThrowIfNull(view);
        EnsureApplicationResources();
        view.Measure(new Size(1280, 2000));
        view.Arrange(new Rect(0, 0, 1280, 2000));
        view.UpdateLayout();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        view.UpdateLayout();
    }

    public static async Task SettleAsync()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    public static IEnumerable<DependencyObject> Descendants(DependencyObject root)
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

    /// <summary>新增一個不連線的帳號（只寫入資料庫），讓需要帳號的畫面有內容可以稽核。只能用在沒有範例資料的容器。</summary>
    public Task<AccountId> AddAccountAsync(string address, string displayName)
    {
        MailStore store = Provider.GetRequiredService<MailStore>();
        return Provider.GetRequiredService<IStorageWriter>().ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            transaction => store.AddAccount(transaction, new NewAccount(address, displayName, AccountProvider.Imap)),
            TestContext.Current.CancellationToken);
    }

    /// <summary>以桌面程式的內部型別建立物件（建構式可以不是公開的）。</summary>
    public static T Create<T>(string typeName, params object?[] arguments) =>
        (T)Activator.CreateInstance(
            DesktopType(typeName),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            binder: null,
            arguments,
            culture: null)!;

    /// <summary>讀取物件的私有欄位；只用來取得桌面程式組合根已經建立好的服務。</summary>
    public static T Field<T>(object owner, string name) =>
        (T)(owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{owner.GetType().Name}.{name} was not found.")).GetValue(owner)!;

    /// <summary>呼叫物件的內部方法。</summary>
    public static object? Call(object owner, string name, params object?[] arguments) =>
        (owner.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException($"{owner.GetType().Name}.{name} was not found.")).Invoke(owner, arguments);

    /// <summary>
    /// 建立主視窗並接上外殼，再顯示在畫面之外。順序與啟動流程相同：主題、外殼（網頁區載入之前），再顯示；
    /// 設定是空的，視窗位置的記憶沒有保存過的位置，不會把視窗放回畫面上（顯示之後仍然檢查）。
    /// 關閉主視窗原本會結束應用程式，測試主機的應用程式要留給後面的測試，所以接上一個不結束的關閉流程。
    /// </summary>
    public async Task<Window> ShowMainWindowAsync(ThemeService theme)
    {
        var window = (Window)Service("MailDesk.Desktop.MainWindow");
        theme.Attach(window);
        PropertyInfo exit = window.GetType().GetProperty("Exit", BindingFlags.Instance | BindingFlags.NonPublic)!;
        exit.SetValue(window, DispatchProxy.Create(exit.PropertyType, typeof(StayingExit)));
        Call(window, "Attach", Service("MailDesk.Desktop.Shell.ShellContext"));
        await ShowAsync(window);
        await SettleAsync();
        return window;
    }

    /// <summary>容器中以桌面程式內部型別登錄的服務。</summary>
    public object Service(string typeName) => Provider.GetRequiredService(DesktopType(typeName));

    public static Type DesktopType(string name) => typeof(DesktopSettingsCenter).Assembly.GetType(name, throwOnError: true)!;

    public async ValueTask DisposeAsync()
    {
        foreach (Window window in _windows)
        {
            try
            {
                window.Close();
            }
            catch (InvalidOperationException)
            {
                // 視窗已經關閉
            }
        }

        _windows.Clear();
        await SettleAsync();
        foreach (IDisposable disposable in _disposables)
        {
            disposable.Dispose();
        }

        _disposables.Clear();
        if (_provider is not null)
        {
            await _provider.DisposeAsync();
            _provider = null;
        }

        if (Directory.Exists(_profileDirectory))
        {
            try
            {
                Directory.Delete(_profileDirectory, recursive: true);
            }
            catch (IOException)
            {
                // 設定檔目錄留給作業系統清理，不讓它讓測試失敗
            }
        }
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

    /// <summary>與啟動流程相同的註冊；回饋的呈現改用不顯示任何東西的替身，避免建立真正的主視窗。</summary>
    private void Build(ThemeService theme, bool sampleData, bool shellPresenters, IUpdateService? updates)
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
        services.AddSingleton(DesktopType("MailDesk.Desktop.MainWindow"));
        services.AddSingleton<ISettingsStore>(new InMemorySettingsStore());
        Invoke("MailDesk.Desktop.Shell.ShellServiceCollectionExtensions", "AddShell", services, options);
        Invoke("MailDesk.Desktop.Integration.IntegrationServiceCollectionExtensions", "AddWindowsIntegration", services, AppIdentity.ForCurrentProcess(profile));
        Invoke("MailDesk.Desktop.Tray.TrayServiceCollectionExtensions", "AddTrayAndStartup", services);
        if (updates is not null)
        {
            services.AddSingleton(updates);
            services.AddSingleton(provider => new UpdatePreferences(provider.GetRequiredService<ISettingsStore>()));
        }

        if (!shellPresenters)
        {
            var silent = new SilentAuditPresenter();
            services.AddSingleton<IAnnouncer>(silent);
            services.AddSingleton<IOverlayPresenter>(silent);
            services.AddSingleton<IConfirmationPresenter>(new RecordingConfirmationPresenter());
        }

        _provider = services.BuildServiceProvider();
        if (!sampleData)
        {
            _provider.GetRequiredService<MailDesk.Infrastructure.Storage.MigrationRunner>().Migrate();
        }
    }

    private static void Invoke(string type, string method, params object[] arguments)
    {
        MethodInfo add = DesktopType(type).GetMethod(method, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)
            ?? throw new InvalidOperationException($"{type}.{method} was not found.");
        add.Invoke(null, arguments);
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EnableWindow(nint window, [MarshalAs(UnmanagedType.Bool)] bool enable);

    internal sealed record PageRegistration(
        SettingsCenterPageDescriptor Descriptor,
        Type View,
        Func<IServiceProvider, SettingsCenterPageContext, ISettingsCenterPage> Create);

    /// <summary>主視窗的關閉流程：不縮到系統匣，關閉之後也不結束應用程式。</summary>
#pragma warning disable CA1852 // 代理在執行時衍生這個型別，所以不能密封
    public class StayingExit : DispatchProxy
#pragma warning restore CA1852
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.ReturnType == typeof(bool) ? false : null;
    }

    private sealed class SilentAuditPresenter : IAnnouncer, IOverlayPresenter
    {
        public void Announce(string text)
        {
        }

        public void Show(OverlayViewModel overlay)
        {
        }
    }
}
