using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Ai;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Presentation.Ai;

/// <summary>AI 管理視窗的內建分頁需要的服務。</summary>
/// <param name="Settings">AI 的設定（供應者、金鑰、模型設定檔、動作、預算、功能開關與同意）。</param>
/// <param name="Catalog">供應者的範本與已知模型的能力表。</param>
/// <param name="Gateway">模型清單、連線測試、用量、清除快取與每個動作的端點。</param>
/// <param name="Time">當地時區：同意的時間與可以再試的時間。</param>
/// <param name="Ui">介面執行緒的同步內容；設定的改變通知轉到這裡。</param>
public sealed record AiSettingsServices(
    IAiSettingsService Settings,
    IAiModelCatalog Catalog,
    IAiGateway Gateway,
    TimeProvider Time,
    SynchronizationContext Ui)
{
    /// <summary>非預期的失敗（記錄用）；預設忽略。使用者看到的是就地的「無法完成這個動作」。</summary>
    public Action<Exception>? ReportFailure { get; init; }
}

/// <summary>
/// 開啟 AI 管理視窗（一個獨立視窗），由桌面程式實作。整個程序同時最多一個；已開啟時啟用它並切到要求的分頁。
/// 只能在介面執行緒上呼叫。
/// </summary>
public interface IAiSettingsLauncher
{
    /// <summary>開啟（或啟用）AI 管理視窗。</summary>
    /// <param name="page">
    /// 要顯示的分頁（<see cref="AiSettingsPageIds"/>）；<see langword="null"/> 時新開啟的視窗顯示第一個分頁，已開啟的視窗維持原本的分頁。
    /// 分頁不存在時同樣處理。
    /// </param>
    void Open(string? page = null);
}

/// <summary>
/// AI 管理視窗的分頁識別碼與順序。之後的分頁（助手的信箱存取、MCP、稽核）使用這裡預留的識別碼，
/// 視窗依 <see cref="OrderOf"/> 排列分頁，與登錄的先後無關。
/// </summary>
public static class AiSettingsPageIds
{
    /// <summary>供應者與模型。</summary>
    public const string Providers = "providers";

    /// <summary>功能與預算。</summary>
    public const string Features = "features";

    /// <summary>自訂動作：排在「功能與預算」（每個動作的模型）之後、「智慧整理」之前。</summary>
    public const string CustomActions = "customActions";

    /// <summary>智慧整理（逐帳號的啟用、每日上限與今天的狀態）。</summary>
    public const string SmartTriage = "smartTriage";

    /// <summary>資料外傳。</summary>
    public const string DataSharing = "dataSharing";

    /// <summary>助手的信箱存取（授權）。</summary>
    public const string MailboxAccess = "mailboxAccess";

    /// <summary>MCP 伺服器。</summary>
    public const string Mcp = "mcp";

    /// <summary>稽核紀錄。</summary>
    public const string Audit = "audit";

    /// <summary>分頁的排列順序；未知的識別碼排在預留的分頁之後。</summary>
    public static int OrderOf(string id) => id switch
    {
        Providers => 100,
        Features => 200,
        CustomActions => 230,
        SmartTriage => 250,
        DataSharing => 300,
        MailboxAccess => 400,
        Mcp => 500,
        Audit => 600,
        _ => 1000,
    };
}

/// <summary>
/// AI 管理視窗的一個分頁。分頁在視窗開啟時建立、關閉時釋放；只能在介面執行緒上使用。
/// </summary>
/// <remarks>
/// <para>新增分頁的做法：</para>
/// <list type="number">
/// <item>在 Presentation 寫分頁的 ViewModel 實作這個介面（可以繼承 <see cref="AiSettingsPage"/>），<see cref="Id"/> 使用
/// <see cref="AiSettingsPageIds"/> 預留的識別碼，介面文字放在自己的資源檔。</item>
/// <item>在 Desktop 寫分頁的檢視（<c>UserControl</c>，資料內容就是分頁的 ViewModel）。</item>
/// <item>在自己的註冊方法中呼叫桌面程式的 <c>services.AddAiSettingsPage&lt;TPage, TView&gt;((provider, context) =&gt; new TPage(...))</c>；
/// 視窗以登錄的檢視型別建立分頁的內容，依 <see cref="AiSettingsPageIds.OrderOf"/> 排列。</item>
/// </list>
/// </remarks>
public interface IAiSettingsPage : INotifyPropertyChanged, IDisposable
{
    /// <summary>識別碼（<see cref="AiSettingsPageIds"/>）；<see cref="IAiSettingsLauncher.Open"/> 以它切換分頁，也是自動化識別碼的一部分。</summary>
    string Id { get; }

    /// <summary>分頁的標題。</summary>
    string Title { get; }

    /// <summary>視窗開啟時呼叫一次：讀取分頁需要的資料。失敗由分頁自己就地說明，這個工作不應以例外結束。</summary>
    Task LoadAsync();

    /// <summary>關閉視窗之前呼叫：有未儲存的變更時詢問；傳回可以離開。</summary>
    Task<bool> ConfirmLeaveAsync();
}

/// <summary>分頁從視窗取得的環境。</summary>
public sealed class AiSettingsPageContext
{
    private readonly Func<ConfirmationService?> _confirmations;
    private readonly Action<string> _showPage;

    /// <param name="confirmations">目前的確認對話框服務（視窗建立之後才設定）。</param>
    /// <param name="showPage">切到另一個分頁。</param>
    /// <param name="lifetime">視窗關閉時取消。</param>
    public AiSettingsPageContext(Func<ConfirmationService?> confirmations, Action<string> showPage, CancellationToken lifetime)
    {
        ArgumentNullException.ThrowIfNull(confirmations);
        ArgumentNullException.ThrowIfNull(showPage);
        _confirmations = confirmations;
        _showPage = showPage;
        Lifetime = lifetime;
    }

    /// <summary>顯示在 AI 管理視窗上的確認對話框；視窗還沒有承載時為 <see langword="null"/>。</summary>
    public ConfirmationService? Confirmations => _confirmations();

    /// <summary>視窗關閉時取消；分頁的讀取與寫入以它取消。</summary>
    public CancellationToken Lifetime { get; }

    /// <summary>切到另一個分頁（例如從「功能與預算」前往「供應者與模型」）。</summary>
    public void ShowPage(string id) => _showPage(id);
}

/// <summary>建立一個分頁。</summary>
public delegate IAiSettingsPage AiSettingsPageFactory(AiSettingsPageContext context);

/// <summary>
/// 內建分頁的共同部分：設定改變時轉到介面執行緒重新整理、一次只執行一個動作、非預期的失敗記錄並就地說明。
/// </summary>
public abstract class AiSettingsPage : ObservableObject, IAiSettingsPage
{
    private string? _message;
    private bool _busy;
    private bool _disposed;

    protected AiSettingsPage(AiSettingsServices services, AiSettingsPageContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        Services = services;
        Context = context;
        services.Settings.Changed += OnSettingsChanged;
    }

    public abstract string Id { get; }

    public abstract string Title { get; }

    /// <summary>分頁層級的就地說明（動作的結果或失敗）；下一個動作時清除。</summary>
    public string? Message
    {
        get => _message;
        protected set => SetProperty(ref _message, value);
    }

    protected AiSettingsServices Services { get; }

    protected AiSettingsPageContext Context { get; }

    protected bool IsDisposed => _disposed;

    /// <summary>目前的設定。</summary>
    protected AiSettings Current => Services.Settings.Current;

    public virtual Task LoadAsync()
    {
        Refresh(Current);
        return Task.CompletedTask;
    }

    public virtual Task<bool> ConfirmLeaveAsync() => Task.FromResult(true);

    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    /// <summary>以設定重新整理顯示的內容；在介面執行緒上呼叫。</summary>
    protected abstract void Refresh(AiSettings settings);

    /// <summary>取消設定的改變通知；衍生類別覆寫時要呼叫基底的實作。</summary>
    protected virtual void Dispose(bool disposing)
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (disposing)
        {
            Services.Settings.Changed -= OnSettingsChanged;
        }
    }

    /// <summary>詢問確認；沒有對話框服務時視為取消。</summary>
    protected async Task<bool> ConfirmAsync(string title, string message, string primary, bool destructive)
    {
        if (Context.Confirmations is not { } confirmations)
        {
            return false;
        }

        ConfirmationResult result = await confirmations.ConfirmAsync(new ConfirmationRequest(title, message, primary) { IsDestructive = destructive });
        return result.Choice == ConfirmationChoice.Primary;
    }

    /// <summary>一次只執行一個動作，執行中再要求的動作被忽略；非預期的失敗記錄並以 <see cref="Message"/> 說明。</summary>
    protected async Task RunAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_busy || _disposed)
        {
            return;
        }

        _busy = true;
        try
        {
            Message = null;
            await action();
        }
        catch (OperationCanceledException)
        {
            // 視窗關閉中
        }
#pragma warning disable CA1031 // 動作的非預期失敗不得讓應用程式結束；記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>以同步的設定寫入執行動作；失敗時記錄並就地說明。</summary>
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
        catch (KeyNotFoundException)
        {
            // 項目在別處被刪除了：重新整理之後就不會再出現
            Message = AiStrings.Get("Gone");
            Refresh(Current);
        }
#pragma warning disable CA1031 // 設定的寫入失敗（例如檔案被鎖住）不得讓應用程式結束；設定維持原狀，記錄並就地說明
        catch (Exception exception)
#pragma warning restore CA1031
        {
            Fail(exception);
            Refresh(Current);
        }
    }

    /// <summary>記錄非預期的失敗並以 <see cref="Message"/> 說明。</summary>
    protected void Fail(Exception exception)
    {
        Services.ReportFailure?.Invoke(exception);
        Message = AiStrings.Get("Failed");
    }

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => Services.Ui.Post(
        _ =>
        {
            if (!_disposed)
            {
                Refresh(Current);
            }
        },
        null);
}
