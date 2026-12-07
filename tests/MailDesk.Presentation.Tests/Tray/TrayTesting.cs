using MailDesk.Presentation.Launch;
using MailDesk.Presentation.Settings.Center;
using MailDesk.Presentation.Tray;

namespace MailDesk.Presentation.Tests.Tray;

/// <summary>由測試決定數量的未讀來源。</summary>
internal sealed class FakeInboxUnreadCount : IInboxUnreadCount
{
    private int _unread;

    public event EventHandler? Changed;

    public int Unread
    {
        get => _unread;
        set
        {
            _unread = value;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}

/// <summary>記錄主視窗被要求顯示與帳號精靈被開啟的次數。</summary>
internal sealed class RecordingLaunchShell : ILaunchShell
{
    public int BroughtToFront { get; private set; }

    public int WizardsOpened { get; private set; }

    public void BringMainWindowToFront() => BroughtToFront++;

    public void OpenAccountWizard() => WizardsOpened++;
}

/// <summary>記錄結束流程被啟動的次數。</summary>
internal sealed class RecordingShutdown : IApplicationShutdown
{
    public bool IsExiting { get; private set; }

    public int Exits { get; private set; }

    public void BeginExit()
    {
        IsExiting = true;
        Exits++;
    }
}

/// <summary>記錄設定中心被要求開啟的頁面與項目。</summary>
internal sealed class RecordingSettingsCenter : ISettingsCenterLauncher
{
    public List<(string? PageId, string? ItemId)> Opened { get; } = [];

    public void Open(string? pageId = null, string? itemId = null) => Opened.Add((pageId, itemId));
}

/// <summary>由測試決定狀態與寫入是否成功的開機啟動登錄。</summary>
internal sealed class FakeStartupOnLogin : IStartupOnLogin
{
    public StartupOnLoginState State { get; set; } = StartupOnLoginState.Off;

    /// <summary>寫入登錄會不會成功；失敗時狀態不變。</summary>
    public bool CanWrite { get; set; } = true;

    public StartupOnLoginState GetState() => State;

    public bool Enable()
    {
        if (CanWrite)
        {
            State = StartupOnLoginState.On;
        }

        return CanWrite;
    }

    public bool Disable()
    {
        if (CanWrite)
        {
            State = StartupOnLoginState.Off;
        }

        return CanWrite;
    }
}
