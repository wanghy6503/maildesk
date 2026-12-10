using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>
/// 設定中心「快捷鍵」頁：範本、單鍵快捷鍵與自訂綁定的編輯（依作用域分組、搜尋命令或按鍵、錄製、清除、恢復預設、全部恢復預設）。
/// 每次變更都經由 <see cref="ShortcutService"/> 檢查衝突：錯誤等級的衝突不保存，在該命令旁說明；
/// 內層作用域遮蔽外層的綁定允許，在被遮蔽的命令旁說明。
/// </summary>
/// <remarks>
/// 錄製：<see cref="ShortcutRow.RecordCommand"/> 讓一列進入錄製（<see cref="RecordingRow"/>），承載的檢視把下一個按鍵交給
/// <see cref="CompleteRecording"/>（Esc 交給 <see cref="CancelRecording"/>）。錄製的按鍵加入這個命令目前的按鍵。
/// </remarks>
public sealed class ShortcutsPage : SettingsPage
{
    public const string PageId = "shortcuts";

    public const string TemplateItem = "template";
    public const string SingleKeyItem = "singleKey";
    public const string CustomBindingsItem = "customBindings";

    private static readonly CommandScope[] ScopeOrder =
    [
        CommandScope.Application,
        CommandScope.Window,
        CommandScope.Navigation,
        CommandScope.List,
        CommandScope.Reading,
        CommandScope.Assistant,
        CommandScope.Compose,
        CommandScope.Calendar,
        CommandScope.CalendarEvents,
    ];

    private readonly ShortcutService _shortcuts;
    private readonly IReadOnlyList<ShortcutRow> _rows;
    private IReadOnlyList<ShortcutGroup> _groups = [];
    private string _searchText = string.Empty;
    private ShortcutRow? _recordingRow;

    /// <param name="shortcuts">快捷鍵設定的擁有者。</param>
    /// <param name="registry">命令的登錄表（標題與作用域）。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    public ShortcutsPage(ShortcutService shortcuts, CommandRegistry registry, Action<Exception>? reportFailure = null)
        : base(null, reportFailure)
    {
        ArgumentNullException.ThrowIfNull(shortcuts);
        ArgumentNullException.ThrowIfNull(registry);
        _shortcuts = shortcuts;
        _rows = [.. registry.All.Select(definition => new ShortcutRow(this, definition))];
        RestoreAllCommand = new RelayCommand(RestoreAll);
        RefreshRows();
    }

    /// <summary>分類「快捷鍵」、順序 100。</summary>
    public static SettingsCenterPageDescriptor Descriptor { get; } = new(
        PageId,
        SettingsCategory.Shortcuts,
        100,
        () => SettingsStrings.Get("Shortcuts.Page"),
        () =>
        [
            Entry(TemplateItem, "Shortcuts.Template"),
            Entry(SingleKeyItem, "Shortcuts.SingleKey"),
            Entry(CustomBindingsItem, "Shortcuts.Custom"),
        ]);

    public override string Id => PageId;

    public IReadOnlyList<SettingsOption<ShortcutTemplate>> Templates { get; } =
    [
        new(ShortcutTemplate.Outlook, SettingsStrings.Get("Shortcuts.Template.Outlook")),
        new(ShortcutTemplate.Gmail, SettingsStrings.Get("Shortcuts.Template.Gmail")),
    ];

    /// <summary>快捷鍵範本；與自訂綁定衝突時不改變並說明。</summary>
    public SettingsOption<ShortcutTemplate> SelectedTemplate
    {
        get => Templates.First(option => option.Value == _shortcuts.Settings.Template);
        set
        {
            if (value is null || value.Value == _shortcuts.Settings.Template)
            {
                return;
            }

            Run(() =>
            {
                if (_shortcuts.SetTemplate(value.Value).FirstOrDefault(conflict => conflict.IsError) is not null)
                {
                    Message = SettingsStrings.Get("Shortcuts.Template.Conflict");
                }
            });
            RefreshRows();
            OnPropertyChanged(nameof(SelectedTemplate));
            OnPropertyChanged(nameof(SingleKeyShortcuts));
        }
    }

    /// <summary>單鍵快捷鍵（沒有明確設定時依範本）。</summary>
    public bool SingleKeyShortcuts
    {
        get => _shortcuts.Settings.SingleKeyShortcutsEnabled;
        set
        {
            if (value != _shortcuts.Settings.SingleKeyShortcutsEnabled)
            {
                Run(() => _shortcuts.SetSingleKeyShortcuts(value));
                RefreshRows();
                OnPropertyChanged(nameof(SingleKeyShortcuts));
            }
        }
    }

    /// <summary>以命令的標題或按鍵篩選（不分大小寫與全半形）。</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value ?? string.Empty))
            {
                Regroup();
            }
        }
    }

    /// <summary>依作用域分組、符合搜尋的命令。</summary>
    public IReadOnlyList<ShortcutGroup> Groups
    {
        get => _groups;
        private set => SetProperty(ref _groups, value);
    }

    /// <summary>沒有符合搜尋的命令時的說明。</summary>
    public string? NoMatchText => _groups.Count == 0 ? SettingsStrings.Get("Shortcuts.NoMatch") : null;

    /// <summary>正在錄製的命令；沒有時為 <see langword="null"/>。</summary>
    public ShortcutRow? RecordingRow
    {
        get => _recordingRow;
        private set
        {
            ShortcutRow? previous = _recordingRow;
            if (SetProperty(ref _recordingRow, value))
            {
                previous?.NotifyRecording();
                value?.NotifyRecording();
            }
        }
    }

    /// <summary>有自訂綁定時才可以全部恢復預設。</summary>
    public bool HasCustomBindings => _shortcuts.Settings.CustomBindings.Count > 0;

    /// <summary>移除所有自訂綁定。</summary>
    public IRelayCommand RestoreAllCommand { get; }

    /// <summary>錄製中的命令加入這個按鍵；衝突時不保存並在那一列說明。沒有錄製中的命令時不做任何事。</summary>
    /// <returns>有保存。</returns>
    public bool CompleteRecording(Shortcut shortcut)
    {
        if (_recordingRow is not { } row)
        {
            return false;
        }

        RecordingRow = null;
        List<Shortcut> keys = [.. row.Keys];
        if (keys.Contains(shortcut))
        {
            row.Error = null;
            return false;
        }

        keys.Add(shortcut);
        return Apply(row, () => _shortcuts.SetCustomBindings(row.CommandId, keys));
    }

    /// <summary>結束錄製而不改變任何東西。</summary>
    public void CancelRecording() => RecordingRow = null;

    protected override void RefreshAll()
    {
        RefreshRows();
        base.RefreshAll();
    }

    private static string ScopeTitle(CommandScope scope) => SettingsStrings.Get("Shortcuts.Scope." + scope);

    private void StartRecording(ShortcutRow row)
    {
        Message = null;
        row.Error = null;
        RecordingRow = ReferenceEquals(_recordingRow, row) ? null : row;
    }

    private void Clear(ShortcutRow row) => Apply(row, () => _shortcuts.SetCustomBindings(row.CommandId, []));

    private void RestoreDefault(ShortcutRow row) => Apply(row, () => _shortcuts.RestoreDefault(row.CommandId));

    private void RestoreAll()
    {
        RecordingRow = null;
        Run(_shortcuts.RestoreAllDefaults);
        RefreshRows();
    }

    private bool Apply(ShortcutRow row, Func<IReadOnlyList<ShortcutConflict>> change)
    {
        IReadOnlyList<ShortcutConflict> errors = [];
        Run(() => errors = change());
        RefreshRows();
        row.Error = errors.FirstOrDefault(conflict => conflict.IsError) is { } error ? Describe(row.CommandId, error) : null;
        return errors.Count == 0 && Message is null;
    }

    private string Describe(string commandId, ShortcutConflict conflict)
    {
        bool mine = string.Equals(conflict.Binding.CommandId, commandId, StringComparison.Ordinal);
        ScopedShortcut other = mine ? conflict.Other : conflict.Binding;
        ScopedShortcut own = mine ? conflict.Binding : conflict.Other;
        string otherTitle = _rows.FirstOrDefault(row => row.CommandId == other.CommandId)?.Title ?? other.CommandId;
        return conflict.Kind == ShortcutConflictKind.SameScope
            ? SettingsStrings.Format("Shortcuts.Conflict.Same", own.Shortcut.ToString(), otherTitle)
            : SettingsStrings.Format("Shortcuts.Conflict.Sequence", own.Shortcut.ToString(), otherTitle, other.Shortcut.ToString());
    }

    private void RefreshRows()
    {
        ShortcutSettings settings = _shortcuts.Settings;
        ILookup<string, Shortcut> template = ShortcutTemplates.Bindings(settings.Template)
            .ToLookup(binding => binding.CommandId, binding => binding.Shortcut, StringComparer.Ordinal);
        ILookup<string, ShortcutConflict> shadowed = _shortcuts.FindConflicts()
            .Where(conflict => conflict.Kind == ShortcutConflictKind.Shadowed)
            .ToLookup(conflict => conflict.Other.CommandId, StringComparer.Ordinal);
        foreach (ShortcutRow row in _rows)
        {
            bool custom = settings.CustomBindings.TryGetValue(row.CommandId, out IReadOnlyList<string>? texts);
            IReadOnlyList<Shortcut> keys = custom
                ? [.. texts!.Select(text => Shortcut.TryParse(text, out Shortcut shortcut) ? (Shortcut?)shortcut : null).OfType<Shortcut>()]
                : [.. template[row.CommandId].Distinct()];
            string? shadow = shadowed[row.CommandId].FirstOrDefault() is { } conflict
                ? SettingsStrings.Format(
                    "Shortcuts.Shadowed",
                    conflict.Other.Shortcut.ToString(),
                    ScopeTitle(conflict.Binding.Scope),
                    _rows.FirstOrDefault(other => other.CommandId == conflict.Binding.CommandId)?.Title ?? conflict.Binding.CommandId)
                : null;
            row.Show(keys, custom, shadow);
        }

        OnPropertyChanged(nameof(HasCustomBindings));
        Regroup();
    }

    private void Regroup()
    {
        string[] terms = SettingsCenterViewModel.Normalize(_searchText).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        ShortcutGroup[] groups =
        [
            .. ScopeOrder
                .Select(scope => new ShortcutGroup(
                    scope,
                    ScopeTitle(scope),
                    [.. _rows.Where(row => row.Scope == scope && terms.All(term => SettingsCenterViewModel.Normalize(row.Title + "\n" + row.KeysText).Contains(term, StringComparison.Ordinal)))]))
                .Where(group => group.Rows.Count > 0),
        ];

        // 只有列出的命令改變時才換掉清單：每一列自己通知按鍵的改變，清單不重建，錄製或清除之後鍵盤焦點留在原本的按鈕上
        bool same = groups.Length == _groups.Count
            && groups.Zip(_groups).All(pair => pair.First.Scope == pair.Second.Scope && pair.First.Rows.SequenceEqual(pair.Second.Rows));
        if (!same)
        {
            Groups = groups;
        }

        OnPropertyChanged(nameof(NoMatchText));
    }

    /// <summary>一個作用域的命令。</summary>
    /// <param name="Scope">作用域。</param>
    /// <param name="Title">作用域的名稱（標題，也是群組的輔助名稱）。</param>
    /// <param name="Rows">命令，依登錄的順序。</param>
    public sealed record ShortcutGroup(CommandScope Scope, string Title, IReadOnlyList<ShortcutRow> Rows)
    {
        public string AutomationId => "MailDesk.Settings.Shortcuts.Scope." + Scope;
    }

    /// <summary>一個命令的按鍵與編輯的動作。</summary>
    public sealed class ShortcutRow : ObservableObject
    {
        private readonly ShortcutsPage _page;
        private IReadOnlyList<Shortcut> _keys = [];
        private bool _isCustomized;
        private string? _shadowNote;
        private string? _error;

        internal ShortcutRow(ShortcutsPage page, CommandDefinition definition)
        {
            _page = page;
            CommandId = definition.Id;
            Title = definition.Title;
            Scope = definition.Scope;
            RecordCommand = new RelayCommand(() => _page.StartRecording(this));
            ClearCommand = new RelayCommand(() => _page.Clear(this), () => _keys.Count > 0);
            RestoreDefaultCommand = new RelayCommand(() => _page.RestoreDefault(this), () => _isCustomized);
        }

        public string CommandId { get; }

        public string Title { get; }

        public CommandScope Scope { get; }

        /// <summary>自動化識別碼：<c>MailDesk.Settings.Shortcuts.Command.</c> 加上命令識別字。</summary>
        public string AutomationId => "MailDesk.Settings.Shortcuts.Command." + CommandId;

        /// <summary>目前的按鍵（自訂的或範本的）。</summary>
        public IReadOnlyList<Shortcut> Keys => _keys;

        /// <summary>按鍵的文字；沒有按鍵時說明「沒有快捷鍵」。</summary>
        public string KeysText => _keys.Count > 0
            ? string.Join(SettingsStrings.Get("Shortcuts.KeySeparator"), _keys.Select(key => key.ToString()))
            : SettingsStrings.Get("Shortcuts.NoKeys");

        /// <summary>有自訂綁定（取代範本的按鍵）。</summary>
        public bool IsCustomized => _isCustomized;

        /// <summary>「已自訂」的標示；沒有自訂時為 <see langword="null"/>。</summary>
        public string? CustomizedText => _isCustomized ? SettingsStrings.Get("Shortcuts.Customized") : null;

        /// <summary>這個命令的按鍵在某個區域被內層的命令取代時的說明；沒有時為 <see langword="null"/>。</summary>
        public string? ShadowNote => _shadowNote;

        /// <summary>上一次變更因衝突而沒有保存的原因；沒有時為 <see langword="null"/>。</summary>
        public string? Error
        {
            get => _error;
            internal set => SetProperty(ref _error, value);
        }

        /// <summary>正在錄製這個命令的按鍵。</summary>
        public bool IsRecording => ReferenceEquals(_page.RecordingRow, this);

        /// <summary>錄製按鈕的文字（錄製中時是「按下按鍵…」）。</summary>
        public string RecordText => SettingsStrings.Get(IsRecording ? "Shortcuts.Recording" : "Shortcuts.Record");

        /// <summary>錄製按鈕的輔助名稱，例如「為封存錄製快捷鍵」。</summary>
        public string RecordName => SettingsStrings.Format("Shortcuts.RecordName", Title);

        public string ClearName => SettingsStrings.Format("Shortcuts.ClearName", Title);

        public string RestoreName => SettingsStrings.Format("Shortcuts.RestoreName", Title);

        /// <summary>整列的輔助名稱：命令的標題與目前的按鍵。</summary>
        public string AutomationName => SettingsStrings.Format("Shortcuts.RowName", Title, KeysText);

        public IRelayCommand RecordCommand { get; }

        public IRelayCommand ClearCommand { get; }

        public IRelayCommand RestoreDefaultCommand { get; }

        public override string ToString() => AutomationName;

        internal void Show(IReadOnlyList<Shortcut> keys, bool customized, string? shadowNote)
        {
            _keys = keys;
            _isCustomized = customized;
            _shadowNote = shadowNote;
            OnPropertyChanged(nameof(Keys));
            OnPropertyChanged(nameof(KeysText));
            OnPropertyChanged(nameof(IsCustomized));
            OnPropertyChanged(nameof(CustomizedText));
            OnPropertyChanged(nameof(ShadowNote));
            OnPropertyChanged(nameof(AutomationName));
            ClearCommand.NotifyCanExecuteChanged();
            RestoreDefaultCommand.NotifyCanExecuteChanged();
        }

        internal void NotifyRecording()
        {
            OnPropertyChanged(nameof(IsRecording));
            OnPropertyChanged(nameof(RecordText));
        }
    }
}
