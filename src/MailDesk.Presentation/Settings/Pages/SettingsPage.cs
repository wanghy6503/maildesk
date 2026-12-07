using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Settings.Center;

namespace MailDesk.Presentation.Settings.Pages;

/// <summary>下拉選單或選項按鈕的一個選項：值與顯示的文字。以值與文字比較相等，重新建立的選項仍能對應到選取的項目。</summary>
/// <typeparam name="T">值的型別。</typeparam>
/// <param name="Value">值。</param>
/// <param name="Text">顯示的文字，也是輔助名稱。</param>
public sealed record SettingsOption<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>
/// 設定中心內建頁面的共同部分：識別碼、就地的訊息、非預期的失敗記錄並說明，以及擁有者變更通知轉到介面執行緒。
/// 變更立即經由擁有者服務保存，頁面沒有「套用」按鈕。只能在介面執行緒上使用。
/// </summary>
public abstract class SettingsPage : ObservableObject, ISettingsCenterPage
{
    private readonly SynchronizationContext? _ui;
    private readonly Action<Exception>? _reportFailure;
    private string? _message;
    private bool _disposed;

    /// <param name="ui">介面執行緒的同步內容；擁有者在其他執行緒上通知時轉到這裡。沒有時直接在通知的執行緒上重新整理。</param>
    /// <param name="reportFailure">非預期的失敗（記錄用）。</param>
    protected SettingsPage(SynchronizationContext? ui, Action<Exception>? reportFailure)
    {
        _ui = ui;
        _reportFailure = reportFailure;
    }

    public abstract string Id { get; }

    /// <summary>頁面層級的就地說明（動作的結果或失敗）；下一個動作時清除。</summary>
    public string? Message
    {
        get => _message;
        protected set => SetProperty(ref _message, value);
    }

    /// <summary>以範例資料啟動時不能使用的項目旁邊的說明。</summary>
    public static string SampleDataUnavailableText => SettingsStrings.Get("SampleDataUnavailable");

    protected bool IsDisposed => _disposed;

    public virtual Task LoadAsync() => Task.CompletedTask;

    public virtual Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>取消對擁有者的訂閱；衍生類別覆寫時要呼叫基底的實作。</summary>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>以擁有者服務執行一次寫入；失敗（例如設定檔被鎖住）時記錄、就地說明並重新整理顯示的值。</summary>
    protected void Run(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_disposed)
        {
            return;
        }

        Message = null;
        try
        {
            action();
        }
#pragma warning disable CA1031 // 設定的寫入失敗不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
    }

    /// <summary>執行一個非同步的動作；失敗時記錄並就地說明。</summary>
    protected async Task RunAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_disposed)
        {
            return;
        }

        Message = null;
        try
        {
            await action();
        }
        catch (OperationCanceledException)
        {
            // 設定中心關閉中
        }
#pragma warning disable CA1031 // 動作的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
    }

    /// <summary>記錄失敗、以 <see cref="Message"/> 說明，並重新整理顯示的值。</summary>
    protected void Fail(Exception exception)
    {
        _reportFailure?.Invoke(exception);
        Message = SettingsStrings.Get("Page.Failed");
        RefreshAll();
    }

    /// <summary>擁有者通知改變時呼叫：在介面執行緒上執行 <paramref name="refresh"/>（預設重新整理所有顯示的值）。</summary>
    protected void OnOwnerChanged(Action? refresh = null)
    {
        Action action = refresh ?? RefreshAll;
        if (_ui is null || ReferenceEquals(SynchronizationContext.Current, _ui))
        {
            action();
            return;
        }

        _ui.Post(
            _ =>
            {
                if (!_disposed)
                {
                    action();
                }
            },
            null);
    }

    /// <summary>重新讀取所有顯示的值。預設通知所有屬性改變。</summary>
    protected virtual void RefreshAll() => OnPropertyChanged(string.Empty);

    /// <summary>以分號分隔的關鍵字。</summary>
    protected static IReadOnlyList<string> Keywords(string key) => SettingsStrings.Keywords(key);

    /// <summary>以「項目鍵.Title」「項目鍵.Description」「項目鍵.Keywords」三個資源組成一個可以搜尋的項目。</summary>
    protected static SettingsSearchEntry Entry(string itemId, string key) =>
        new(itemId, SettingsStrings.Get(key + ".Title"), SettingsStrings.Get(key + ".Description"), SettingsStrings.Keywords(key + ".Keywords"));
}
