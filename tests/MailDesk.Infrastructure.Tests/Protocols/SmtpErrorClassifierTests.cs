using System.Net.Sockets;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Smtp;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace MailDesk.Infrastructure.Tests.Protocols;

public sealed class SmtpErrorClassifierTests
{
    public static TheoryData<SmtpOperation, int, MailErrorReason, string> Statuses => new()
    {
        { SmtpOperation.Authenticate, 535, MailErrorReason.CredentialRejected, "AUTH 535" },

        // 534 也用於「需要應用程式密碼」與「請先以瀏覽器登入」，只能從文字分辨，歸入憑證被拒
        { SmtpOperation.Authenticate, 534, MailErrorReason.CredentialRejected, "AUTH 534" },
        { SmtpOperation.Authenticate, 530, MailErrorReason.AccessBlocked, "AUTH 530" },
        { SmtpOperation.Authenticate, 454, MailErrorReason.ServerUnavailable, "AUTH 454" },
        { SmtpOperation.Authenticate, 421, MailErrorReason.ServerUnavailable, "AUTH 421" },
        { SmtpOperation.Connect, 421, MailErrorReason.ServerUnavailable, "CONNECT 421" },
        { SmtpOperation.Connect, 554, MailErrorReason.AccessBlocked, "CONNECT 554" },
        { SmtpOperation.Connect, 550, MailErrorReason.AccessBlocked, "CONNECT 550" },
    };

    [Theory]
    [MemberData(nameof(Statuses))]
    public void Status_codes_are_classified_by_their_first_digit_and_step(SmtpOperation operation, int status, MailErrorReason expected, string diagnostic)
    {
        MailError error = SmtpErrorClassifier.ClassifyStatus(operation, status);

        Assert.Equal(expected, error.Reason);
        Assert.Equal(diagnostic, error.Diagnostic);
    }

    [Fact]
    public void Exceptions_are_classified_by_type_and_the_inner_status_code()
    {
        var rejected = new AuthenticationException("ignored text", new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.AuthenticationInvalidCredentials, "5.7.8 bad"));
        var temporary = new AuthenticationException("ignored text", new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, (SmtpStatusCode)454, "4.7.0 later"));

        Assert.Equal(MailErrorReason.CredentialRejected, SmtpErrorClassifier.Classify(rejected, SmtpOperation.Authenticate).Reason);
        Assert.Equal(MailErrorReason.ServerUnavailable, SmtpErrorClassifier.Classify(temporary, SmtpOperation.Authenticate).Reason);
        Assert.Equal(MailErrorReason.CredentialRejected, SmtpErrorClassifier.Classify(new AuthenticationException(), SmtpOperation.Authenticate).Reason);
        Assert.Equal(MailErrorReason.ProtocolDisabled, SmtpErrorClassifier.Classify(new NotSupportedException(), SmtpOperation.Authenticate).Reason);
        Assert.Equal(MailErrorReason.UnexpectedResponse, SmtpErrorClassifier.Classify(new NotSupportedException(), SmtpOperation.Connect).Reason);
        Assert.Equal(MailErrorReason.Unreachable, SmtpErrorClassifier.Classify(new SocketException((int)SocketError.ConnectionRefused), SmtpOperation.Connect).Reason);
        Assert.Equal(MailErrorReason.TimedOut, SmtpErrorClassifier.Classify(new SocketException((int)SocketError.TimedOut), SmtpOperation.Connect).Reason);
        Assert.Equal(MailErrorReason.TimedOut, SmtpErrorClassifier.Classify(new TimeoutException(), SmtpOperation.Authenticate).Reason);
        Assert.Equal(MailErrorReason.ConnectionLost, SmtpErrorClassifier.Classify(new IOException(), SmtpOperation.Authenticate).Reason);
        Assert.Equal(MailErrorReason.ConnectionLost, SmtpErrorClassifier.Classify(new SmtpProtocolException("gone", ProtocolErrorType.UnexpectedDisconnect), SmtpOperation.Connect).Reason);
        Assert.Equal(MailErrorReason.UnexpectedResponse, SmtpErrorClassifier.Classify(new SmtpProtocolException("garbage", ProtocolErrorType.InvalidResponse), SmtpOperation.Connect).Reason);
        Assert.Equal(MailErrorReason.AccessBlocked, SmtpErrorClassifier.Classify(new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, (SmtpStatusCode)554, "no"), SmtpOperation.Connect).Reason);
        Assert.Equal(MailErrorReason.UnexpectedResponse, SmtpErrorClassifier.Classify(new SslHandshakeException("handshake failed"), SmtpOperation.Connect).Reason);
    }
}
