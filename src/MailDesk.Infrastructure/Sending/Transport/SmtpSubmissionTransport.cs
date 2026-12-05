using System.Globalization;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Mime.Composing;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Storage.Content;
using MailKit;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace MailDesk.Infrastructure.Sending.Transport;

/// <summary>
/// 以 SMTP 提交一筆寄送：從內容檔案區讀出快照並解析（每次提交各自解析，不共用物件），以帳號的寄信設定連線與驗證
/// （EHLO 名稱固定、不送出電腦名稱），EHLO 之後比較伺服器宣告的大小上限，以明確的信封與「全有或全無」的請求送出，
/// 依傳送進度判斷郵件內容是否已開始傳送，最後依 <see cref="SmtpSubmissionClassifier"/> 分類結果並登出。
/// </summary>
/// <remarks>
/// 期限：連線 30 秒、每個命令 60 秒（連線的設定）；整個寄送（信封、內容與最終回覆）依快照大小每 1 MB 60 秒、最少 120 秒。
/// 日誌只記錄寄送識別碼、帳號、階段、結果分類、狀態碼與耗時，不記錄位址、主旨與伺服器的回應文字。
/// </remarks>
public sealed partial class SmtpSubmissionTransport : ISubmissionTransport
{
    /// <summary>整個寄送的最短期限。</summary>
    public static readonly TimeSpan MinimumSendTimeout = TimeSpan.FromSeconds(120);

    /// <summary>整個寄送的期限每 1 MB 快照增加的時間。</summary>
    public static readonly TimeSpan SendTimeoutPerMegabyte = TimeSpan.FromSeconds(60);

    private const long Megabyte = 1024 * 1024;

    private readonly SmtpConnector _connector;
    private readonly ContentStore _content;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;

    /// <param name="connector">建立已驗證的連線。</param>
    /// <param name="content">快照所在的內容檔案區。</param>
    /// <param name="timeProvider">整個寄送的期限與耗時。</param>
    /// <param name="logger">日誌。</param>
    public SmtpSubmissionTransport(SmtpConnector connector, ContentStore content, TimeProvider timeProvider, ILogger<SmtpSubmissionTransport> logger)
    {
        ArgumentNullException.ThrowIfNull(connector);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(logger);
        _connector = connector;
        _content = content;
        _time = timeProvider;
        _logger = logger;
    }

    /// <summary>整個寄送的期限：快照大小每 1 MB（不足 1 MB 以 1 MB 計）60 秒，最少 120 秒。</summary>
    /// <param name="size">快照的位元組數。</param>
    public static TimeSpan SendTimeout(long size)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(size);
        long megabytes = (size + Megabyte - 1) / Megabyte;
        TimeSpan bySize = SendTimeoutPerMegabyte * megabytes;
        return bySize > MinimumSendTimeout ? bySize : MinimumSendTimeout;
    }

    public async Task<SubmissionResult> SubmitAsync(SubmissionTicket ticket, AccountConnectionSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        ArgumentNullException.ThrowIfNull(settings);
        long started = _time.GetTimestamp();
        var progress = new ContentProgress();
        AllOrNothingRequest? request = null;
        SubmissionStage stage = SubmissionStage.LoadSnapshot;
        SubmissionResult result;
        try
        {
            MimeMessage message = LoadSnapshot(ticket, cancellationToken);
            stage = SubmissionStage.Connect;
            SmtpSession session = await _connector.ConnectAsync(settings, cancellationToken);
            await using (session)
            {
                stage = SubmissionStage.Send;
                if (session.MaxSize is long maxSize && ticket.Size > maxSize)
                {
                    stage = SubmissionStage.SizeCheck;
                    result = SmtpSubmissionClassifier.TooLarge(ticket.Size, maxSize);
                }
                else
                {
                    request = new AllOrNothingRequest(message, ticket.Envelope) { TransferProgress = progress };
                    using var deadline = new CancellationTokenSource(SendTimeout(ticket.Size), _time);
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
                    SendResult sent = await session.SendAsync(CanonicalMime.CreateFormatOptions(), request, linked.Token);
                    result = SmtpSubmissionClassifier.Accepted(sent.ResponseText);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Aborted(_logger, ticket.Id.Value, ticket.Account.Value, stage, progress.Started, _time.GetElapsedTime(started).TotalMilliseconds);
            throw;
        }
#pragma warning disable CA1031 // 任何失敗都要分類成提交的結果：內容開始傳送之後的未預期例外也必須是結果不明，不能讓寄送停在提交中
        catch (Exception exception)
#pragma warning restore CA1031
        {
            result = SmtpSubmissionClassifier.Classify(exception, progress.Started, request?.Replies ?? []);
            if (result is SubmissionRetryableFailure or SubmissionOutcomeUnknown && exception is not MailErrorException)
            {
                string errorKind = exception.GetType().Name;
                SendInterrupted(_logger, ticket.Id.Value, stage, errorKind, progress.Started);
            }
        }

        SubmissionError? error = ErrorOf(result);
        string outcome = result.GetType().Name;
        double elapsed = _time.GetElapsedTime(started).TotalMilliseconds;
        Completed(_logger, ticket.Id.Value, ticket.Account.Value, ticket.Attempt, stage, outcome, error?.Category, error?.Reason, error?.Code, elapsed);
        return result;
    }

    private MimeMessage LoadSnapshot(SubmissionTicket ticket, CancellationToken cancellationToken)
    {
        if (!_content.TryOpenRead(ticket.Content, out Stream? stream))
        {
            throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"The snapshot of submission {ticket.Id.Value} is missing from the content store."));
        }

        using (stream)
        {
            return MimeMessage.Load(stream, cancellationToken);
        }
    }

    private static SubmissionError? ErrorOf(SubmissionResult result) => result switch
    {
        SubmissionRetryableFailure retryable => retryable.Error,
        SubmissionPermanentFailure permanent => permanent.Error,
        SubmissionAuthenticationFailure authentication => authentication.Error,
        SubmissionOutcomeUnknown unknown => unknown.Error,
        _ => null,
    };

    [LoggerMessage(Level = LogLevel.Information, Message = "Submission {SubmissionId} of account {AccountId} (attempt {Attempt}) ended at {Stage}: {Outcome} {Category}/{Reason} ({Code}) in {ElapsedMs:F0} ms")]
    private static partial void Completed(
        ILogger logger,
        long submissionId,
        long accountId,
        int attempt,
        SubmissionStage stage,
        string outcome,
        string? category,
        string? reason,
        string? code,
        double elapsedMs);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Submission {SubmissionId} was interrupted at {Stage} by {ErrorKind}; content started: {ContentStarted}")]
    private static partial void SendInterrupted(ILogger logger, long submissionId, SubmissionStage stage, string errorKind, bool contentStarted);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Submission {SubmissionId} of account {AccountId} was aborted at {Stage} because the application is closing; content started: {ContentStarted}; {ElapsedMs:F0} ms")]
    private static partial void Aborted(ILogger logger, long submissionId, long accountId, SubmissionStage stage, bool contentStarted, double elapsedMs);

    /// <summary>提交進行到的階段，只供日誌。</summary>
    private enum SubmissionStage
    {
        LoadSnapshot,
        Connect,
        SizeCheck,
        Send,
    }

    /// <summary>郵件內容的傳送進度：只要回報過一次，內容就已開始傳送。</summary>
    private sealed class ContentProgress : ITransferProgress
    {
        private int _reports;

        public bool Started => Volatile.Read(ref _reports) > 0;

        public void Report(long bytesTransferred, long totalSize) => Interlocked.Increment(ref _reports);

        public void Report(long bytesTransferred) => Interlocked.Increment(ref _reports);
    }

    /// <summary>
    /// 全有或全無的寄送請求：收集每一位收件者的回覆，全部回覆之後只要有一位被拒，就在 DATA 之前擲出
    /// <see cref="SmtpCommandException"/> 中止（MailKit 照樣送出 RSET、不送 DATA），所以伺服器不會只寄給部分收件者。
    /// 回呼在 DATA 之前依序呼叫，有沒有 PIPELINING 都一樣。
    /// </summary>
    private sealed class AllOrNothingRequest : SmtpSendRequest
    {
        private readonly int _expected;
        private readonly List<RecipientReply> _replies = [];

        public AllOrNothingRequest(MimeMessage message, SubmissionEnvelope envelope)
            : base(message, new MailboxAddress(string.Empty, envelope.From), envelope.Recipients.Select(address => new MailboxAddress(string.Empty, address)))
        {
            _expected = envelope.Recipients.Count;
        }

        public IReadOnlyList<RecipientReply> Replies => _replies;

        public override void OnRecipientAccepted(MailboxAddress recipient, SmtpResponse response) => Record(recipient, response);

        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) => Record(recipient, response);

        private void Record(MailboxAddress recipient, SmtpResponse response)
        {
            _replies.Add(new RecipientReply(recipient.Address, (int)response.StatusCode, response.ResponseText));
            if (_replies.Count < _expected)
            {
                return;
            }

            RecipientReply? rejected = _replies.FirstOrDefault(reply => reply.StatusCode >= 400);
            if (rejected is not null)
            {
                throw new SmtpCommandException(
                    SmtpErrorCode.RecipientNotAccepted,
                    SmtpCommand.RcptTo,
                    new SmtpResponse((SmtpStatusCode)rejected.StatusCode, rejected.ResponseText ?? string.Empty),
                    new MailboxAddress(string.Empty, rejected.Address));
            }
        }
    }
}
