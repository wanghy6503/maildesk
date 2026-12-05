using System.Net.Sockets;
using MailDesk.Core.Accounts;
using MailDesk.Core.Sending;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailDesk.Infrastructure.Sending.Transport;
using MailKit;
using MailKit.Net.Smtp;
using MailKitAuthenticationException = MailKit.Security.AuthenticationException;

namespace MailDesk.Infrastructure.Tests.Sending.Transport;

/// <summary>
/// 提交結果的分類：每一種 SMTP 的情況對應到哪一種提交結果。伺服器明確的拒絕以狀態碼第一位數決定暫時或永久；
/// 其他失敗只看郵件內容是否已開始傳送：開始之前可以重試，開始之後是結果不明。
/// </summary>
public sealed class SmtpSubmissionClassifierTests
{
    private const string Retryable = nameof(SubmissionRetryableFailure);
    private const string Permanent = nameof(SubmissionPermanentFailure);
    private const string Authentication = nameof(SubmissionAuthenticationFailure);
    private const string Unknown = nameof(SubmissionOutcomeUnknown);

    public static TheoryData<string, bool, string, SubmissionAttentionReason?> Cases => new()
    {
        { "connection refused", false, Retryable, null },
        { "dns failure", false, Retryable, null },
        { "tls handshake failure", false, Retryable, null },
        { "connect timeout", false, Retryable, null },
        { "certificate untrusted", false, Permanent, SubmissionAttentionReason.CertificateUntrusted },
        { "password rejected 535", false, Authentication, null },
        { "oauth token rejected", false, Authentication, null },
        { "refresh token revoked", false, Authentication, null },
        { "secret missing", false, Authentication, null },
        { "microsoft smtp auth disabled 535 5.7.139", false, Permanent, SubmissionAttentionReason.AuthenticationMethodDisabled },
        { "no usable authentication mechanism", false, Permanent, SubmissionAttentionReason.AuthenticationMethodDisabled },
        { "authentication requires encryption 530", false, Permanent, SubmissionAttentionReason.AuthenticationMethodDisabled },
        { "temporary authentication failure 454", false, Retryable, null },
        { "greeting 421", false, Retryable, null },
        { "ehlo 451", false, Retryable, null },
        { "greeting 554", false, Permanent, SubmissionAttentionReason.ServerRejected },
        { "ehlo 550", false, Permanent, SubmissionAttentionReason.ServerRejected },
        { "mail from 451", false, Retryable, null },
        { "mail from 550", false, Permanent, SubmissionAttentionReason.SenderRejected },
        { "mail from 552", false, Permanent, SubmissionAttentionReason.MessageTooLarge },
        { "mail from 550 5.3.4", false, Permanent, SubmissionAttentionReason.MessageTooLarge },
        { "rcpt to 550", false, Permanent, SubmissionAttentionReason.RecipientsRejected },
        { "rcpt to 450", false, Retryable, null },
        { "data 451", false, Retryable, null },
        { "data 554", false, Permanent, SubmissionAttentionReason.ServerRejected },
        { "after content 452", true, Retryable, null },
        { "after content 451", true, Retryable, null },
        { "after content 554", true, Permanent, SubmissionAttentionReason.ServerRejected },
        { "after content 552", true, Permanent, SubmissionAttentionReason.MessageTooLarge },
        { "drop before 354", false, Retryable, null },
        { "drop during content", true, Unknown, null },
        { "drop after content before final reply", true, Unknown, null },
        { "timeout before final reply", true, Unknown, null },
        { "cancelled while waiting for the final reply", true, Unknown, null },
        { "timeout before content", false, Retryable, null },
        { "unexpected exception before content", false, Retryable, null },
        { "unexpected exception after content", true, Unknown, null },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Every_smtp_situation_maps_to_its_submission_result(string situation, bool contentStarted, string expected, SubmissionAttentionReason? reason)
    {
        (Exception exception, IReadOnlyList<RecipientReply> replies) = Situation(situation);

        SubmissionResult result = SmtpSubmissionClassifier.Classify(exception, contentStarted, replies);

        Assert.Equal(expected, result.GetType().Name);
        Assert.Equal(reason, (result as SubmissionPermanentFailure)?.Reason);
    }

    [Fact]
    public void A_normal_return_is_accepted_with_the_queue_response_and_addresses_removed()
    {
        SubmissionAccepted accepted = SmtpSubmissionClassifier.Accepted("2.0.0 Ok: queued as MD000001 for <bob@example.org>");

        Assert.Equal("2.0.0 Ok: queued as MD000001 for <<address>>", accepted.ServerResponse);
    }

    [Fact]
    public void A_snapshot_larger_than_the_advertised_size_is_permanently_too_large_without_any_command()
    {
        SubmissionPermanentFailure failure = SmtpSubmissionClassifier.TooLarge(2_000_000, 1_000_000);

        Assert.Equal(SubmissionAttentionReason.MessageTooLarge, failure.Reason);
        Assert.Equal(new SubmissionError("Policy", SmtpSubmissionClassifier.SizeStage, "SIZE 1000000"), failure.Error);
        Assert.Empty(failure.RejectedRecipients);
    }

    [Fact]
    public void Rejected_recipients_are_listed_each_with_its_code_and_a_response_without_addresses()
    {
        RecipientReply[] replies =
        [
            new("bob@example.org", 250, "2.1.5 Ok"),
            new("nobody@example.net", 550, "5.1.1 <nobody@example.net>: Recipient address rejected"),
            new("carol@example.net", 250, "2.1.5 Ok"),
            new("busy@example.net", 450, "4.2.1 Mailbox busy, try later"),
        ];

        var result = Assert.IsType<SubmissionPermanentFailure>(SmtpSubmissionClassifier.Classify(RecipientRejected(450), false, replies));

        Assert.Equal(SubmissionAttentionReason.RecipientsRejected, result.Reason);
        Assert.Equal(new SubmissionError("Policy", SmtpSubmissionClassifier.RcptToStage, "550 5.1.1"), result.Error);
        Assert.Equal(
            [
                new RejectedRecipient("nobody@example.net", "550 5.1.1", "5.1.1 <<address>>: Recipient address rejected"),
                new RejectedRecipient("busy@example.net", "450 4.2.1", "4.2.1 Mailbox busy, try later"),
            ],
            result.RejectedRecipients);
    }

    [Fact]
    public void A_rejection_after_the_content_keeps_the_status_and_enhanced_code_and_the_redacted_response()
    {
        var exception = new SmtpCommandException(
            SmtpErrorCode.MessageNotAccepted,
            SmtpCommand.MessageData,
            new SmtpResponse((SmtpStatusCode)554, "5.7.1 Message rejected as spam, contact postmaster@example.net"));

        var result = Assert.IsType<SubmissionPermanentFailure>(SmtpSubmissionClassifier.Classify(exception, true, []));

        Assert.Equal(new SubmissionError("Policy", SmtpSubmissionClassifier.MessageDataStage, "554 5.7.1"), result.Error);
        Assert.Equal("5.7.1 Message rejected as spam, contact <address>", result.ServerResponse);
    }

    [Fact]
    public void Status_452_after_the_content_is_temporary_although_mailkit_calls_it_permanent()
    {
        var exception = new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpCommand.MessageData, new SmtpResponse((SmtpStatusCode)452, "4.3.1 Insufficient system storage"));
        Assert.False(exception.IsTransient);

        var result = Assert.IsType<SubmissionRetryableFailure>(SmtpSubmissionClassifier.Classify(exception, true, []));

        Assert.Equal(new SubmissionError("Server", SmtpSubmissionClassifier.MessageDataStage, "452 4.3.1"), result.Error);
        Assert.False(result.NetworkUnavailable);
    }

    [Fact]
    public void The_microsoft_smtp_auth_switch_is_a_permanent_policy_error_with_its_code()
    {
        (Exception exception, _) = Situation("microsoft smtp auth disabled 535 5.7.139");

        var result = Assert.IsType<SubmissionPermanentFailure>(SmtpSubmissionClassifier.Classify(exception, false, []));

        Assert.Equal(new SubmissionError("Policy", nameof(MailErrorReason.ProtocolDisabled), "535 5.7.139"), result.Error);
    }

    [Fact]
    public void An_authentication_failure_keeps_the_classified_reason_so_the_account_can_be_told()
    {
        (Exception exception, _) = Situation("password rejected 535");

        var result = Assert.IsType<SubmissionAuthenticationFailure>(SmtpSubmissionClassifier.Classify(exception, false, []));

        Assert.Equal(new SubmissionError("Authentication", nameof(MailErrorReason.CredentialRejected), "535 5.7.8"), result.Error);
    }

    [Fact]
    public void A_network_failure_before_the_content_is_a_network_error()
    {
        (Exception exception, _) = Situation("connection refused");

        var result = Assert.IsType<SubmissionRetryableFailure>(SmtpSubmissionClassifier.Classify(exception, false, []));

        Assert.Equal("Network", result.Error.Category);
        Assert.Equal(nameof(MailErrorReason.Unreachable), result.Error.Reason);
    }

    [Fact]
    public void An_unexpected_exception_names_only_its_type()
    {
        var result = Assert.IsType<SubmissionOutcomeUnknown>(SmtpSubmissionClassifier.Classify(new InvalidOperationException("secret detail"), true, []));

        Assert.Equal(new SubmissionError(null, SmtpSubmissionClassifier.UnexpectedReason, nameof(InvalidOperationException)), result.Error);
    }

    [Theory]
    [InlineData("5.1.1 No such user", 550, "550 5.1.1")]
    [InlineData("No such user", 550, "550")]
    [InlineData("4.7.0", 421, "421 4.7.0")]
    [InlineData("5.1.10 Recipient not found", 550, "550 5.1.10")]
    [InlineData("5.1.1x not a code", 550, "550")]
    public void The_code_is_the_status_and_the_leading_enhanced_status(string responseText, int status, string expected) =>
        Assert.Equal(expected, SmtpSubmissionClassifier.StatusCode(status, responseText));

    [Theory]
    [InlineData(1, 120)]
    [InlineData(1024 * 1024, 120)]
    [InlineData(2 * 1024 * 1024, 120)]
    [InlineData(2 * 1024 * 1024 + 1, 180)]
    [InlineData(10 * 1024 * 1024, 600)]
    public void The_send_deadline_is_sixty_seconds_per_megabyte_and_at_least_two_minutes(long size, int seconds) =>
        Assert.Equal(TimeSpan.FromSeconds(seconds), SmtpSubmissionTransport.SendTimeout(size));

    [Fact]
    public void The_ehlo_name_is_the_loopback_literal()
    {
        // MailKit 把 IP 位址寫成位址常值，所以 EHLO 送出的是 [127.0.0.1]
        Assert.Equal("127.0.0.1", SmtpConnector.LocalDomain);
    }

    private static (Exception Exception, IReadOnlyList<RecipientReply> Replies) Situation(string situation) => situation switch
    {
        "connection refused" => (Connection(MailErrorReason.Unreachable, "CONNECT ConnectionRefused", new SocketException((int)SocketError.ConnectionRefused)), []),
        "dns failure" => (Connection(MailErrorReason.Unreachable, "CONNECT HostNotFound", new SocketException((int)SocketError.HostNotFound)), []),
        "tls handshake failure" => (Connection(MailErrorReason.UnexpectedResponse, "TLS handshake", new MailKit.Security.SslHandshakeException()), []),
        "connect timeout" => (Connection(MailErrorReason.TimedOut, "CONNECT timed out", new OperationCanceledException()), []),
        "certificate untrusted" => (Connection(MailErrorReason.CertificateUntrusted, "TLS certificate", new MailKit.Security.SslHandshakeException()), []),
        "password rejected 535" => (Connection(MailErrorReason.CredentialRejected, "AUTH 535", AuthRejected(535, "5.7.8 Authentication credentials invalid")), []),
        "oauth token rejected" => (Connection(MailErrorReason.CredentialRejected, "AUTH rejected", new MailKitAuthenticationException("Rejected")), []),
        "refresh token revoked" => (Connection(MailErrorReason.AuthorizationRevoked, "invalid_grant"), []),
        "secret missing" => (Connection(MailErrorReason.SecretMissing, null), []),
        "microsoft smtp auth disabled 535 5.7.139" => (Connection(MailErrorReason.CredentialRejected, "AUTH 535", AuthRejected(535, "5.7.139 Authentication unsuccessful, SmtpClientAuthentication is disabled for the Tenant.")), []),
        "no usable authentication mechanism" => (Connection(MailErrorReason.ProtocolDisabled, "AUTH no usable mechanism", new NotSupportedException()), []),
        "authentication requires encryption 530" => (Connection(MailErrorReason.AccessBlocked, "AUTH 530", AuthRejected(530, "5.7.0 Must issue a STARTTLS command first")), []),
        "temporary authentication failure 454" => (Connection(MailErrorReason.ServerUnavailable, "AUTH 454", AuthRejected(454, "4.7.0 Temporary authentication failure")), []),
        "greeting 421" => (Connection(MailErrorReason.ServerUnavailable, "CONNECT 421", Command(SmtpCommand.Connect, 421, "4.3.2 Service not available")), []),
        "ehlo 451" => (Connection(MailErrorReason.ServerUnavailable, "CONNECT 451", Command(SmtpCommand.Ehlo, 451, "4.3.0 Try later")), []),
        "greeting 554" => (Connection(MailErrorReason.AccessBlocked, "CONNECT 554", Command(SmtpCommand.Connect, 554, "5.7.1 No SMTP service here")), []),
        "ehlo 550" => (Connection(MailErrorReason.AccessBlocked, "CONNECT 550", Command(SmtpCommand.Helo, 550, "5.7.1 Go away")), []),
        "mail from 451" => (Command(SmtpCommand.MailFrom, 451, "4.3.0 Try again later"), []),
        "mail from 550" => (Command(SmtpCommand.MailFrom, 550, "5.7.1 Sender address rejected"), []),
        "mail from 552" => (Command(SmtpCommand.MailFrom, 552, "5.3.4 Message size exceeds fixed limit"), []),
        "mail from 550 5.3.4" => (Command(SmtpCommand.MailFrom, 550, "5.3.4 Message too big"), []),
        "rcpt to 550" => (RecipientRejected(550), [new("bob@example.org", 250, "2.1.5 Ok"), new("nobody@example.net", 550, "5.1.1 No such user")]),
        "rcpt to 450" => (RecipientRejected(450), [new("bob@example.org", 250, "2.1.5 Ok"), new("busy@example.net", 450, "4.2.1 Mailbox busy")]),
        "data 451" => (Command(SmtpCommand.Data, 451, "4.3.0 Try later"), []),
        "data 554" => (Command(SmtpCommand.Data, 554, "5.5.1 No valid recipients"), []),
        "after content 452" => (Command(SmtpCommand.MessageData, 452, "4.3.1 Insufficient system storage"), []),
        "after content 451" => (Command(SmtpCommand.MessageData, 451, "4.3.0 Local error"), []),
        "after content 554" => (Command(SmtpCommand.MessageData, 554, "5.7.1 Message rejected"), []),
        "after content 552" => (Command(SmtpCommand.MessageData, 552, "5.3.4 Message too big"), []),
        "drop before 354" => (new SmtpProtocolException("Disconnected", ProtocolErrorType.UnexpectedDisconnect, SmtpCommand.Data, null), []),
        "drop during content" => (new IOException("Broken pipe"), []),
        "drop after content before final reply" => (new SmtpProtocolException("Disconnected", ProtocolErrorType.UnexpectedDisconnect, SmtpCommand.MessageData, null), []),
        "timeout before final reply" => (new TimeoutException(), []),
        "cancelled while waiting for the final reply" => (new OperationCanceledException(), []),
        "timeout before content" => (new TimeoutException(), []),
        "unexpected exception before content" => (new InvalidOperationException(), []),
        "unexpected exception after content" => (new InvalidOperationException(), []),
        _ => throw new ArgumentOutOfRangeException(nameof(situation), situation, "Unknown situation."),
    };

    private static MailErrorException Connection(MailErrorReason reason, string? diagnostic, Exception? inner = null) =>
        new(new MailError(reason, diagnostic), inner);

    private static SmtpCommandException Command(SmtpCommand command, int status, string text) =>
        new(SmtpErrorCode.UnexpectedStatusCode, command, new SmtpResponse((SmtpStatusCode)status, text));

    private static MailKitAuthenticationException AuthRejected(int status, string text) =>
        new("Authentication failed", Command(SmtpCommand.Auth, status, text));

    private static SmtpCommandException RecipientRejected(int status) =>
        new(SmtpErrorCode.RecipientNotAccepted, SmtpCommand.RcptTo, new SmtpResponse((SmtpStatusCode)status, "rejected"));
}
