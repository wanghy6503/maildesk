using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Presentation.Ai;
using MailDesk.Presentation.Ai.Access;
using MailDesk.Presentation.Ai.Custom;
using MailDesk.Presentation.Ai.Triage;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>開啟 AI 管理視窗某一個分頁的連結。</summary>
/// <param name="PageId">分頁識別碼（<see cref="AiSettingsPageIds"/>）。</param>
/// <param name="Title">分頁的標題，也是按鈕的文字。</param>
/// <param name="Open">開啟 AI 管理視窗並切到這個分頁。</param>
public sealed record AiPageLink(string PageId, string Title, IRelayCommand Open)
{
    public string AutomationId => "MailDesk.Settings.Ai.Open." + PageId;

    public override string ToString() => Title;
}

/// <summary>
/// 設定中心「AI」頁：AI 的狀態摘要（是否已設定、預設模型、今天與本月的用量）與 AI 管理視窗各分頁的連結；
/// 設定本身都在 AI 管理視窗，這裡不重複放控制項。以範例資料啟動時沒有 AI 設定，項目顯示為停用並說明。
/// </summary>
public sealed class AiPage : SettingsPage
{
    public const string PageId = "ai";

    public const string StatusItem = "status";
    public const string ManagementItem = "management";

    private readonly IAiSettingsService? _settings;
    private readonly IAiGateway? _gateway;
    private readonly IAiSettingsLauncher? _launcher;
    private readonly CancellationToken _lifetime;
    private string? _usageText;

    /// <param name="settings">AI 的設定；以範例資料啟動時沒有。</param>
    /// <param name="gateway">用量的來源；以範例資料啟動時沒有。</param>
    /// <param name="launcher">AI 管理視窗；以範例資料啟動時沒有。</param>
    /// <param name="ui">介面執行緒的同步內容（設定的改變可能在其他執行緒上通知）。</param>
    /// <param name="context">設定中心的環境（關閉時取消讀取）。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public AiPage(
        IAiSettingsService? settings,
        IAiGateway? gateway,
        IAiSettingsLauncher? launcher,
        SynchronizationContext? ui,
        SettingsCenterPageContext context,
        Action<Exception>? reportFailure = null)
        : base(ui, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(context);
        _settings = settings;
        _gateway = gateway;
        _launcher = launcher;
        _lifetime = context.Lifetime;
        Links = launcher is null
            ? []
            :
            [
                Link(AiSettingsPageIds.Providers, AiStrings.Get("Page.Providers")),
                Link(AiSettingsPageIds.Features, AiStrings.Get("Page.Features")),
                Link(AiSettingsPageIds.CustomActions, AiCustomActionStrings.Get("Page.Title")),
                Link(AiSettingsPageIds.SmartTriage, SmartTriageStrings.Get("Page.Title")),
                Link(AiSettingsPageIds.DataSharing, AiStrings.Get("Page.DataSharing")),
                Link(AiSettingsPageIds.MailboxAccess, AiAccessStrings.Get("Assistant.Title")),
                Link(AiSettingsPageIds.Mcp, AiAccessStrings.Get("Mcp.Title")),
                Link(AiSettingsPageIds.Audit, AiAccessStrings.Get("Audit.Title")),
            ];
        if (_settings is not null)
        {
            _settings.Changed += OnSettingsChanged;
        }
    }

    /// <summary>分類「AI」、順序 100。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.Ai,
        100,
        () => SettingsStrings.Get("Ai.Page"),
        () =>
        [
            Entry(StatusItem, "Ai.Status"),
            Entry(ManagementItem, "Ai.Management"),
        ]);

    public override string Id => PageId;

    /// <summary>AI 的設定可以使用（以範例資料啟動時不行）。</summary>
    public bool Available => _settings is not null && _launcher is not null;

    /// <summary>不能使用時的說明；可以使用時為 <see langword="null"/>。</summary>
    public string? Note => Available ? null : SampleDataUnavailableText;

    /// <summary>是否已設定與預設模型。</summary>
    public string StatusText
    {
        get
        {
            if (_settings?.Current is not { } current)
            {
                return SettingsStrings.Get("Ai.Status.Unavailable");
            }

            AiModelProfile? model = current.DefaultModel is { } id ? current.Models.FirstOrDefault(profile => profile.Id == id) : null;
            return model is null
                ? SettingsStrings.Get("Ai.Status.NotConfigured")
                : SettingsStrings.Format("Ai.Status.Configured", model.DisplayName);
        }
    }

    /// <summary>今天與本月的用量；還沒有讀取或無法讀取時為 <see langword="null"/>。</summary>
    public string? UsageText
    {
        get => _usageText;
        private set => SetProperty(ref _usageText, value);
    }

    /// <summary>AI 管理視窗各分頁的連結，依視窗中的順序。</summary>
    public IReadOnlyList<AiPageLink> Links { get; }

    /// <summary>讀取今天與本月的用量。</summary>
    public override Task LoadAsync() => RunAsync(async () =>
    {
        if (_gateway is null)
        {
            return;
        }

        AiUsageOverview usage = await _gateway.GetUsageAsync(_lifetime);
        if (!IsDisposed)
        {
            UsageText = SettingsStrings.Format(
                "Ai.Usage",
                usage.Today.CostUsd.ToString("0.00", CultureInfo.CurrentCulture),
                usage.ThisMonth.CostUsd.ToString("0.00", CultureInfo.CurrentCulture),
                usage.Today.Calls,
                usage.ThisMonth.Calls);
        }
    });

    protected override void Dispose(bool disposing)
    {
        if (disposing && _settings is not null)
        {
            _settings.Changed -= OnSettingsChanged;
        }

        base.Dispose(disposing);
    }

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => OnOwnerChanged(() => OnPropertyChanged(nameof(StatusText)));

    private AiPageLink Link(string page, string title) => new(page, title, new RelayCommand(() => _launcher?.Open(page)));
}
