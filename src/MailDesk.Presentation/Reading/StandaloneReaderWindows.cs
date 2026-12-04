using MailDesk.Core.Mailbox;
using MailDesk.Core.Settings;
using MailDesk.Presentation.Shell;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Reading;

/// <summary>一個獨立閱讀視窗：外觀層實作，固定顯示一個討論串。所有成員都在介面執行緒上呼叫。</summary>
public interface IStandaloneReaderWindow
{
    /// <summary>視窗關閉之後引發一次。</summary>
    event EventHandler? Closed;

    /// <summary>這個視窗顯示的討論串。</summary>
    ThreadId Thread { get; }

    /// <summary>
    /// 視窗關閉當時的位置與大小（最大化時是還原後的大小）；還沒有關閉，或無法取得時為 <see langword="null"/>。
    /// </summary>
    WindowPlacement? Placement { get; }

    /// <summary>顯示視窗；<paramref name="placement"/> 為 <see langword="null"/> 時由作業系統決定位置。</summary>
    void Show(WindowPlacement? placement);

    /// <summary>把視窗帶到使用者面前；最小化時先還原。</summary>
    void BringToFront();

    /// <summary>以不截斷的方式顯示這個討論串中的一封郵件。</summary>
    void ShowFullContent(MessageId message);

    /// <summary>關閉視窗；之後會引發 <see cref="Closed"/>。</summary>
    void Close();
}

/// <summary>還原獨立閱讀視窗的位置時需要的螢幕配置與視窗的尺寸限制。</summary>
/// <param name="WorkAreas">目前連接的每一台螢幕扣掉工作列的區域。</param>
/// <param name="PrimaryWorkArea">主要螢幕扣掉工作列的區域。</param>
/// <param name="MinWidth">視窗的最小寬度。</param>
/// <param name="MinHeight">視窗的最小高度。</param>
/// <param name="TitleBarHeight">標題列高度。</param>
public sealed record StandaloneReaderScreen(
    IReadOnlyList<ScreenArea> WorkAreas,
    ScreenArea PrimaryWorkArea,
    double MinWidth,
    double MinHeight,
    double TitleBarHeight);

/// <summary>獨立閱讀視窗需要的平台功能：建立視窗、主視窗的狀態與螢幕配置。由外觀層實作。</summary>
public interface IStandaloneReaderPlatform
{
    /// <summary>主視窗顯示中而且沒有最小化。</summary>
    bool IsMainWindowVisible { get; }

    /// <summary>建立（但還不顯示）一個固定顯示 <paramref name="thread"/> 的視窗。</summary>
    /// <param name="thread">要顯示的討論串。</param>
    /// <param name="fullContent">要以不截斷的方式顯示的郵件；沒有時為 <see langword="null"/>。</param>
    IStandaloneReaderWindow Create(ThreadId thread, MessageId? fullContent);

    /// <summary>目前的螢幕配置。</summary>
    StandaloneReaderScreen Screen();
}

/// <summary>
/// 獨立閱讀視窗的開啟、去重與關閉：同一個討論串只有一個視窗；所有視窗共用一組位置與大小，保存在設定的
/// <see cref="PlacementSectionName"/> 區段；同時開著多個時後開的稍微錯開。關閉時若主視窗可見而且該討論串仍在目前的清單中，
/// 鍵盤焦點回到清單中的該討論串。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class StandaloneReaderWindows
{
    /// <summary>獨立閱讀視窗共用的位置保存在設定的這個區段；主視窗的位置在另一個區段。</summary>
    public const string PlacementSectionName = "readerWindow";

    /// <summary>同時開著多個視窗時，每多一個就往右下錯開這麼多（與視窗位置同單位）。</summary>
    public const double CascadeStep = 24;

    /// <summary>錯開這麼多次之後回到原位，視窗不會一路往右下走出螢幕。</summary>
    private const int CascadeCycle = 8;

    private readonly WorkspaceContext _workspace;
    private readonly ISettingsStore _settings;
    private readonly IStandaloneReaderPlatform _platform;
    private readonly Dictionary<ThreadId, IStandaloneReaderWindow> _windows = [];
    private bool _shutDown;

    public StandaloneReaderWindows(WorkspaceContext workspace, ISettingsStore settings, IStandaloneReaderPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(platform);
        _workspace = workspace;
        _settings = settings;
        _platform = platform;
    }

    /// <summary>目前開著視窗的討論串。</summary>
    public IReadOnlyCollection<ThreadId> OpenThreads => _windows.Keys;

    /// <summary>
    /// 在獨立的視窗中開啟一個討論串；它已經有視窗時把那個視窗帶到前面，不開第二個。
    /// 主視窗關閉（<see cref="CloseAll"/>）之後不再開啟。
    /// </summary>
    /// <param name="thread">要開啟的討論串。</param>
    /// <param name="fullContent">要以不截斷的方式顯示的郵件；沒有時為 <see langword="null"/>。</param>
    public void Open(ThreadId thread, MessageId? fullContent = null)
    {
        if (_shutDown)
        {
            return;
        }

        if (_windows.TryGetValue(thread, out IStandaloneReaderWindow? existing))
        {
            existing.BringToFront();
            if (fullContent is { } message)
            {
                existing.ShowFullContent(message);
            }

            return;
        }

        WindowPlacement? placement = NextPlacement();
        IStandaloneReaderWindow window = _platform.Create(thread, fullContent);
        _windows[thread] = window;
        window.Closed += (_, _) => OnClosed(window);
        window.Show(placement);
    }

    /// <summary>主視窗關閉時呼叫：關閉所有獨立閱讀視窗，之後不再開啟新的，關閉時也不搬動焦點。</summary>
    public void CloseAll()
    {
        _shutDown = true;
        foreach (IStandaloneReaderWindow window in _windows.Values.ToList())
        {
            window.Close();
        }
    }

    /// <summary>
    /// 下一個視窗的位置：保存的位置依目前開著的視窗數錯開，再調整到目前的螢幕配置下抓得到。
    /// 還沒有保存過時交給作業系統。
    /// </summary>
    private WindowPlacement? NextPlacement()
    {
        WindowPlacement saved = _settings.Read(PlacementSectionName, new WindowPlacement());
        if (!saved.HasBounds)
        {
            return null;
        }

        double offset = CascadeStep * (_windows.Count % CascadeCycle);
        StandaloneReaderScreen screen = _platform.Screen();
        return WindowPlacements.Restore(
            saved with { Left = saved.Left + offset, Top = saved.Top + offset },
            screen.WorkAreas,
            screen.PrimaryWorkArea,
            screen.MinWidth,
            screen.MinHeight,
            screen.TitleBarHeight);
    }

    private void OnClosed(IStandaloneReaderWindow window)
    {
        if (_windows.TryGetValue(window.Thread, out IStandaloneReaderWindow? registered) && ReferenceEquals(registered, window))
        {
            _windows.Remove(window.Thread);
        }

        if (window.Placement is { HasBounds: true } placement)
        {
            _settings.Write(PlacementSectionName, placement);
        }

        if (!_shutDown)
        {
            ReturnFocus(window.Thread);
        }
    }

    /// <summary>
    /// 主視窗可見、清單看得到而且討論串仍在清單中時，鍵盤焦點回到清單中的該討論串；否則不搬動焦點。
    /// 討論串不在選取中時改為只選取它（不開啟），清單的焦點列才會是它。
    /// </summary>
    private void ReturnFocus(ThreadId thread)
    {
        if (!_platform.IsMainWindowVisible
            || !_workspace.Focus.IsAvailable(FocusRegion.List)
            || !_workspace.Items.Contains(thread))
        {
            return;
        }

        if (!_workspace.IsSelected(thread))
        {
            _workspace.ContextClick(thread);
        }

        _workspace.Focus.Restore(new FocusTarget(FocusRegion.List, null));
    }
}
