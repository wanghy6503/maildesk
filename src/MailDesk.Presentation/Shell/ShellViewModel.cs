using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Shell;

/// <summary>
/// 外殼的版面狀態：使用者的窗格偏好、依視窗寬度自動調整後實際生效的版面，以及兩者對工作脈絡的影響。
/// 自動調整只改變生效的版面，偏好原封不動，視窗變寬後回到原本的樣子。
/// </summary>
public sealed class ShellViewModel : ObservableObject
{
    private readonly WorkspaceContext _workspace;
    private readonly ISettingsStore _settings;
    private readonly LayoutBreakpoints _breakpoints;

    private ReadingPanePosition _readingPanePosition;
    private bool _isFolderPaneExpanded;
    private double _folderPaneWidth;
    private double _listPaneWidth;
    private double? _readingPaneHeight;
    private double _textScale = 1.0;
    private double _contentWidth;
    private double _contentHeight;
    private LayoutMode _mode = LayoutMode.All;

    public ShellViewModel(WorkspaceContext workspace, ISettingsStore settings, PaneLimits limits, LayoutBreakpoints breakpoints)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(settings);
        _workspace = workspace;
        _settings = settings;
        Limits = limits;
        _breakpoints = breakpoints;

        // 直接寫入欄位：經由屬性會在還沒有任何變更時就把讀到的值寫回設定
        LayoutPreferences saved = settings.Read(LayoutPreferences.SectionName, new LayoutPreferences());
        _readingPanePosition = saved.ReadingPane;
        _isFolderPaneExpanded = saved.IsFolderPaneExpanded;
        _folderPaneWidth = limits.ClampFolderWidth(saved.FolderPaneWidth ?? limits.FolderDefaultWidth);
        _listPaneWidth = limits.ClampListWidth(saved.ListPaneWidth ?? limits.ListDefaultWidth);
        _readingPaneHeight = saved.ReadingPaneHeight;
        _workspace.ReadingPanePosition = _readingPanePosition;
    }

    public PaneLimits Limits { get; }

    /// <summary>使用者選擇的閱讀窗格位置。</summary>
    public ReadingPanePosition ReadingPanePosition
    {
        get => _readingPanePosition;
        set
        {
            if (SetProperty(ref _readingPanePosition, value))
            {
                _workspace.ReadingPanePosition = value;
                UpdateLayout();
                Save();
            }
        }
    }

    /// <summary>使用者選擇是否展開資料夾窗格。視窗變窄時的自動收合不經由這個屬性。</summary>
    public bool IsFolderPaneExpanded
    {
        get => _isFolderPaneExpanded;
        set
        {
            if (SetProperty(ref _isFolderPaneExpanded, value))
            {
                OnPropertyChanged(nameof(IsFolderPaneVisible));
                Save();
            }
        }
    }

    public double FolderPaneWidth
    {
        get => _folderPaneWidth;
        set
        {
            if (SetProperty(ref _folderPaneWidth, Limits.ClampFolderWidth(value)))
            {
                Save();
            }
        }
    }

    public double ListPaneWidth
    {
        get => _listPaneWidth;
        set
        {
            if (SetProperty(ref _listPaneWidth, Limits.ClampListWidth(value)))
            {
                Save();
            }
        }
    }

    /// <summary>
    /// 閱讀窗格在下方時的高度。還沒有調整過時是內容高度的一半：預設值取決於視窗大小，
    /// 不適合寫成固定的尺寸 token。
    /// </summary>
    public double ReadingPaneHeight
    {
        get => Limits.ClampReadingHeight(_readingPaneHeight ?? (_contentHeight / 2), _contentHeight);
        set
        {
            double clamped = Limits.ClampReadingHeight(value, _contentHeight);
            if (_readingPaneHeight is not null && Math.Abs(_readingPaneHeight.Value - clamped) < 0.5)
            {
                return;
            }

            _readingPaneHeight = clamped;
            OnPropertyChanged();
            Save();
        }
    }

    /// <summary>介面字級的倍率；自動調整的門檻值乘上它。</summary>
    public double TextScale
    {
        get => _textScale;
        set
        {
            if (SetProperty(ref _textScale, value))
            {
                UpdateLayout();
            }
        }
    }

    /// <summary>視窗內容區的寬度，由外殼在尺寸改變時設定。</summary>
    public double ContentWidth
    {
        get => _contentWidth;
        set
        {
            if (SetProperty(ref _contentWidth, value))
            {
                UpdateLayout();
            }
        }
    }

    /// <summary>清單與閱讀窗格上下排列時可以分配的高度。</summary>
    public double ContentHeight
    {
        get => _contentHeight;
        set
        {
            if (SetProperty(ref _contentHeight, value))
            {
                OnPropertyChanged(nameof(ReadingPaneHeight));
            }
        }
    }

    /// <summary>目前生效的版面。</summary>
    public LayoutMode Mode
    {
        get => _mode;
        private set => SetProperty(ref _mode, value);
    }

    /// <summary>資料夾窗格是否固定顯示在版面中。</summary>
    public bool IsFolderPaneVisible => _isFolderPaneExpanded && Mode == LayoutMode.All;

    /// <summary>清單佔滿內容區，閱讀內容改為覆蓋清單。</summary>
    public bool IsSingleColumn => Mode == LayoutMode.Narrow && _readingPanePosition == ReadingPanePosition.Right;

    /// <summary>實際使用的閱讀窗格位置：自動改為單一窗格時與關閉相同。</summary>
    public ReadingPanePosition EffectiveReadingPane =>
        IsSingleColumn ? ReadingPanePosition.Off : _readingPanePosition;

    /// <summary>清單一頁的列數，由清單在尺寸改變時設定；上下頁的命令依它移動。</summary>
    public int RowsPerPage { get; set; } = 1;

    /// <summary>綁定由版面擁有的命令。</summary>
    public void BindCommands(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.ReadingPaneRight, _ => ReadingPanePosition = ReadingPanePosition.Right);
        registry.Bind(CommandIds.ReadingPaneBottom, _ => ReadingPanePosition = ReadingPanePosition.Bottom);
        registry.Bind(CommandIds.ReadingPaneOff, _ => ReadingPanePosition = ReadingPanePosition.Off);
        registry.Bind(CommandIds.ToggleFolderPane, _ => IsFolderPaneExpanded = !IsFolderPaneExpanded);
    }

    private void UpdateLayout()
    {
        Mode = LayoutAdaptation.For(_contentWidth, _textScale, _breakpoints);
        OnPropertyChanged(nameof(IsFolderPaneVisible));
        OnPropertyChanged(nameof(IsSingleColumn));
        OnPropertyChanged(nameof(EffectiveReadingPane));
        _workspace.IsSingleColumnLayout = IsSingleColumn;
    }

    private void Save() =>
        _settings.Write(LayoutPreferences.SectionName, new LayoutPreferences
        {
            ReadingPane = _readingPanePosition,
            IsFolderPaneExpanded = _isFolderPaneExpanded,
            FolderPaneWidth = _folderPaneWidth,
            ListPaneWidth = _listPaneWidth,
            ReadingPaneHeight = _readingPaneHeight,
        });
}
