using CommunityToolkit.Mvvm.Input;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.CommandPalette;

/// <summary>
/// 命令面板：列出所有命令，輸入文字即時篩選，可用的命令排在前面。不可用的命令可以選到並看到原因，但不會被執行。
/// </summary>
public sealed class CommandPaletteViewModel : OverlayViewModel
{
    private readonly CommandDispatcher _commands;
    private readonly ShortcutService _shortcuts;
    private IReadOnlyList<CommandPaletteItem> _allItems = [];
    private IReadOnlyList<CommandPaletteItem> _items = [];
    private CommandPaletteItem? _selectedItem;
    private string _filterText = string.Empty;

    public CommandPaletteViewModel(CommandDispatcher commands, ShortcutService shortcuts, IOverlayPresenter presenter)
        : base(presenter)
    {
        _commands = commands;
        _shortcuts = shortcuts;
        StringTable text = StringTable.For<CommandPaletteStrings>();
        Title = text["Title"];
        FilterPlaceholder = text["FilterPlaceholder"];
        NoResultsText = text["NoResults"];
        ExecuteSelectedCommand = new RelayCommand(() => ExecuteSelected());
        SelectNextCommand = new RelayCommand(() => MoveSelection(1));
        SelectPreviousCommand = new RelayCommand(() => MoveSelection(-1));
    }

    public string Title { get; }

    public string FilterPlaceholder { get; }

    public string NoResultsText { get; }

    public IRelayCommand ExecuteSelectedCommand { get; }

    public IRelayCommand SelectNextCommand { get; }

    public IRelayCommand SelectPreviousCommand { get; }

    public string FilterText
    {
        get => _filterText;
        set
        {
            if (SetProperty(ref _filterText, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    /// <summary>符合篩選的命令：可用的在前，同樣可用或同樣不可用的依登錄表的順序。</summary>
    public IReadOnlyList<CommandPaletteItem> Items
    {
        get => _items;
        private set => SetProperty(ref _items, value);
    }

    public CommandPaletteItem? SelectedItem
    {
        get => _selectedItem;
        set => SetProperty(ref _selectedItem, value);
    }

    /// <summary>把 <c>app.commandPalette</c> 綁定到開啟這個面板。</summary>
    public void BindCommand() => _commands.Registry.Bind(CommandIds.CommandPalette, _ => Open());

    /// <summary>執行選取的命令；見 <see cref="Execute"/>。</summary>
    public bool ExecuteSelected() => SelectedItem is { } item && Execute(item);

    /// <summary>
    /// 命令可用時先關閉面板再執行，命令對焦點的改變才不會被面板關閉時的焦點還原蓋掉。
    /// 不可用時面板維持開啟、不執行，回傳 <see langword="false"/>；可用性以執行當下為準。
    /// </summary>
    public bool Execute(CommandPaletteItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        if (!_commands.GetAvailability(item.CommandId).IsAvailable)
        {
            return false;
        }

        Close();
        return _commands.Execute(item.CommandId).IsAvailable;
    }

    /// <summary>在符合篩選的命令之間移動選取，停在第一個與最後一個；不可用的命令也可以選到。</summary>
    public void MoveSelection(int offset)
    {
        if (Items.Count == 0)
        {
            return;
        }

        int index = SelectedItem is null ? -1 : Items.ToList().IndexOf(SelectedItem);
        SelectedItem = Items[Math.Clamp(index + offset, 0, Items.Count - 1)];
    }

    protected override void Refresh()
    {
        Keymap keymap = _shortcuts.Keymap;
        _allItems =
        [
            .. _commands.Registry.All.Select(definition =>
            {
                CommandAvailability availability = _commands.GetAvailability(definition.Id);
                return new CommandPaletteItem(
                    definition.Id,
                    definition.Title,
                    definition.Category,
                    keymap.ShortcutText(definition.Id),
                    availability.IsAvailable,
                    availability.Reason);
            }),
        ];

        // 每次開啟都從空白的篩選開始；文字相同時屬性不會通知變更，因此直接重新篩選
        _filterText = string.Empty;
        OnPropertyChanged(nameof(FilterText));
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        string[] terms = FilterText.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Items = [.. _allItems.Where(item => terms.All(item.Matches)).OrderBy(item => item.IsAvailable ? 0 : 1)];
        SelectedItem = Items.Count > 0 ? Items[0] : null;
    }
}
