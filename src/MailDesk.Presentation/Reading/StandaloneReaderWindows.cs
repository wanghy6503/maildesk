using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Presentation.Reading;

/// <summary>一個獨立閱讀視窗：外觀層實作，固定顯示一個討論串。所有成員都在介面執行緒上呼叫。</summary>
public interface IStandaloneReaderWindow
{
    /// <summary>視窗關閉之後引發一次。</summary>
    event EventHandler? Closed;

    /// <summary>這個視窗顯示的討論串。</summary>
    ThreadId Thread { get; }

    /// <summary>顯示視窗。位置由外觀層依視窗類型記憶（所有獨立閱讀視窗共用一組，同時開著多個時錯開）。</summary>
    void Show();

    /// <summary>把視窗帶到使用者面前；最小化時先還原。</summary>
    void BringToFront();

    /// <summary>以不截斷的方式顯示這個討論串中的一封郵件。</summary>
    void ShowFullContent(MessageId message);

    /// <summary>關閉視窗；之後會引發 <see cref="Closed"/>。</summary>
    void Close();
}

/// <summary>獨立閱讀視窗需要的平台功能：建立視窗與主視窗的狀態。由外觀層實作。</summary>
public interface IStandaloneReaderPlatform
{
    /// <summary>主視窗顯示中而且沒有最小化。</summary>
    bool IsMainWindowVisible { get; }

    /// <summary>建立（但還不顯示）一個固定顯示 <paramref name="thread"/> 的視窗。</summary>
    /// <param name="thread">要顯示的討論串。</param>
    /// <param name="fullContent">要以不截斷的方式顯示的郵件；沒有時為 <see langword="null"/>。</param>
    IStandaloneReaderWindow Create(ThreadId thread, MessageId? fullContent);
}

/// <summary>
/// 獨立閱讀視窗的開啟、去重與關閉：同一個討論串只有一個視窗。關閉時若主視窗可見而且該討論串仍在目前的清單中，
/// 鍵盤焦點回到清單中的該討論串。視窗的位置不在這裡處理：外觀層依視窗類型記憶，所有獨立閱讀視窗共用一組。
/// </summary>
/// <remarks>只能在介面執行緒上使用。</remarks>
public sealed class StandaloneReaderWindows
{
    private readonly WorkspaceContext _workspace;
    private readonly IStandaloneReaderPlatform _platform;
    private readonly Dictionary<ThreadId, IStandaloneReaderWindow> _windows = [];
    private bool _shutDown;

    public StandaloneReaderWindows(WorkspaceContext workspace, IStandaloneReaderPlatform platform)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(platform);
        _workspace = workspace;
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

        IStandaloneReaderWindow window = _platform.Create(thread, fullContent);
        _windows[thread] = window;
        window.Closed += (_, _) => OnClosed(window);
        window.Show();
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

    private void OnClosed(IStandaloneReaderWindow window)
    {
        if (_windows.TryGetValue(window.Thread, out IStandaloneReaderWindow? registered) && ReferenceEquals(registered, window))
        {
            _windows.Remove(window.Thread);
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
