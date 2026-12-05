using System.Globalization;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sending;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace MailDesk.Infrastructure.Sending.Transport;

/// <summary>伺服器對一位收件者的 RCPT TO 的回覆。</summary>
/// <param name="Address">收件者的位址（信封中的值）。</param>
/// <param name="StatusCode">SMTP 的狀態碼，例如 250、550。</param>
/// <param name="ResponseText">伺服器的回應文字（狀態碼之後的部分）；可能含有位址。</param>
public sealed record RecipientReply(string Address, int StatusCode, string? ResponseText);

/// <summary>
/// 把一次 SMTP 提交的結果分類成提交結果：已接受、確定沒有寄出而可以重試、確定沒有寄出而不能重試、驗證被拒、結果不明。純函式。
/// </summary>
/// <remarks>
/// <para>
/// 伺服器明確的拒絕（<see cref="SmtpCommandException"/>）一定是確定沒有寄出，包含郵件內容送完之後的拒絕；
/// 暫時或永久只看狀態碼的第一位數：4xx 暫時、5xx 永久。MailKit 把 452 判為不可重試，所以不使用它的判斷。
/// </para>
/// <para>
/// 其他例外（斷線、逾時、取消、寫入失敗或任何未預期的例外）在郵件內容開始傳送之前是確定沒有寄出、可以重試；
/// 開始傳送之後無法確定伺服器有沒有收下，一律是結果不明，任何路徑都不自動重送。
/// </para>
/// <para>
/// 錯誤細節的原因是被拒的 SMTP 階段（<see cref="MailFromStage"/> 等）或連線錯誤的原因名稱；代碼是狀態碼加增強狀態碼。
/// 寫進寄送的伺服器回應文字一律先去掉位址。
/// </para>
/// </remarks>
public static partial class SmtpSubmissionClassifier
{
    /// <summary>EHLO 宣告的大小上限小於快照：沒有送出任何郵件命令。</summary>
    public const string SizeStage = "Size";

    /// <summary>MAIL FROM 被拒。</summary>
    public const string MailFromStage = "MailFrom";

    /// <summary>RCPT TO 被拒（一位以上的收件者）。</summary>
    public const string RcptToStage = "RcptTo";

    /// <summary>DATA 命令被拒（354 之前）。</summary>
    public const string DataStage = "Data";

    /// <summary>郵件內容送完之後被拒。</summary>
    public const string MessageDataStage = "MessageData";

    /// <summary>未預期的例外（程式或資料的問題，例如快照不存在）。</summary>
    public const string UnexpectedReason = "Unexpected";

    /// <summary>取代回應文字中的位址。</summary>
    public const string AddressPlaceholder = "<address>";

    /// <summary>Microsoft 停用了這個帳號的 SMTP 驗證時，535 回應的增強狀態碼。</summary>
    private const string SmtpAuthDisabledCode = "5.7.139";

    /// <summary>增強狀態碼中的「郵件太大」。</summary>
    private const string MessageTooBigCode = "5.3.4";

    /// <summary>伺服器接受了郵件。</summary>
    /// <param name="responseText">最終回應的文字（通常帶有佇列編號）；位址會被去掉。</param>
    public static SubmissionAccepted Accepted(string? responseText) => new(Redact(responseText));

    /// <summary>快照大於伺服器在 EHLO 宣告的上限：不送出任何郵件命令，結果是永久的「郵件太大」。</summary>
    /// <param name="size">快照的位元組數。</param>
    /// <param name="maxSize">伺服器宣告的上限。</param>
    public static SubmissionPermanentFailure TooLarge(long size, long maxSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxSize);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(size, maxSize);
        return new SubmissionPermanentFailure(
            SubmissionAttentionReason.MessageTooLarge,
            new SubmissionError(nameof(MailErrorCategory.Policy), SizeStage, string.Create(CultureInfo.InvariantCulture, $"SIZE {maxSize}")),
            [],
            null);
    }

    /// <summary>分類提交途中擲出的例外。</summary>
    /// <param name="exception">
    /// 擲出的例外：建立連線與驗證的失敗是 <see cref="MailErrorException"/>（內部例外是 MailKit 原本的例外）；
    /// 寄送的失敗是 MailKit 的例外；其他是未預期的例外。
    /// </param>
    /// <param name="contentStarted">郵件內容已開始傳送（傳送進度回報過）。</param>
    /// <param name="recipientReplies">目前為止收到的 RCPT TO 回覆，依送出的順序；沒有送出 RCPT TO 時是空的。</param>
    public static SubmissionResult Classify(Exception exception, bool contentStarted, IReadOnlyList<RecipientReply> recipientReplies)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(recipientReplies);
        return exception switch
        {
            MailErrorException connection => FromConnection(connection),
            SmtpCommandException command => FromCommand(command, recipientReplies),
            _ when contentStarted => new SubmissionOutcomeUnknown(Interrupted(exception)),
            _ => new SubmissionRetryableFailure(Interrupted(exception)),
        };
    }

    /// <summary>
    /// 去掉文字中的位址（換成 <see cref="AddressPlaceholder"/>），供寫進寄送的錯誤欄位與顯示；
    /// 日誌一律不記錄回應文字。<see langword="null"/> 或空白時傳回 <see langword="null"/>。
    /// </summary>
    public static string? Redact(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : AddressPattern().Replace(text.Trim(), AddressPlaceholder);

    /// <summary>狀態碼與增強狀態碼，例如 <c>550 5.1.1</c>；回應文字不是以增強狀態碼開頭時只有狀態碼。</summary>
    public static string StatusCode(int statusCode, string? responseText) =>
        EnhancedCode(responseText) is { } enhanced
            ? string.Create(CultureInfo.InvariantCulture, $"{statusCode} {enhanced}")
            : statusCode.ToString(CultureInfo.InvariantCulture);

    /// <summary>回應文字開頭的增強狀態碼（例如 <c>5.1.1</c>）；沒有時為 <see langword="null"/>。</summary>
    public static string? EnhancedCode(string? responseText)
    {
        if (responseText is null)
        {
            return null;
        }

        Match match = EnhancedCodePattern().Match(responseText);
        return match.Success ? match.Value : null;
    }

    /// <summary>
    /// 建立連線與驗證的失敗：憑證不受信任、驗證被拒（Microsoft 停用 SMTP 驗證是永久的特有原因）、沒有可用的驗證方式、
    /// 歡迎訊息或 EHLO 的永久拒絕、取得憑證的失敗，其餘（網路、伺服器暫時無法服務、TLS 交握）都可以重試。
    /// </summary>
    private static SubmissionResult FromConnection(MailErrorException exception)
    {
        MailError mailError = exception.Error;
        SmtpCommandException? command = CommandOf(exception.InnerException);
        var error = new SubmissionError(
            mailError.Category.ToString(),
            mailError.Reason.ToString(),
            command is null ? mailError.Diagnostic : StatusCode((int)command.StatusCode, command.ResponseText));
        string? response = Redact(command?.ResponseText);
        return mailError.Reason switch
        {
            MailErrorReason.CertificateUntrusted => Permanent(SubmissionAttentionReason.CertificateUntrusted, error, null),
            MailErrorReason.CredentialRejected when command is not null && (int)command.StatusCode == 535 && EnhancedCode(command.ResponseText) == SmtpAuthDisabledCode =>
                Permanent(
                    SubmissionAttentionReason.AuthenticationMethodDisabled,
                    error with { Category = nameof(MailErrorCategory.Policy), Reason = nameof(MailErrorReason.ProtocolDisabled) },
                    response),
            MailErrorReason.CredentialRejected
                or MailErrorReason.AuthorizationRevoked
                or MailErrorReason.SecretUndecryptable
                or MailErrorReason.SecretMissing
                or MailErrorReason.ClientRegistrationInvalid
                or MailErrorReason.AuthorizationDenied
                or MailErrorReason.AppPasswordRequired
                or MailErrorReason.ScopeNotGranted => new SubmissionAuthenticationFailure(error),
            MailErrorReason.ProtocolDisabled => Permanent(SubmissionAttentionReason.AuthenticationMethodDisabled, error, response),

            // 驗證時的 530（要求先加密或不接受這種驗證）與歡迎訊息、EHLO 的永久拒絕
            MailErrorReason.AccessBlocked when exception.InnerException is AuthenticationException =>
                Permanent(SubmissionAttentionReason.AuthenticationMethodDisabled, error, response),
            MailErrorReason.AccessBlocked => Permanent(SubmissionAttentionReason.ServerRejected, error, response),
            _ => new SubmissionRetryableFailure(error),
        };
    }

    /// <summary>寄送中伺服器明確的拒絕：一定沒有寄出，暫時或永久依狀態碼的第一位數。</summary>
    private static SubmissionResult FromCommand(SmtpCommandException exception, IReadOnlyList<RecipientReply> replies)
    {
        int status = (int)exception.StatusCode;
        if (exception.Command == SmtpCommand.RcptTo)
        {
            return FromRecipients(exception, replies);
        }

        string stage = exception.Command switch
        {
            SmtpCommand.MailFrom => MailFromStage,
            SmtpCommand.Data => DataStage,
            SmtpCommand.MessageData => MessageDataStage,
            _ => exception.Command.ToString(),
        };
        bool permanent = status / 100 == 5;
        var error = new SubmissionError(CategoryOf(permanent), stage, StatusCode(status, exception.ResponseText));
        if (!permanent)
        {
            return new SubmissionRetryableFailure(error);
        }

        SubmissionAttentionReason reason = status == 552 || EnhancedCode(exception.ResponseText) == MessageTooBigCode
            ? SubmissionAttentionReason.MessageTooLarge
            : exception.Command == SmtpCommand.MailFrom ? SubmissionAttentionReason.SenderRejected : SubmissionAttentionReason.ServerRejected;
        return Permanent(reason, error, Redact(exception.ResponseText));
    }

    /// <summary>
    /// 收件者被拒：任何一位永久被拒時是永久失敗，列出每一位被拒的收件者（含暫時被拒的）與原因；只有暫時被拒時可以重試。
    /// </summary>
    private static SubmissionResult FromRecipients(SmtpCommandException exception, IReadOnlyList<RecipientReply> replies)
    {
        List<RecipientReply> rejected = [.. replies.Where(reply => reply.StatusCode >= 400)];
        if (rejected.Count == 0 && exception.Mailbox is { } mailbox)
        {
            rejected.Add(new RecipientReply(mailbox.Address, (int)exception.StatusCode, exception.ResponseText));
        }

        RecipientReply? first = rejected.FirstOrDefault(reply => reply.StatusCode / 100 == 5) ?? rejected.FirstOrDefault();
        int status = first?.StatusCode ?? (int)exception.StatusCode;
        bool permanent = status / 100 == 5;
        var error = new SubmissionError(CategoryOf(permanent), RcptToStage, StatusCode(status, first?.ResponseText));
        if (!permanent)
        {
            return new SubmissionRetryableFailure(error);
        }

        RejectedRecipient[] recipients =
        [
            .. rejected.Select(reply => new RejectedRecipient(reply.Address, StatusCode(reply.StatusCode, reply.ResponseText), Redact(reply.ResponseText))),
        ];
        return new SubmissionPermanentFailure(SubmissionAttentionReason.RecipientsRejected, error, recipients, null);
    }

    /// <summary>沒有伺服器回覆的失敗：斷線、逾時、取消、寫入失敗或未預期的例外。</summary>
    private static SubmissionError Interrupted(Exception exception)
    {
        MailError? error = exception switch
        {
            SmtpProtocolException { ErrorType: ProtocolErrorType.UnexpectedDisconnect or ProtocolErrorType.ServerDisconnected } protocol =>
                new MailError(MailErrorReason.ConnectionLost, $"{protocol.Command} disconnected"),
            SmtpProtocolException protocol => new MailError(MailErrorReason.UnexpectedResponse, $"{protocol.Command} unreadable response"),
            TimeoutException => new MailError(MailErrorReason.TimedOut, "SEND timed out"),
            OperationCanceledException => new MailError(MailErrorReason.TimedOut, "SEND deadline"),
            ServiceNotConnectedException => new MailError(MailErrorReason.ConnectionLost, "SEND not connected"),
            SocketException or IOException => new MailError(MailErrorReason.ConnectionLost, "SEND connection error"),
            _ => null,
        };
        return error is null
            ? new SubmissionError(null, UnexpectedReason, exception.GetType().Name)
            : SubmissionError.From(error);
    }

    private static SubmissionPermanentFailure Permanent(SubmissionAttentionReason reason, SubmissionError error, string? response) =>
        new(reason, error, [], response);

    /// <summary>以 MailKit 的分類：伺服器拒絕的 5xx 是政策、4xx 是伺服器。</summary>
    private static string CategoryOf(bool permanent) => permanent ? nameof(MailErrorCategory.Policy) : nameof(MailErrorCategory.Server);

    /// <summary>連線失敗的內部例外中的伺服器回覆：歡迎訊息、EHLO 直接是它，驗證被拒包在 <see cref="AuthenticationException"/> 中。</summary>
    private static SmtpCommandException? CommandOf(Exception? inner) => inner switch
    {
        SmtpCommandException command => command,
        AuthenticationException { InnerException: SmtpCommandException command } => command,
        _ => null,
    };

    [GeneratedRegex(@"^[245]\.\d{1,3}\.\d{1,3}(?=\s|$)", RegexOptions.CultureInvariant)]
    private static partial Regex EnhancedCodePattern();

    [GeneratedRegex(@"[^\s<>""'()\[\],;:]+@[^\s<>""'()\[\],;:]+", RegexOptions.CultureInvariant)]
    private static partial Regex AddressPattern();
}
