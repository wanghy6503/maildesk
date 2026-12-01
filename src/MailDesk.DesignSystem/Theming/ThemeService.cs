using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using MailDesk.DesignSystem.Tokens;
using Microsoft.Win32;
using Wpf.Ui;
using Wpf.Ui.Appearance;
using Wpf.Ui.Controls;

namespace MailDesk.DesignSystem.Theming;

/// <summary>
/// 依外觀設定與系統目前的狀態，在執行期切換設計系統的資源字典。
/// 應用程式只合併 <see cref="EntryDictionaryUri"/> 一個字典；這個服務替換其中隨主題、強調色、密度與字級倍率改變的部分，
/// 所有以 <c>DynamicResource</c> 參考 <c>Md.*</c> 的介面因此即時更新，不需要重建視窗。
/// 系統切換淺深色、對比主題、系統色或強調色時自動重新套用。必須在介面執行緒上建立與呼叫。
/// </summary>
public sealed class ThemeService : IDisposable
{
    public const string EntryDictionaryUri = "pack://application:,,,/MailDesk.DesignSystem;component/Themes/MailDesk.xaml";

    private const string ComponentRoot = "pack://application:,,,/MailDesk.DesignSystem;component/";
    private const int SettingChangeMessage = 0x001A;
    private const int SystemColorChangeMessage = 0x0015;
    private const int ThemeChangedMessage = 0x031A;
    private const int ColorizationChangedMessage = 0x0320;

    private readonly DesignTokens _tokens = DesignTokens.Default;
    private readonly Application _application;
    private readonly ResourceDictionary _entry;
    private readonly int _colorsSlot;
    private readonly int _densitySlot;
    private readonly int _runtimeSlot;
    private readonly int _bridgeSlot;
    private readonly List<Window> _windows = [];
    private readonly HwndSource _listener;
    private readonly DispatcherTimer _systemChangeDelay;
    private SystemState? _appliedState;
    private KeyValuePair<string, string>[] _cssVariables = [];

    /// <summary>找到應用程式已合併的入口字典，並以預設的外觀設定套用一次。</summary>
    /// <exception cref="InvalidOperationException">應用程式沒有合併入口字典。</exception>
    public ThemeService(Application application)
    {
        ArgumentNullException.ThrowIfNull(application);
        _application = application;
        _entry = application.Resources.MergedDictionaries.FirstOrDefault(dictionary =>
                dictionary.Source?.OriginalString.EndsWith("MailDesk.DesignSystem;component/Themes/MailDesk.xaml", StringComparison.OrdinalIgnoreCase) == true)
            ?? throw new InvalidOperationException($"The application resources must merge {EntryDictionaryUri}.");
        _colorsSlot = Slot("Themes/Generated/Colors.");
        _densitySlot = Slot("Themes/Generated/Density.");
        _runtimeSlot = Slot("Themes/RuntimeValues.xaml");
        _bridgeSlot = Slot("Themes/WpfUiBridge.xaml");

        // WPF-UI 只在應用程式最上層合併了它自己的字典時才操作應用程式的資源，否則改用一份與畫面無關的私有字典，
        // 主題管理員替換主題字典時就不會有任何效果。WPF-UI 的字典在入口字典之內，因此明確指定應用程式的資源。
        UiApplication.Current.Resources = application.Resources;

        // 系統設定的變更以廣播送給所有頂層視窗；隱藏的頂層視窗也收得到，不必依附應用程式的任何視窗
        _listener = new HwndSource(new HwndSourceParameters("MailDesk theme listener") { WindowStyle = 0, Width = 0, Height = 0 });
        _listener.AddHook(OnSystemMessage);

        // 一次系統切換會連續送出多個訊息，WPF 自己的系統色快取也在同一批訊息中才更新，因此等訊息停止後再讀取狀態
        _systemChangeDelay = new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background, OnSystemChangeSettled, application.Dispatcher);
        _systemChangeDelay.Stop();

        ApplyCore();
    }

    /// <summary>外觀設定或系統狀態改變而重新套用之後觸發。</summary>
    public event EventHandler? Changed;

    public AppearanceSettings Settings { get; private set; } = AppearanceSettings.Default;

    /// <summary>實際生效的主題。</summary>
    public ThemeVariant Variant { get; private set; }

    /// <summary>每個色彩 token 目前的實際值，包含調整後的系統強調色與高對比的系統色。</summary>
    public IReadOnlyDictionary<string, Color> Colors { get; private set; } = new Dictionary<string, Color>();

    /// <summary>目前所有 token 的 CSS 變數，名稱到值，值已包含強調色、系統色、字級倍率與密度。</summary>
    public IReadOnlyDictionary<string, string> CssVariables { get; private set; } = new Dictionary<string, string>();

    public void Apply(AppearanceSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Settings = settings;
        ApplyCore();
    }

    /// <summary>
    /// 讓視窗的背景跟隨主題：一般主題使用 Mica，高對比時不使用 Mica 而改用視窗底色。
    /// 視窗關閉後自動解除。
    /// </summary>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        _windows.Add(window);
        window.Closed += (_, _) => _windows.Remove(window);
        if (new WindowInteropHelper(window).Handle == 0)
        {
            window.SourceInitialized += (_, _) => UpdateBackdrop(window);
        }
        else
        {
            UpdateBackdrop(window);
        }
    }

    /// <summary>以目前的 CSS 變數組成一個規則區塊，交給受信任的網頁內容套用。</summary>
    public string ToCss(string selector = ":root") => Theming.CssVariables.ToRule(selector, _cssVariables);

    public void Dispose()
    {
        _systemChangeDelay.Stop();
        _listener.RemoveHook(OnSystemMessage);
        _listener.Dispose();
    }

    private int Slot(string marker)
    {
        for (int i = 0; i < _entry.MergedDictionaries.Count; i++)
        {
            if (_entry.MergedDictionaries[i].Source?.OriginalString.Contains(marker, StringComparison.OrdinalIgnoreCase) == true)
            {
                return i;
            }
        }

        throw new InvalidOperationException($"The entry dictionary does not contain a dictionary matching '{marker}'.");
    }

    private void ApplyCore()
    {
        SystemState state = SystemState.Read();
        ThemeVariant variant = state.HighContrast ? ThemeVariant.HighContrast : Settings.Theme switch
        {
            ThemePreference.Light => ThemeVariant.Light,
            ThemePreference.Dark => ThemeVariant.Dark,
            ThemePreference.HighContrast => ThemeVariant.HighContrast,
            _ => state.AppsUseDarkTheme ? ThemeVariant.Dark : ThemeVariant.Light,
        };

        Dictionary<string, Color> colors = TokenColors.ForTheme(_tokens, variant);
        IReadOnlyDictionary<string, Color> accent = Settings.Accent == AccentSource.System && variant != ThemeVariant.HighContrast
            ? AccentAdjuster.Adjust(state.Accent, variant, _tokens)
            : new Dictionary<string, Color>();
        foreach ((string name, Color value) in accent)
        {
            colors[name] = value;
        }

        double fontScale = _tokens.FontScale(Settings.FontScale.ToString());
        string density = Settings.Density.ToString();

        // WPF-UI 的強調色不由它自己更新：它會把強調色直接寫進應用程式最上層的資源，蓋過橋接字典
        ApplicationThemeManager.Apply(ToWpfUi(variant), Backdrop(variant), updateAccent: false);
        _entry.MergedDictionaries[_colorsSlot] = Component($"Themes/Generated/Colors.{variant}.xaml");
        _entry.MergedDictionaries[_densitySlot] = Component($"Themes/Generated/Density.{density}.xaml");
        _entry.MergedDictionaries[_runtimeSlot] = RuntimeTokenValues.Create(_tokens, accent, fontScale, state.Animations);
        _entry.MergedDictionaries[_bridgeSlot] = WpfUiBridge.Create(colors);

        // 以 Source 載入的字典，其子字典集合的變更通知綁在載入時的內部副本上，替換上面這些子字典不會通知應用程式。
        // 把入口字典在應用程式資源中原地放回一次，所有以 DynamicResource 參考的介面才會重新查詢。
        // 因此應用程式的 Resources 本身不能以 Source 載入。
        Collection<ResourceDictionary> applicationDictionaries = _application.Resources.MergedDictionaries;
        applicationDictionaries[applicationDictionaries.IndexOf(_entry)] = _entry;

        _appliedState = state;
        Variant = variant;
        Colors = colors;
        _cssVariables = [.. Theming.CssVariables.ForColors(_tokens, colors), .. Theming.CssVariables.ForMetrics(_tokens, fontScale, density, state.Animations)];
        CssVariables = _cssVariables.ToDictionary();

        foreach (Window window in _windows)
        {
            UpdateBackdrop(window);
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void UpdateBackdrop(Window window)
    {
        WindowBackdropType backdrop = Backdrop(Variant);
        if (window is FluentWindow fluentWindow)
        {
            fluentWindow.WindowBackdropType = backdrop;
        }

        if (new WindowInteropHelper(window).Handle == 0)
        {
            return;
        }

        // 從高對比回到一般主題時，先移除高對比時設定的底色，Mica 才看得見
        if (backdrop != WindowBackdropType.None)
        {
            window.ClearValue(System.Windows.Controls.Control.BackgroundProperty);
        }

        WindowBackgroundManager.UpdateBackground(window, ToWpfUi(Variant), backdrop);
        if (backdrop == WindowBackdropType.None)
        {
            window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, "Md.Brush.Surface.Window");
        }
    }

    private nint OnSystemMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message is SettingChangeMessage or SystemColorChangeMessage or ThemeChangedMessage or ColorizationChangedMessage)
        {
            _systemChangeDelay.Stop();
            _systemChangeDelay.Start();
        }

        return 0;
    }

    private void OnSystemChangeSettled(object? sender, EventArgs e)
    {
        _systemChangeDelay.Stop();
        if (SystemState.Read() != _appliedState)
        {
            ApplyCore();
        }
    }

    private static ResourceDictionary Component(string path) => new() { Source = new Uri(ComponentRoot + path, UriKind.Absolute) };

    private static ApplicationTheme ToWpfUi(ThemeVariant variant) => variant switch
    {
        ThemeVariant.Dark => ApplicationTheme.Dark,
        ThemeVariant.HighContrast => ApplicationTheme.HighContrast,
        _ => ApplicationTheme.Light,
    };

    private static WindowBackdropType Backdrop(ThemeVariant variant) =>
        variant == ThemeVariant.HighContrast ? WindowBackdropType.None : WindowBackdropType.Mica;

    /// <summary>決定主題、色值與動態時間的系統狀態。系統色只在對比主題中使用，但一律記錄以便偵測變更。</summary>
    private sealed record SystemState(bool HighContrast, bool AppsUseDarkTheme, Color Accent, string SystemColorValues, bool Animations)
    {
        public static SystemState Read()
        {
            using RegistryKey? personalize = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            bool dark = personalize?.GetValue("AppsUseLightTheme") is int useLight && useLight == 0;
            string systemColors = string.Join(',', TokenColors.SystemColorMembers.Keys.Select(name => TokenColors.HighContrast(name)));
            return new SystemState(SystemParameters.HighContrast, dark, ApplicationAccentColorManager.GetColorizationColor(), systemColors, SystemParameters.ClientAreaAnimation);
        }
    }
}
