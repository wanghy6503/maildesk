using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Reading;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>清單中的一個項目（寄件者或網域）與移除它的命令。</summary>
/// <param name="Value">寄件者位址或網域。</param>
/// <param name="RemoveName">移除按鈕的輔助名稱，例如「移除 news@example.com」。</param>
/// <param name="Remove">移除這個項目。</param>
public sealed record SettingsListEntry(string Value, string RemoveName, IRelayCommand Remove)
{
    public override string ToString() => Value;
}

/// <summary>
/// 設定中心「閱讀與中文顯示」的「閱讀」頁：自動標為已讀的延遲、一律顯示遠端內容的寄件者與不再詢問的連結網域（檢視與移除）。
/// 兩份清單由閱讀區加入，這裡只能移除；在閱讀區加入時立即出現在開著的頁面上。
/// </summary>
public sealed class ReadingPage : SettingsPage
{
    public const string PageId = "reading";

    public const string AutoMarkReadItem = "autoMarkRead";
    public const string RemoteContentItem = "remoteContent";
    public const string TrustedLinksItem = "trustedLinks";

    private readonly AutoMarkRead? _autoMarkRead;
    private readonly IRemoteContentAllowListEntries? _remoteContent;
    private readonly TrustedLinkDomains _links;
    private IReadOnlyList<SettingsListEntry> _allowedSenders = [];
    private IReadOnlyList<SettingsListEntry> _trustedDomains = [];

    /// <param name="autoMarkRead">主視窗閱讀區的自動標已讀（延遲的擁有者）；以範例資料啟動時沒有，項目顯示為停用並說明。</param>
    /// <param name="remoteContent">遠端內容的放行清單；沒有時（不是保存在設定檔的實作）清單顯示為停用。</param>
    /// <param name="links">不再詢問的連結網域。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public ReadingPage(
        AutoMarkRead? autoMarkRead,
        IRemoteContentAllowListEntries? remoteContent,
        TrustedLinkDomains links,
        SynchronizationContext? ui = null,
        Action<Exception>? reportFailure = null)
        : base(ui, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(links);
        _autoMarkRead = autoMarkRead;
        _remoteContent = remoteContent;
        _links = links;
        AutoMarkReadChoices = [.. AutoMarkRead.Choices.Select(delay => new SettingsOption<AutoMarkReadDelay>(delay, AutoMarkRead.ChoiceName(delay)))];
        if (_remoteContent is not null)
        {
            _remoteContent.Changed += OnListChanged;
        }

        _links.Changed += OnListChanged;
        RefreshLists();
    }

    /// <summary>分類「閱讀與中文顯示」、順序 100。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.ReadingAndChineseDisplay,
        100,
        () => SettingsStrings.Get("Reading.Page"),
        () =>
        [
            Entry(AutoMarkReadItem, "Reading.AutoMarkRead"),
            Entry(RemoteContentItem, "Reading.RemoteContent"),
            Entry(TrustedLinksItem, "Reading.TrustedLinks"),
        ]);

    public override string Id => PageId;

    public IReadOnlyList<SettingsOption<AutoMarkReadDelay>> AutoMarkReadChoices { get; }

    /// <summary>自動標為已讀可以設定（以範例資料啟動時不行）。</summary>
    public bool AutoMarkReadAvailable => _autoMarkRead is not null;

    /// <summary>不能設定時的說明；可以設定時為 <see langword="null"/>。</summary>
    public string? AutoMarkReadNote => _autoMarkRead is null ? SampleDataUnavailableText : null;

    /// <summary>自動標為已讀的延遲；不能設定時為 <see langword="null"/>。</summary>
    public SettingsOption<AutoMarkReadDelay>? SelectedAutoMarkRead
    {
        get => _autoMarkRead is { } owner ? AutoMarkReadChoices.First(option => option.Value == owner.Setting) : null;
        set
        {
            if (value is not null && _autoMarkRead is { } owner)
            {
                Run(() => owner.Setting = value.Value);
                OnPropertyChanged(nameof(SelectedAutoMarkRead));
            }
        }
    }

    /// <summary>遠端內容的放行清單可以檢視與移除。</summary>
    public bool RemoteContentAvailable => _remoteContent is not null;

    /// <summary>一律顯示遠端內容的寄件者。</summary>
    public IReadOnlyList<SettingsListEntry> AllowedSenders
    {
        get => _allowedSenders;
        private set => SetProperty(ref _allowedSenders, value);
    }

    /// <summary>有一律顯示遠端內容的寄件者。</summary>
    public bool HasAllowedSenders => _allowedSenders.Count > 0;

    /// <summary>清單是空的時的說明；有項目時為 <see langword="null"/>。</summary>
    public string? AllowedSendersEmptyText => _allowedSenders.Count == 0 ? SettingsStrings.Get("Reading.RemoteContent.Empty") : null;

    /// <summary>不再詢問的連結網域。</summary>
    public IReadOnlyList<SettingsListEntry> TrustedDomains
    {
        get => _trustedDomains;
        private set => SetProperty(ref _trustedDomains, value);
    }

    /// <summary>有不再詢問的網域。</summary>
    public bool HasTrustedDomains => _trustedDomains.Count > 0;

    /// <summary>清單是空的時的說明；有項目時為 <see langword="null"/>。</summary>
    public string? TrustedDomainsEmptyText => _trustedDomains.Count == 0 ? SettingsStrings.Get("Reading.TrustedLinks.Empty") : null;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            if (_remoteContent is not null)
            {
                _remoteContent.Changed -= OnListChanged;
            }

            _links.Changed -= OnListChanged;
        }

        base.Dispose(disposing);
    }

    protected override void RefreshAll()
    {
        RefreshLists();
        base.RefreshAll();
    }

    private void OnListChanged(object? sender, EventArgs e) => OnOwnerChanged();

    private void RefreshLists()
    {
        AllowedSenders = _remoteContent is { } remote
            ? [.. remote.AllowedSenders.Select(sender => Item(sender, () => remote.Remove(sender)))]
            : [];
        TrustedDomains = [.. _links.Domains.Select(domain => Item(domain, () => _links.Remove(domain)))];
        OnPropertyChanged(nameof(HasAllowedSenders));
        OnPropertyChanged(nameof(AllowedSendersEmptyText));
        OnPropertyChanged(nameof(HasTrustedDomains));
        OnPropertyChanged(nameof(TrustedDomainsEmptyText));
    }

    private SettingsListEntry Item(string value, Func<bool> remove) =>
        new(value, SettingsStrings.Format("Reading.Remove", value), new RelayCommand(() =>
        {
            Run(() => remove());
            RefreshLists();
        }));
}
