using MailDesk.Core.Ai;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 外傳的同意：本機端點不需要；遠端供應者沒有有效的同意、或設了「每次送出前確認」時經由 <see cref="IAiConsentPrompt"/> 詢問。
/// 一次只詢問一個，取得詢問的機會之後再檢查一次，所以同時開始的任務不會重複詢問同一件事。
/// 允許時記住同意（供應者、端點來源、金鑰的參照與時間），並傳回這次執行專用的同意；拒絕或詢問失敗時是「資料政策尚未同意」。
/// </summary>
internal sealed partial class AiConsentCoordinator : IDisposable
{
    private readonly IAiSettingsService _settings;
    private readonly IAiConsentPrompt _prompt;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public AiConsentCoordinator(IAiSettingsService settings, IAiConsentPrompt prompt, ILogger logger)
    {
        _settings = settings;
        _prompt = prompt;
        _logger = logger;
    }

    public void Dispose() => _gate.Dispose();

    /// <exception cref="OperationCanceledException">執行在詢問期間被取消。</exception>
    public async Task<(AiConsentAllowance? Allowance, AiFailure? Failure)> EnsureAsync(AiCallTarget target, AiOutboundContent content, CancellationToken cancellationToken)
    {
        if (target.Endpoint.IsLoopback)
        {
            return (null, null);
        }

        if (Evaluate(target) is { } settled)
        {
            return settled;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Evaluate(target) is { } decided)
            {
                return decided;
            }

            AiProviderSettings provider = _settings.Current.FindProvider(target.Provider.Id)!;
            var request = new AiConsentRequest(
                provider.Id,
                provider.Name,
                target.Endpoint.Host,
                target.Profile.ModelId,
                target.Profile.DisplayName,
                target.Action,
                content,
                provider.ConfirmEachSend);
            AiConsentDecision decision;
            try
            {
                decision = await _prompt.RequestAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
#pragma warning disable CA1031 // 詢問失敗等於沒有同意：不送出，任務帶原因失敗
            catch (Exception exception)
#pragma warning restore CA1031
            {
                PromptFailed(_logger, exception.GetType().Name, provider.Id.Value);
                decision = AiConsentDecision.Cancel;
            }

            if (decision != AiConsentDecision.Allow)
            {
                ConsentDeclined(_logger, provider.Id.Value);
                return (null, new AiFailure(AiFailureReason.ConsentRequired));
            }

            // 詢問期間端點或金鑰被改變了：使用者同意的不是現在的設定，不記住也不送出
            AiProviderSettings? now = _settings.Current.FindProvider(provider.Id);
            if (now?.Endpoint is not { } endpoint || !string.Equals(endpoint.Origin, target.Endpoint.Origin, StringComparison.Ordinal) || now.ApiKey != provider.ApiKey)
            {
                return (null, new AiFailure(AiFailureReason.ConsentRequired));
            }

            try
            {
                _settings.GrantConsent(provider.Id);
            }
#pragma warning disable CA1031 // 記不住同意只影響之後的執行；這次的執行已經得到使用者的允許
            catch (Exception exception)
#pragma warning restore CA1031
            {
                ConsentNotSaved(_logger, exception.GetType().Name, provider.Id.Value);
            }

            return (new AiConsentAllowance(target.Endpoint.Origin, provider.ApiKey), null);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>不需要詢問就能決定時傳回結果；需要詢問時為 <see langword="null"/>。</summary>
    private (AiConsentAllowance?, AiFailure?)? Evaluate(AiCallTarget target)
    {
        AiProviderSettings? provider = _settings.Current.FindProvider(target.Provider.Id);
        if (provider?.Endpoint is not { } endpoint || !string.Equals(endpoint.Origin, target.Endpoint.Origin, StringComparison.Ordinal))
        {
            return (null, new AiFailure(AiFailureReason.NotConfigured));
        }

        return !provider.ConfirmEachSend && provider.HasValidConsent ? (null, null) : null;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI consent prompt failed with {ExceptionType} for provider {Provider}; nothing is sent")]
    private static partial void PromptFailed(ILogger logger, string exceptionType, string provider);

    [LoggerMessage(Level = LogLevel.Information, Message = "The user did not allow sending content to AI provider {Provider}")]
    private static partial void ConsentDeclined(ILogger logger, string provider);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The AI consent for provider {Provider} could not be saved ({ExceptionType}); it is asked again next time")]
    private static partial void ConsentNotSaved(ILogger logger, string exceptionType, string provider);
}
