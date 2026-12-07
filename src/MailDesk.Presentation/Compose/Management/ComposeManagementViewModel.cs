using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Localization;

namespace MailDesk.Presentation.Compose.Management;

/// <summary>管理介面的頁。</summary>
public enum ComposeManagementPage
{
    Identities,
    Signatures,
    Templates,
}

/// <summary>
/// 寄件身分、簽名與範本的管理介面（三頁），由獨立的管理視窗承載；設定中心以連結開啟它，不重複放這三頁。
/// </summary>
/// <remarks>
/// 以 <see cref="LoadAsync"/> 讀取三頁的資料；身分、簽名與範本在別處改變時（例如另一個管理視窗、撰寫檢視）自動重新讀取清單。
/// 不再使用時呼叫 <see cref="Dispose"/> 取消訂閱。所有成員只能在介面執行緒上使用。
/// </remarks>
public sealed class ComposeManagementViewModel : ObservableObject, IDisposable
{
    private readonly StringTable _text = ComposeManagementStrings.Table;
    private readonly ComposeManagementServices _services;
    private ComposeManagementPage _page;
    private bool _disposed;

    /// <param name="services">服務。</param>
    public ComposeManagementViewModel(ComposeManagementServices services)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        Identities = new IdentitiesPageViewModel(services, () => Confirmations);
        Signatures = new SignaturesPageViewModel(services, () => Confirmations);
        Templates = new TemplatesPageViewModel(services, () => Confirmations);
        services.Identities.Changed += OnIdentitiesChanged;
        services.Signatures.Changed += OnSignaturesChanged;
        services.Templates.Changed += OnTemplatesChanged;
    }

    public IdentitiesPageViewModel Identities { get; }

    public SignaturesPageViewModel Signatures { get; }

    public TemplatesPageViewModel Templates { get; }

    /// <summary>目前的頁。</summary>
    public ComposeManagementPage Page
    {
        get => _page;
        set => SetProperty(ref _page, value);
    }

    /// <summary>確認對話框（刪除、放棄未保存的修改）；由承載者設定為顯示在它所在視窗上的服務。</summary>
    public ConfirmationService? Confirmations { get; set; }

    public string Title => _text["Title"];

    public string IdentitiesTitle => _text["Identities.Title"];

    public string SignaturesTitle => _text["Signatures.Title"];

    public string TemplatesTitle => _text["Templates.Title"];

    /// <summary>讀取三頁的資料；<paramref name="account"/> 指定時寄件身分頁選取該帳號的第一個身分。</summary>
    public async Task LoadAsync(AccountId? account = null)
    {
        await Identities.LoadAsync(account).ConfigureAwait(true);
        await Signatures.LoadAsync().ConfigureAwait(true);
        await Templates.LoadAsync().ConfigureAwait(true);
    }

    /// <summary>有未保存的修改時逐頁確認放棄（關閉前呼叫）；傳回可以關閉。</summary>
    public async Task<bool> ConfirmCloseAsync() =>
        await Identities.ConfirmDiscardAsync().ConfigureAwait(true)
        && await Signatures.ConfirmDiscardAsync().ConfigureAwait(true)
        && await Templates.ConfirmDiscardAsync().ConfigureAwait(true);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _services.Identities.Changed -= OnIdentitiesChanged;
        _services.Signatures.Changed -= OnSignaturesChanged;
        _services.Templates.Changed -= OnTemplatesChanged;
        Signatures.DetachEditor();
        Templates.DetachEditor();
    }

    private void OnIdentitiesChanged(object? sender, EventArgs e) => Post(Identities.RefreshAsync);

    private void OnSignaturesChanged(object? sender, EventArgs e)
    {
        Post(Signatures.RefreshListAsync);
        Post(Identities.RefreshSignaturesAsync);
    }

    private void OnTemplatesChanged(object? sender, EventArgs e) => Post(Templates.RefreshListAsync);

    private void Post(Func<Task> work) => _services.Ui.Post(_ => _ = RunAsync(work), null);

    private async Task RunAsync(Func<Task> work)
    {
        if (_disposed)
        {
            return;
        }

        try
        {
            await work().ConfigureAwait(true);
        }
#pragma warning disable CA1031 // 背景工作的失敗不得讓應用程式結束；交給記錄後繼續
        catch (Exception exception)
        {
            _services.ReportFailure?.Invoke(exception);
        }
#pragma warning restore CA1031
    }
}
