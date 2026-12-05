using System.Net.Sockets;
using MailDesk.Core.Accounts;
using MailDesk.Infrastructure.Protocols.Imap;
using MailKit;
using MailKit.Net.Imap;
using MailKit.Security;
using AuthenticationException = MailKit.Security.AuthenticationException;

namespace MailDesk.Infrastructure.Tests.Protocols;

public sealed class ImapErrorClassifierTests
{
    /// <summary>回應碼優先於回應與操作；不認得的回應碼被略過，改由後面認得的或預設的規則決定。</summary>
    public static TheoryData<ImapOperation, bool, string[], MailErrorReason, string> Responses => new()
    {
        { ImapOperation.Fetch, false, ["UNAVAILABLE"], MailErrorReason.ServerUnavailable, "FETCH NO [UNAVAILABLE]" },
        { ImapOperation.Examine, false, ["unavailable"], MailErrorReason.ServerUnavailable, "EXAMINE NO [UNAVAILABLE]" },
        { ImapOperation.Fetch, false, ["INUSE"], MailErrorReason.ServerUnavailable, "FETCH NO [INUSE]" },
        { ImapOperation.Fetch, false, ["TEMPFAIL"], MailErrorReason.ServerUnavailable, "FETCH NO [TEMPFAIL]" },
        { ImapOperation.Authenticate, false, ["LIMIT"], MailErrorReason.TooManyConnections, "AUTHENTICATE NO [LIMIT]" },
        { ImapOperation.Fetch, false, ["SERVERBUG"], MailErrorReason.ServerFailure, "FETCH NO [SERVERBUG]" },
        { ImapOperation.Fetch, false, ["CORRUPTION"], MailErrorReason.ServerFailure, "FETCH NO [CORRUPTION]" },
        { ImapOperation.Fetch, false, ["MESSAGELIMIT"], MailErrorReason.ServerFailure, "FETCH NO [MESSAGELIMIT]" },
        { ImapOperation.Examine, false, ["NONEXISTENT"], MailErrorReason.FolderMissing, "EXAMINE NO [NONEXISTENT]" },
        { ImapOperation.Status, false, ["TRYCREATE"], MailErrorReason.FolderMissing, "STATUS NO [TRYCREATE]" },
        { ImapOperation.Authenticate, false, ["AUTHENTICATIONFAILED"], MailErrorReason.CredentialRejected, "AUTHENTICATE NO [AUTHENTICATIONFAILED]" },
        { ImapOperation.Authenticate, false, ["EXPIRED"], MailErrorReason.CredentialRejected, "AUTHENTICATE NO [EXPIRED]" },
        { ImapOperation.Authenticate, false, ["AUTHORIZATIONFAILED"], MailErrorReason.AccessBlocked, "AUTHENTICATE NO [AUTHORIZATIONFAILED]" },
        { ImapOperation.Authenticate, false, ["CONTACTADMIN"], MailErrorReason.AccessBlocked, "AUTHENTICATE NO [CONTACTADMIN]" },
        { ImapOperation.Authenticate, false, ["PRIVACYREQUIRED"], MailErrorReason.AccessBlocked, "AUTHENTICATE NO [PRIVACYREQUIRED]" },
        { ImapOperation.Examine, false, ["NOPERM"], MailErrorReason.AccessBlocked, "EXAMINE NO [NOPERM]" },
        { ImapOperation.Search, false, ["CANNOT"], MailErrorReason.CommandRejected, "SEARCH NO [CANNOT]" },
        { ImapOperation.Search, false, ["BADCHARSET"], MailErrorReason.CommandRejected, "SEARCH NO [BADCHARSET]" },
        { ImapOperation.Fetch, false, ["CLIENTBUG"], MailErrorReason.CommandRejected, "FETCH NO [CLIENTBUG]" },

        // 以 [ALERT] 加文字表示的原因（例如需要應用程式密碼）不解析文字，歸入驗證的預設：憑證被拒
        { ImapOperation.Authenticate, false, ["ALERT"], MailErrorReason.CredentialRejected, "AUTHENTICATE NO" },
        { ImapOperation.Authenticate, false, ["ALERT", "UNAVAILABLE"], MailErrorReason.ServerUnavailable, "AUTHENTICATE NO [UNAVAILABLE]" },
        { ImapOperation.Fetch, false, ["CAPABILITY", "SERVERBUG"], MailErrorReason.ServerFailure, "FETCH NO [SERVERBUG]" },

        // 沒有認得的回應碼：依回應與操作
        { ImapOperation.Authenticate, false, [], MailErrorReason.CredentialRejected, "AUTHENTICATE NO" },
        { ImapOperation.List, false, [], MailErrorReason.ServerUnavailable, "LIST NO" },
        { ImapOperation.Examine, false, [], MailErrorReason.FolderMissing, "EXAMINE NO" },
        { ImapOperation.Status, false, [], MailErrorReason.FolderMissing, "STATUS NO" },
        { ImapOperation.Fetch, false, [], MailErrorReason.ServerFailure, "FETCH NO" },
        { ImapOperation.Search, false, [], MailErrorReason.ServerFailure, "SEARCH NO" },
        { ImapOperation.Download, false, [], MailErrorReason.ServerFailure, "DOWNLOAD NO" },
        { ImapOperation.Prepare, false, [], MailErrorReason.ServerFailure, "ENABLE NO" },
        // 管理資料夾的命令：已經存在、名稱被拒與沒有回應碼的 NO 都是命令被拒，呼叫端以診斷碼中的原子區分
        { ImapOperation.Create, false, ["ALREADYEXISTS"], MailErrorReason.CommandRejected, "CREATE NO [ALREADYEXISTS]" },
        { ImapOperation.Rename, false, ["ALREADYEXISTS"], MailErrorReason.CommandRejected, "RENAME NO [ALREADYEXISTS]" },
        { ImapOperation.Create, false, ["CANNOT"], MailErrorReason.CommandRejected, "CREATE NO [CANNOT]" },
        { ImapOperation.Create, false, ["NOPERM"], MailErrorReason.AccessBlocked, "CREATE NO [NOPERM]" },
        { ImapOperation.Delete, false, ["NONEXISTENT"], MailErrorReason.FolderMissing, "DELETE NO [NONEXISTENT]" },
        { ImapOperation.Rename, false, ["NONEXISTENT"], MailErrorReason.FolderMissing, "RENAME NO [NONEXISTENT]" },
        { ImapOperation.Create, false, [], MailErrorReason.CommandRejected, "CREATE NO" },
        { ImapOperation.Rename, false, [], MailErrorReason.CommandRejected, "RENAME NO" },
        { ImapOperation.Delete, false, [], MailErrorReason.CommandRejected, "DELETE NO" },
        { ImapOperation.Delete, true, [], MailErrorReason.CommandRejected, "DELETE BAD" },

        { ImapOperation.Fetch, true, [], MailErrorReason.CommandRejected, "FETCH BAD" },
        { ImapOperation.List, true, [], MailErrorReason.CommandRejected, "LIST BAD" },
        { ImapOperation.Authenticate, true, [], MailErrorReason.CommandRejected, "AUTHENTICATE BAD" },
    };

    public static TheoryData<string, ImapOperation, MailErrorReason> Exceptions => new()
    {
        { "authentication without codes", ImapOperation.Authenticate, MailErrorReason.CredentialRejected },
        { "protocol: server disconnected (BYE)", ImapOperation.Fetch, MailErrorReason.ConnectionLost },
        { "protocol: unexpected disconnect", ImapOperation.Examine, MailErrorReason.ConnectionLost },
        { "protocol: invalid response", ImapOperation.Fetch, MailErrorReason.UnexpectedResponse },
        { "service not connected", ImapOperation.Search, MailErrorReason.ConnectionLost },
        { "timeout", ImapOperation.Fetch, MailErrorReason.TimedOut },
        { "canceled by a deadline", ImapOperation.Connect, MailErrorReason.TimedOut },
        { "io", ImapOperation.Fetch, MailErrorReason.ConnectionLost },
        { "socket refused while connecting", ImapOperation.Connect, MailErrorReason.Unreachable },
        { "socket host not found while connecting", ImapOperation.Connect, MailErrorReason.Unreachable },
        { "socket timed out while connecting", ImapOperation.Connect, MailErrorReason.TimedOut },
        { "socket reset during a command", ImapOperation.Fetch, MailErrorReason.ConnectionLost },
        { "folder not found", ImapOperation.Examine, MailErrorReason.FolderMissing },
        { "message not found", ImapOperation.Download, MailErrorReason.MessageMissing },
        { "no usable mechanism", ImapOperation.Authenticate, MailErrorReason.ProtocolDisabled },
        { "starttls not supported", ImapOperation.Connect, MailErrorReason.UnexpectedResponse },
        { "tls handshake without a certificate problem", ImapOperation.Connect, MailErrorReason.UnexpectedResponse },
        { "command BAD without codes", ImapOperation.Fetch, MailErrorReason.CommandRejected },
        { "command NO without codes on LIST", ImapOperation.List, MailErrorReason.ServerUnavailable },
        { "unknown exception", ImapOperation.Fetch, MailErrorReason.UnexpectedResponse },
    };

    [Theory]
    [MemberData(nameof(Responses))]
    public void Responses_are_classified_by_response_code_then_by_response_and_operation(
        ImapOperation operation, bool bad, string[] codes, MailErrorReason expected, string diagnostic)
    {
        MailError error = ImapErrorClassifier.ClassifyResponse(operation, bad, codes);

        Assert.Equal(expected, error.Reason);
        Assert.Equal(diagnostic, error.Diagnostic);
    }

    [Theory]
    [MemberData(nameof(Exceptions))]
    public void Exceptions_are_classified_by_type_without_reading_their_messages(string exception, ImapOperation operation, MailErrorReason expected)
    {
        MailError error = ImapErrorClassifier.Classify(Create(exception), operation);

        Assert.Equal(expected, error.Reason);
    }

    [Fact]
    public void Authentication_failures_use_the_response_codes_observed_on_the_wire()
    {
        var exception = new AuthenticationException("text that must not matter: application-specific password required");

        Assert.Equal(MailErrorReason.CredentialRejected, ImapErrorClassifier.Classify(exception, ImapOperation.Authenticate, ["AUTHENTICATIONFAILED"]).Reason);
        Assert.Equal(MailErrorReason.ServerUnavailable, ImapErrorClassifier.Classify(exception, ImapOperation.Authenticate, ["UNAVAILABLE"]).Reason);
        Assert.Equal(MailErrorReason.AccessBlocked, ImapErrorClassifier.Classify(exception, ImapOperation.Authenticate, ["CONTACTADMIN"]).Reason);
        Assert.Equal(MailErrorReason.CredentialRejected, ImapErrorClassifier.Classify(exception, ImapOperation.Authenticate, ["ALERT"]).Reason);
    }

    [Fact]
    public void A_tls_failure_with_a_rejected_certificate_is_certificate_untrusted_and_carries_the_certificate()
    {
        var certificate = new ServerCertificateInfo(
            "CN=mail.example.net", "CN=mail.example.net", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch.AddYears(1), new string('a', 64), CertificateProblems.ChainInvalid);

        MailError error = ImapErrorClassifier.Classify(new SslHandshakeException("handshake failed"), ImapOperation.Connect, null, certificate);

        Assert.Equal(MailErrorReason.CertificateUntrusted, error.Reason);
        Assert.Equal(MailErrorCategory.Authentication, error.Category);
        Assert.Same(certificate, error.Certificate);
    }

    [Fact]
    public void A_mail_error_exception_keeps_its_own_error()
    {
        var original = new MailError(MailErrorReason.SecretMissing, "from the credential source");

        Assert.Same(original, ImapErrorClassifier.Classify(new MailErrorException(original), ImapOperation.Authenticate));
    }

    private static Exception Create(string name) => name switch
    {
        "authentication without codes" => new AuthenticationException(),
        "protocol: server disconnected (BYE)" => new ImapProtocolException("bye", ProtocolErrorType.ServerDisconnected),
        "protocol: unexpected disconnect" => new ImapProtocolException("gone", ProtocolErrorType.UnexpectedDisconnect),
        "protocol: invalid response" => new ImapProtocolException("garbage", ProtocolErrorType.InvalidResponse),
        "service not connected" => new ServiceNotConnectedException(),
        "timeout" => new TimeoutException(),
        "canceled by a deadline" => new OperationCanceledException(),
        "io" => new IOException(),
        "socket refused while connecting" => new SocketException((int)SocketError.ConnectionRefused),
        "socket host not found while connecting" => new SocketException((int)SocketError.HostNotFound),
        "socket timed out while connecting" => new SocketException((int)SocketError.TimedOut),
        "socket reset during a command" => new SocketException((int)SocketError.ConnectionReset),
        "folder not found" => new FolderNotFoundException("Archive"),
        "message not found" => new MessageNotFoundException("missing"),
        "no usable mechanism" => new NotSupportedException(),
        "starttls not supported" => new NotSupportedException(),
        "tls handshake without a certificate problem" => new SslHandshakeException("handshake failed", new System.Security.Authentication.AuthenticationException()),
        "command BAD without codes" => new ImapCommandException(ImapCommandResponse.Bad, "bad", "bad"),
        "command NO without codes on LIST" => new ImapCommandException(ImapCommandResponse.No, "no", "no"),
        "unknown exception" => new FormatException(),
        _ => throw new ArgumentOutOfRangeException(nameof(name)),
    };
}
