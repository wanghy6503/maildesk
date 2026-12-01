using CommunityToolkit.Mvvm.ComponentModel;

namespace MailDesk.Presentation.Workspace;

/// <summary>工作區的焦點區域，依循環的順序排列。</summary>
public enum FocusRegion
{
    TitleSearch,
    CommandBar,
    Navigation,
    List,
    Reading,
    Assistant,
    StatusBar,
}

/// <summary>要把鍵盤焦點移到哪裡。</summary>
/// <param name="Region">區域。</param>
/// <param name="Element">
/// 外殼提供的不透明代號，代表該區域上次擁有焦點的元素；<see langword="null"/> 或該元素已不存在、不可見時，
/// 外殼改用區域的預設元素（清單的預設元素見 <see cref="WorkspaceContext.ListFocusItem"/>）。
/// </param>
public sealed record FocusTarget(FocusRegion Region, object? Element);

/// <summary>
/// 焦點區域的模型：目前與最近的內容區域、每個區域上次的焦點元素、區域之間的循環。
/// 模型不認識任何介面元素，也不直接移動焦點：它以 <see cref="FocusRequested"/> 請外殼移動，
/// 外殼在焦點實際改變後以 <see cref="NotifyFocused"/> 回報。
/// </summary>
public sealed class FocusRegions : ObservableObject
{
    private readonly Dictionary<FocusRegion, object> _elements = [];

    // 助手按需開啟，預設不在循環中；其他區域是否可用由外殼設定
    private readonly HashSet<FocusRegion> _unavailable = [FocusRegion.Assistant];
    private readonly HashSet<FocusRegion> _hiddenByLayout = [];
    private FocusRegion _current = FocusRegion.List;
    private FocusRegion _lastContentRegion = FocusRegion.List;

    /// <summary>請外殼把鍵盤焦點移到指定的位置。</summary>
    public event EventHandler<FocusTarget>? FocusRequested;

    /// <summary>目前擁有焦點的區域；啟動後在清單。</summary>
    public FocusRegion Current
    {
        get => _current;
        private set => SetProperty(ref _current, value);
    }

    /// <summary>
    /// 最近一次擁有焦點的內容區域（導覽、清單、閱讀、助手）。搜尋框、命令列與狀態列取得焦點時不改變它，
    /// 所以從命令列觸發的命令仍然作用在清單的選取上。
    /// </summary>
    public FocusRegion LastContentRegion
    {
        get => _lastContentRegion;
        private set => SetProperty(ref _lastContentRegion, value);
    }

    public static bool IsContentRegion(FocusRegion region) =>
        region is FocusRegion.Navigation or FocusRegion.List or FocusRegion.Reading or FocusRegion.Assistant;

    /// <summary>區域目前可見而且有可取得焦點的元素。</summary>
    public bool IsAvailable(FocusRegion region) => !_unavailable.Contains(region) && !_hiddenByLayout.Contains(region);

    /// <summary>由外殼設定區域是否可見、是否有可取得焦點的元素。</summary>
    public void SetAvailable(FocusRegion region, bool available)
    {
        if (available)
        {
            _unavailable.Remove(region);
        }
        else
        {
            _unavailable.Add(region);
        }
    }

    /// <summary>外殼回報焦點已移到某個區域的某個元素。</summary>
    /// <param name="region">區域。</param>
    /// <param name="element">代表元素的不透明代號；<see langword="null"/> 表示區域的預設元素。</param>
    public void NotifyFocused(FocusRegion region, object? element)
    {
        if (element is null)
        {
            _elements.Remove(region);
        }
        else
        {
            _elements[region] = element;
        }

        Current = region;
        if (IsContentRegion(region))
        {
            LastContentRegion = region;
        }
    }

    /// <summary>區域與它上次擁有焦點的元素。</summary>
    public FocusTarget TargetFor(FocusRegion region) => new(region, _elements.GetValueOrDefault(region));

    /// <summary>移到下一個可用的區域；沒有其他可用的區域時回傳 <see langword="false"/>。</summary>
    public bool MoveNext() => MoveBy(1);

    /// <summary>移到上一個可用的區域；沒有其他可用的區域時回傳 <see langword="false"/>。</summary>
    public bool MovePrevious() => MoveBy(-1);

    /// <summary>移到指定的區域，回到它上次的焦點元素；區域不可用時不做任何事。</summary>
    public bool MoveTo(FocusRegion region)
    {
        if (!IsAvailable(region))
        {
            return false;
        }

        Request(TargetFor(region));
        return true;
    }

    /// <summary>回到最近的內容區域，例如在空白的搜尋框按 Esc 時。</summary>
    public bool MoveToLastContentRegion() => MoveTo(LastContentRegion);

    /// <summary>記住目前的焦點位置；開啟覆蓋介面之前呼叫，關閉時以 <see cref="Restore"/> 回到原處。</summary>
    public FocusTarget Capture() => TargetFor(Current);

    /// <summary>回到先前記住的焦點位置；元素已不存在或不可見時，由外殼改用該區域的預設元素。</summary>
    public void Restore(FocusTarget target) => Request(target);

    internal void SetLayoutVisible(FocusRegion region, bool visible)
    {
        if (visible)
        {
            _hiddenByLayout.Remove(region);
        }
        else
        {
            _hiddenByLayout.Add(region);
        }
    }

    internal void Request(FocusTarget target) => FocusRequested?.Invoke(this, target);

    private bool MoveBy(int step)
    {
        int count = Enum.GetValues<FocusRegion>().Length;
        for (int i = 1; i < count; i++)
        {
            var region = (FocusRegion)((((int)Current + (step * i)) % count + count) % count);
            if (IsAvailable(region))
            {
                Request(TargetFor(region));
                return true;
            }
        }

        return false;
    }
}
