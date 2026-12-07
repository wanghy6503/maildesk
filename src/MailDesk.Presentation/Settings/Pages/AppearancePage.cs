using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>
/// 設定中心「外觀與版面」的「外觀」頁：主題、強調色、密度、字級、閱讀窗格的位置、資料夾窗格與快速動作。
/// 外觀與版面經由與飛出視窗、命令、檢視選項選單相同的擁有者讀寫，任何一處的變更立即反映在這裡。
/// </summary>
public sealed class AppearancePage : SettingsPage
{
    public const string PageId = "appearance";

    public const string ThemeItem = "theme";
    public const string AccentColorItem = "accentColor";
    public const string DensityItem = "density";
    public const string TextSizeItem = "textSize";
    public const string ReadingPaneItem = "readingPane";
    public const string FolderPaneItem = "folderPane";
    public const string QuickActionsItem = "quickActions";

    private readonly AppearanceController _appearance;
    private readonly ShellViewModel _shell;
    private readonly QuickActionsViewModel? _quickActions;
    private bool _updatingSlots;

    /// <param name="appearance">外觀偏好的擁有者。</param>
    /// <param name="shell">版面偏好（閱讀窗格的位置、資料夾窗格）的擁有者。</param>
    /// <param name="quickActions">快速動作的擁有者；以範例資料啟動時沒有，項目顯示為停用並說明。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public AppearancePage(
        AppearanceController appearance,
        ShellViewModel shell,
        QuickActionsViewModel? quickActions,
        SynchronizationContext? ui = null,
        Action<Exception>? reportFailure = null)
        : base(ui, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(appearance);
        ArgumentNullException.ThrowIfNull(shell);
        _appearance = appearance;
        _shell = shell;
        _quickActions = quickActions;
        QuickActionSlots =
        [
            .. Enumerable.Range(1, QuickActionPreferences.Limit).Select(slot => new QuickActionSlot(this, slot)),
        ];
        _appearance.PropertyChanged += OnAppearanceChanged;
        _shell.PropertyChanged += OnShellChanged;
        if (_quickActions is not null)
        {
            _quickActions.Changed += OnQuickActionsChanged;
        }

        RefreshSlots();
    }

    /// <summary>分類「外觀與版面」、順序 100。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.AppearanceAndLayout,
        100,
        () => SettingsStrings.Get("Appearance.Page"),
        () =>
        [
            Entry(ThemeItem, "Appearance.Theme"),
            Entry(AccentColorItem, "Appearance.Accent"),
            Entry(DensityItem, "Appearance.Density"),
            Entry(TextSizeItem, "Appearance.TextSize"),
            Entry(ReadingPaneItem, "Appearance.ReadingPane"),
            Entry(FolderPaneItem, "Appearance.FolderPane"),
            Entry(QuickActionsItem, "Appearance.QuickActions"),
        ]);

    public override string Id => PageId;

    public IReadOnlyList<SettingsOption<ThemePreference>> Themes { get; } =
    [
        new(ThemePreference.System, SettingsStrings.Get("Appearance.Theme.System")),
        new(ThemePreference.Light, SettingsStrings.Get("Appearance.Theme.Light")),
        new(ThemePreference.Dark, SettingsStrings.Get("Appearance.Theme.Dark")),
    ];

    public SettingsOption<ThemePreference> SelectedTheme
    {
        get => Themes.First(option => option.Value == _appearance.Theme);
        set
        {
            if (value is not null && (value.Value != _appearance.Theme || _appearance.ThemeOverride is not null))
            {
                Run(() => _appearance.SetTheme(value.Value));
            }
        }
    }

    /// <summary>這次以啟動參數指定了外觀時的說明（選擇主題之後就不再套用參數）；沒有時為 <see langword="null"/>。</summary>
    public string? ThemeOverrideNote => _appearance.ThemeOverride is null ? null : SettingsStrings.Get("Appearance.Theme.Override");

    public IReadOnlyList<SettingsOption<AccentColorSource>> Accents { get; } =
    [
        new(AccentColorSource.MailDeskBlue, SettingsStrings.Get("Appearance.Accent.MailDeskBlue")),
        new(AccentColorSource.System, SettingsStrings.Get("Appearance.Accent.System")),
    ];

    public SettingsOption<AccentColorSource> SelectedAccent
    {
        get => Accents.First(option => option.Value == _appearance.AccentColor);
        set
        {
            if (value is not null)
            {
                Run(() => _appearance.SetAccentColor(value.Value));
            }
        }
    }

    public IReadOnlyList<SettingsOption<Density>> Densities { get; } =
    [
        new(Density.Standard, SettingsStrings.Get("Appearance.Density.Standard")),
        new(Density.Compact, SettingsStrings.Get("Appearance.Density.Compact")),
    ];

    public SettingsOption<Density> SelectedDensity
    {
        get => Densities.First(option => option.Value == _appearance.Density);
        set
        {
            if (value is not null)
            {
                Run(() => _appearance.SetDensity(value.Value));
            }
        }
    }

    public IReadOnlyList<SettingsOption<TextSize>> TextSizes { get; } =
    [
        new(TextSize.Small, SettingsStrings.Get("Appearance.TextSize.Small")),
        new(TextSize.Standard, SettingsStrings.Get("Appearance.TextSize.Standard")),
        new(TextSize.Large, SettingsStrings.Get("Appearance.TextSize.Large")),
        new(TextSize.ExtraLarge, SettingsStrings.Get("Appearance.TextSize.ExtraLarge")),
        new(TextSize.Largest, SettingsStrings.Get("Appearance.TextSize.Largest")),
    ];

    public SettingsOption<TextSize> SelectedTextSize
    {
        get => TextSizes.First(option => option.Value == _appearance.TextSize);
        set
        {
            if (value is not null)
            {
                Run(() => _appearance.SetTextSize(value.Value));
            }
        }
    }

    public IReadOnlyList<SettingsOption<ReadingPanePosition>> ReadingPanes { get; } =
    [
        new(ReadingPanePosition.Right, SettingsStrings.Get("Appearance.ReadingPane.Right")),
        new(ReadingPanePosition.Bottom, SettingsStrings.Get("Appearance.ReadingPane.Bottom")),
        new(ReadingPanePosition.Off, SettingsStrings.Get("Appearance.ReadingPane.Off")),
    ];

    public SettingsOption<ReadingPanePosition> SelectedReadingPane
    {
        get => ReadingPanes.First(option => option.Value == _shell.ReadingPanePosition);
        set
        {
            if (value is not null)
            {
                Run(() => _shell.ReadingPanePosition = value.Value);
            }
        }
    }

    /// <summary>資料夾窗格展開（依視窗寬度的自動收合不改變它）。</summary>
    public bool IsFolderPaneExpanded
    {
        get => _shell.IsFolderPaneExpanded;
        set => Run(() => _shell.IsFolderPaneExpanded = value);
    }

    /// <summary>快速動作可以設定（以範例資料啟動時不行）。</summary>
    public bool QuickActionsAvailable => _quickActions is not null;

    /// <summary>快速動作不能設定時的說明；可以設定時為 <see langword="null"/>。</summary>
    public string? QuickActionsNote => _quickActions is null ? SampleDataUnavailableText : null;

    /// <summary>四個位置；依序就是按鈕的順序，「不顯示」的位置不佔按鈕。</summary>
    public IReadOnlyList<QuickActionSlot> QuickActionSlots { get; }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _appearance.PropertyChanged -= OnAppearanceChanged;
            _shell.PropertyChanged -= OnShellChanged;
            if (_quickActions is not null)
            {
                _quickActions.Changed -= OnQuickActionsChanged;
            }
        }

        base.Dispose(disposing);
    }

    protected override void RefreshAll()
    {
        base.RefreshAll();
        RefreshSlots();
    }

    private void OnAppearanceChanged(object? sender, PropertyChangedEventArgs e) => OnOwnerChanged();

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(ShellViewModel.ReadingPanePosition) or nameof(ShellViewModel.IsFolderPaneExpanded))
        {
            OnOwnerChanged();
        }
    }

    private void OnQuickActionsChanged(object? sender, EventArgs e) => OnOwnerChanged();

    private void RefreshSlots()
    {
        IReadOnlyList<QuickAction> chosen = _quickActions?.Chosen ?? [];
        _updatingSlots = true;
        try
        {
            foreach (QuickActionSlot slot in QuickActionSlots)
            {
                slot.Show(slot.Number <= chosen.Count ? chosen[slot.Number - 1] : null);
            }
        }
        finally
        {
            _updatingSlots = false;
        }
    }

    private void ChooseQuickActions()
    {
        if (_updatingSlots || _quickActions is not { } quickActions)
        {
            return;
        }

        // 重複的動作只留第一個；擁有者通知改變之後重新顯示實際生效的選擇
        Run(() => quickActions.Choose([.. QuickActionSlots.Select(slot => slot.Selected.Value).OfType<QuickAction>()]));
        RefreshSlots();
    }

    /// <summary>快速動作的一個位置：選項是「不顯示」加上所有動作。</summary>
    public sealed class QuickActionSlot : ObservableObject
    {
        private readonly AppearancePage _page;
        private SettingsOption<QuickAction?> _selected;

        internal QuickActionSlot(AppearancePage page, int number)
        {
            _page = page;
            Number = number;
            Options =
            [
                new(null, QuickActionsViewModel.NoChoiceName),
                .. QuickActionsViewModel.Choices.Select(action => new SettingsOption<QuickAction?>(action, QuickActionsViewModel.ChoiceName(action))),
            ];
            _selected = Options[0];
        }

        /// <summary>第幾個位置，從 1 開始。</summary>
        public int Number { get; }

        /// <summary>輔助名稱，例如「快速動作 1」。</summary>
        public string Name => QuickActionsViewModel.SlotName(Number);

        /// <summary>自動化識別碼（與之前的設定飛出視窗相同）。</summary>
        public string AutomationId => "MailDesk.Settings.QuickAction" + Number.ToString(System.Globalization.CultureInfo.InvariantCulture);

        public IReadOnlyList<SettingsOption<QuickAction?>> Options { get; }

        public SettingsOption<QuickAction?> Selected
        {
            get => _selected;
            set
            {
                if (value is not null && SetProperty(ref _selected, value))
                {
                    _page.ChooseQuickActions();
                }
            }
        }

        internal void Show(QuickAction? action)
        {
            _selected = Options.First(option => option.Value == action);
            OnPropertyChanged(nameof(Selected));
        }
    }
}
