using MailDesk.Core.Ai;

namespace MailDesk.Presentation.Ai;

/// <summary>
/// 外傳同意的對話框：端點的主機、模型、這次要送出的內容種類與「郵件內容會送到這個服務」，以及「允許」與「取消」。
/// 預設是取消：對話框被關閉、視窗關閉或沒有回答都等於取消。
/// </summary>
public sealed class AiConsentDialogViewModel
{
    public AiConsentDialogViewModel(AiConsentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Request = request;
        Title = AiStrings.Format("Consent.Title", request.ProviderName);
        EndpointText = AiStrings.Format("Consent.Endpoint", request.Host);
        ModelText = string.Equals(request.ModelDisplayName, request.ModelId, StringComparison.Ordinal)
            ? AiStrings.Format("Consent.Model", request.ModelId)
            : AiStrings.Format("Consent.Model.Named", request.ModelDisplayName, request.ModelId);
        ContentText = AiStrings.Format("Consent.Content", AiText.Content(request.Content));
        WarningText = AiStrings.Get("Consent.Warning");
        RememberText = AiStrings.Get(request.EachSend ? "Consent.EachSend" : "Consent.Remember");
        Message = string.Join("\n", EndpointText, ModelText, ContentText, string.Empty, WarningText, RememberText);
    }

    /// <summary>閘道的詢問。</summary>
    public AiConsentRequest Request { get; }

    /// <summary>標題，例如「要把內容送到「Claude」嗎？」。</summary>
    public string Title { get; }

    /// <summary>「端點：api.example.com」。</summary>
    public string EndpointText { get; }

    /// <summary>「模型：顯示名稱（模型識別碼）」。</summary>
    public string ModelText { get; }

    /// <summary>「這次會送出：…」。</summary>
    public string ContentText { get; }

    /// <summary>「郵件內容會送到這個服務。…」。</summary>
    public string WarningText { get; }

    /// <summary>允許之後會不會記住（每次送出前確認的供應者每次都問）。</summary>
    public string RememberText { get; }

    /// <summary>以上各段組成的內文（給只能顯示文字的對話框）。</summary>
    public string Message { get; }

    public string AllowText { get; } = AiStrings.Get("Consent.Allow");

    public string CancelText { get; } = AiStrings.Get("Consent.Cancel");

    /// <summary>使用者的選擇；沒有回答時是取消。</summary>
    public AiConsentDecision Decision { get; private set; } = AiConsentDecision.Cancel;

    /// <summary>使用者選擇了「允許」或「取消」。</summary>
    public bool IsDecided { get; private set; }

    /// <summary>使用者選擇「允許」。</summary>
    public void Allow() => Decide(AiConsentDecision.Allow);

    /// <summary>使用者選擇「取消」（包含 Esc 與關閉對話框）。</summary>
    public void Cancel() => Decide(AiConsentDecision.Cancel);

    private void Decide(AiConsentDecision decision)
    {
        if (!IsDecided)
        {
            Decision = decision;
            IsDecided = true;
        }
    }
}

/// <summary>顯示外傳同意的對話框，由桌面程式實作。</summary>
public interface IAiConsentPresenter
{
    /// <summary>
    /// 在觸發的視窗（作用中的視窗，沒有時是主視窗）上顯示對話框，直到使用者以 <see cref="AiConsentDialogViewModel.Allow"/> 或
    /// <see cref="AiConsentDialogViewModel.Cancel"/> 決定，或對話框被關閉（等於取消）。只會在介面執行緒上被呼叫。
    /// </summary>
    /// <param name="dialog">對話框的內容與結果。</param>
    /// <param name="cancellationToken">任務被取消時取消：關閉對話框並以 <see cref="OperationCanceledException"/> 結束。</param>
    Task ShowAsync(AiConsentDialogViewModel dialog, CancellationToken cancellationToken);
}

/// <summary>
/// <see cref="IAiConsentPrompt"/> 的實作：在介面執行緒上建立對話框並交給 <see cref="IAiConsentPresenter"/> 顯示，傳回使用者的選擇。
/// 閘道一次只詢問一個；詢問失敗（例如沒有可以顯示的視窗）時例外交回閘道，閘道把它當成取消，不送出任何內容。
/// </summary>
public sealed class AiConsentPrompt : IAiConsentPrompt
{
    private readonly IAiConsentPresenter _presenter;
    private readonly SynchronizationContext _ui;

    /// <param name="presenter">顯示對話框。</param>
    /// <param name="ui">介面執行緒的同步內容。</param>
    public AiConsentPrompt(IAiConsentPresenter presenter, SynchronizationContext ui)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        ArgumentNullException.ThrowIfNull(ui);
        _presenter = presenter;
        _ui = ui;
    }

    public Task<AiConsentDecision> RequestAsync(AiConsentRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (cancellationToken.IsCancellationRequested)
        {
            return Task.FromCanceled<AiConsentDecision>(cancellationToken);
        }

        var decided = new TaskCompletionSource<AiConsentDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ui.Post(_ => _ = ShowAsync(request, decided, cancellationToken), null);
        return decided.Task;
    }

    private async Task ShowAsync(AiConsentRequest request, TaskCompletionSource<AiConsentDecision> decided, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // 文字在介面執行緒上建立，使用介面的文化
            var dialog = new AiConsentDialogViewModel(request);
            await _presenter.ShowAsync(dialog, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            decided.TrySetResult(dialog.Decision);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            decided.TrySetCanceled(cancellationToken);
        }
#pragma warning disable CA1031 // 失敗交回閘道（閘道當成取消並記錄），不得成為介面執行緒上未觀察的例外
        catch (Exception exception)
#pragma warning restore CA1031
        {
            decided.TrySetException(exception);
        }
    }
}
