using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Accounts;

/// <summary>
/// 以同步與寄信使用的連線建立做登入檢查：收信連線、驗證、列出資料夾並確認有收件匣（使用標籤的帳號另確認有所有郵件）後登出；
/// 寄信連線、EHLO、驗證後結束連線，不送出 MAIL、RCPT、DATA。每個步驟的逾時 30 秒，以 <see cref="TimeProvider"/> 計時。
/// </summary>
public sealed partial class MailSignInCheck : ISignInCheck
{
    /// <summary>每個步驟（連線與驗證、列出資料夾、登出或結束連線）的逾時。</summary>
    public static readonly TimeSpan StepTimeout = TimeSpan.FromSeconds(30);

    private readonly ImapConnector _imap;
    private readonly SmtpConnector _smtp;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    public MailSignInCheck(ImapConnector imap, SmtpConnector smtp, TimeProvider time, ILogger<MailSignInCheck> logger)
    {
        ArgumentNullException.ThrowIfNull(imap);
        ArgumentNullException.ThrowIfNull(smtp);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _imap = imap;
        _smtp = smtp;
        _time = time;
        _logger = logger;
    }

    public async Task<SignInCheckResult> CheckAsync(AccountConnectionSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Task<ServerSignInCheck> incoming = CheckServerAsync(MailService.Incoming, ct => CheckIncomingAsync(settings, ct), cancellationToken);
        Task<ServerSignInCheck> outgoing = CheckServerAsync(MailService.Outgoing, ct => CheckOutgoingAsync(settings, ct), cancellationToken);
        await Task.WhenAll(incoming, outgoing);
        return new SignInCheckResult(await incoming, await outgoing);
    }

    private async Task<ServerSignInCheck> CheckServerAsync(MailService service, Func<CancellationToken, Task> check, CancellationToken cancellationToken)
    {
        try
        {
            await check(cancellationToken);
            CheckSucceeded(_logger, service);
            return new ServerSignInCheck(service, null);
        }
        catch (MailErrorException exception)
        {
            CheckFailed(_logger, service, exception.Error.Category, exception.Error.Reason, exception.Error.Diagnostic);
            return new ServerSignInCheck(service, exception.Error);
        }
    }

    private async Task CheckIncomingAsync(AccountConnectionSettings settings, CancellationToken cancellationToken)
    {
        await using ImapSession session = await StepAsync(ct => _imap.ConnectAsync(settings, ct), cancellationToken);
        FolderListing listing = await StepAsync(session.ListFoldersAsync, cancellationToken);
        if (!listing.Folders.Any(folder => folder.Role == CollectionRole.Inbox))
        {
            throw new MailErrorException(new MailError(MailErrorReason.FolderMissing, "inbox"));
        }

        if (listing.UsesLabels && !listing.Folders.Any(folder => folder.Role == CollectionRole.All))
        {
            throw new MailErrorException(new MailError(MailErrorReason.FolderMissing, "all-mail"));
        }

        // 登出不擲出例外：連線已經不能用時直接關閉，檢查的結論不受影響
        await StepAsync(
            async ct =>
            {
                await session.LogoutAsync(ct);
                return true;
            },
            cancellationToken);
    }

    private async Task CheckOutgoingAsync(AccountConnectionSettings settings, CancellationToken cancellationToken)
    {
        await using SmtpSession session = await StepAsync(ct => _smtp.ConnectAsync(settings, ct), cancellationToken);
        await StepAsync(
            async ct =>
            {
                await session.DisconnectAsync(ct);
                return true;
            },
            cancellationToken);
    }

    /// <summary>以逾時執行一個步驟；逾時（而不是使用者取消）時以網路類的逾時失敗。</summary>
    private async Task<T> StepAsync<T>(Func<CancellationToken, Task<T>> step, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(StepTimeout, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            return await step(linked.Token);
        }
        catch (OperationCanceledException exception) when (timeout.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new MailErrorException(new MailError(MailErrorReason.TimedOut, "sign-in-check-step"), exception);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-in check of the {Service} server succeeded")]
    private static partial void CheckSucceeded(ILogger logger, MailService service);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sign-in check of the {Service} server failed: {Category}/{Reason} ({Diagnostic})")]
    private static partial void CheckFailed(ILogger logger, MailService service, MailErrorCategory category, MailErrorReason reason, string? diagnostic);
}
