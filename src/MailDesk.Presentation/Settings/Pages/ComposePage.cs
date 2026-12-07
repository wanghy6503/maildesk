using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Management;
using MailDesk.Presentation.Sending;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>
/// 設定中心「撰寫與寄送」的頁面：回覆在新視窗、撰寫格式、預設寄件身分、拼字檢查、送出前倒數，
/// 以及開啟寄件身分、簽名與範本的管理視窗（內容多、需要編輯器，維持獨立視窗）。
/// </summary>
/// <remarks>撰寫與寄送的偏好經由 <see cref="ComposePreferences"/> 與 <see cref="SendingPreferences"/> 的讀寫方法保存；撰寫與寄送每次需要時讀取。</remarks>
public sealed class ComposePage : SettingsPage
{
    public const string PageId = "compose";

    public const string ReplyInNewWindowItem = "replyInNewWindow";
    public const string FormatItem = "format";
    public const string DefaultIdentityItem = "defaultIdentity";
    public const string SpellcheckItem = "spellcheck";
    public const string UndoSendItem = "undoSend";
    public const string ManagementItem = "identities";

    private readonly ISettingsStore _settings;
    private readonly IIdentityDirectory? _identities;
    private readonly IComposeManagementLauncher? _management;
    private readonly CancellationToken _lifetime;
    private IReadOnlyList<SettingsOption<long?>> _identityChoices;

    /// <param name="settings">設定檔；撰寫與寄送的區段只經由它們的讀寫方法存取。</param>
    /// <param name="identities">寄件身分的清單；以範例資料啟動時沒有，預設寄件身分顯示為停用並說明。</param>
    /// <param name="management">寄件身分、簽名與範本的管理視窗；以範例資料啟動時沒有。</param>
    /// <param name="context">設定中心的環境（關閉時取消讀取）。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public ComposePage(
        ISettingsStore settings,
        IIdentityDirectory? identities,
        IComposeManagementLauncher? management,
        SettingsCenterPageContext context,
        Action<Exception>? reportFailure = null)
        : base(null, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);
        _settings = settings;
        _identities = identities;
        _management = management;
        _lifetime = context.Lifetime;
        _identityChoices = [NoIdentity];
        ManageIdentitiesCommand = new RelayCommand(() => Manage(ComposeManagementPage.Identities), () => _management is not null);
        ManageSignaturesCommand = new RelayCommand(() => Manage(ComposeManagementPage.Signatures), () => _management is not null);
        ManageTemplatesCommand = new RelayCommand(() => Manage(ComposeManagementPage.Templates), () => _management is not null);
    }

    /// <summary>分類「撰寫與寄送」、順序 100。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.ComposeAndSending,
        100,
        () => SettingsStrings.Get("Compose.Page"),
        () =>
        [
            Entry(ReplyInNewWindowItem, "Compose.ReplyInNewWindow"),
            Entry(FormatItem, "Compose.Format"),
            Entry(DefaultIdentityItem, "Compose.DefaultIdentity"),
            Entry(SpellcheckItem, "Compose.Spellcheck"),
            Entry(UndoSendItem, "Compose.UndoSend"),
            Entry(ManagementItem, "Compose.Management"),
        ]);

    public override string Id => PageId;

    private static SettingsOption<long?> NoIdentity => new(null, SettingsStrings.Get("Compose.DefaultIdentity.None"));

    private ComposePreferences Current => ComposePreferences.Read(_settings);

    /// <summary>回覆與轉寄開在獨立視窗。</summary>
    public bool ReplyInNewWindow
    {
        get => Current.ReplyInNewWindow;
        set => Save(Current with { ReplyInNewWindow = value });
    }

    public IReadOnlyList<SettingsOption<DraftFormat>> Formats { get; } =
    [
        new(DraftFormat.Html, SettingsStrings.Get("Compose.Format.Html")),
        new(DraftFormat.Plain, SettingsStrings.Get("Compose.Format.Plain")),
    ];

    /// <summary>新草稿的格式。</summary>
    public SettingsOption<DraftFormat> SelectedFormat
    {
        get => Formats.FirstOrDefault(option => option.Value == Current.Format) ?? Formats[0];
        set
        {
            if (value is not null)
            {
                Save(Current with { Format = value.Value });
            }
        }
    }

    /// <summary>預設寄件身分的選項：「不指定」加上所有啟用中帳號的寄件身分（讀取之後才有）。</summary>
    public IReadOnlyList<SettingsOption<long?>> IdentityChoices
    {
        get => _identityChoices;
        private set => SetProperty(ref _identityChoices, value);
    }

    /// <summary>預設寄件身分；保存的身分已不存在時顯示「不指定」。</summary>
    public SettingsOption<long?> SelectedIdentity
    {
        get => _identityChoices.FirstOrDefault(option => option.Value == Current.DefaultIdentity) ?? _identityChoices[0];
        set
        {
            if (value is not null)
            {
                Save(Current with { DefaultIdentity = value.Value });
            }
        }
    }

    /// <summary>預設寄件身分可以設定（以範例資料啟動時不行）。</summary>
    public bool IdentitiesAvailable => _identities is not null;

    /// <summary>寄件身分、簽名與範本可以管理（以範例資料啟動時不行）。</summary>
    public bool ManagementAvailable => _management is not null;

    /// <summary>以範例資料啟動時的說明；其他時候為 <see langword="null"/>。</summary>
    public string? SampleDataNote => _identities is null || _management is null ? SampleDataUnavailableText : null;

    /// <summary>編輯器的拼字檢查（之後開啟的撰寫檢視才套用）。</summary>
    public bool Spellcheck
    {
        get => Current.Spellcheck;
        set => Save(Current with { Spellcheck = value });
    }

    public IReadOnlyList<SettingsOption<int>> UndoChoices { get; } =
    [
        .. SendingPreferences.UndoChoices.Select(seconds => new SettingsOption<int>(
            seconds,
            seconds == 0 ? SettingsStrings.Get("Compose.UndoSend.Off") : SettingsStrings.Format("Compose.UndoSend.Seconds", seconds.ToString(CultureInfo.CurrentCulture)))),
    ];

    /// <summary>送出前倒數的秒數。</summary>
    public SettingsOption<int> SelectedUndo
    {
        get => UndoChoices.First(option => option.Value == SendingPreferences.Read(_settings).EffectiveUndoSeconds);
        set
        {
            if (value is not null)
            {
                Run(() => SendingPreferences.WriteUndoSeconds(_settings, value.Value));
                OnPropertyChanged(nameof(SelectedUndo));
            }
        }
    }

    public IRelayCommand ManageIdentitiesCommand { get; }

    public IRelayCommand ManageSignaturesCommand { get; }

    public IRelayCommand ManageTemplatesCommand { get; }

    /// <summary>讀取寄件身分的清單（預設寄件身分的選項）。</summary>
    public override Task LoadAsync() => RunAsync(async () =>
    {
        if (_identities is null)
        {
            return;
        }

        IReadOnlyList<SendingIdentity> identities = await _identities.ListAsync(_lifetime);
        if (IsDisposed)
        {
            return;
        }

        IdentityChoices =
        [
            NoIdentity,
            .. identities.Select(identity => new SettingsOption<long?>(
                identity.Id.Value,
                identity.DisplayName.Length > 0 ? SettingsStrings.Format("Compose.DefaultIdentity.Option", identity.DisplayName, identity.Address) : identity.Address)),
        ];
        OnPropertyChanged(nameof(SelectedIdentity));
    });

    private void Save(ComposePreferences next)
    {
        Run(() => ComposePreferences.Save(_settings, next));
        RefreshAll();
    }

    private void Manage(ComposeManagementPage page)
    {
        Message = null;
        _management?.Open(page);
    }
}
