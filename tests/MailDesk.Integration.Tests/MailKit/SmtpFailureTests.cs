using System.Net;
using System.Net.Sockets;
using MailDesk.ProtocolTesting.Messages;
using MailDesk.ProtocolTesting.Smtp;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;

namespace MailDesk.Integration.Tests.MailKit;

/// <summary>
/// SMTP 失敗語意：各階段被拒的例外與狀態碼（4xx 與 5xx），以及內容送出前後斷線、停滯、逾時與取消時，
/// 呼叫端如何分辨「確定未寄出」「確定已寄出」與「結果不明」。
/// </summary>
public sealed class SmtpFailureTests
{
    private readonly CancellationToken _cancellationToken = TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(SmtpStage.MailFrom, 550, SmtpErrorCode.SenderNotAccepted, SmtpCommand.MailFrom, CommandErrorType.Rejected, false)]
    [InlineData(SmtpStage.MailFrom, 451, SmtpErrorCode.SenderNotAccepted, SmtpCommand.MailFrom, CommandErrorType.TemporaryFailure, true)]
    [InlineData(SmtpStage.RcptTo, 550, SmtpErrorCode.RecipientNotAccepted, SmtpCommand.RcptTo, CommandErrorType.Rejected, false)]
    [InlineData(SmtpStage.RcptTo, 450, SmtpErrorCode.RecipientNotAccepted, SmtpCommand.RcptTo, CommandErrorType.InUse, true)]
    [InlineData(SmtpStage.Data, 554, SmtpErrorCode.UnexpectedStatusCode, SmtpCommand.Data, CommandErrorType.Rejected, false)]
    [InlineData(SmtpStage.Data, 451, SmtpErrorCode.UnexpectedStatusCode, SmtpCommand.Data, CommandErrorType.TemporaryFailure, true)]
    [InlineData(SmtpStage.EndOfData, 554, SmtpErrorCode.MessageNotAccepted, SmtpCommand.MessageData, CommandErrorType.Rejected, false)]
    // 452（儲存空間不足）雖然是 4xx，MailKit 歸類為 QuotaExceeded 且 IsTransient 為 false；重試判斷要以狀態碼的第一位數為準
    [InlineData(SmtpStage.EndOfData, 452, SmtpErrorCode.MessageNotAccepted, SmtpCommand.MessageData, CommandErrorType.QuotaExceeded, false)]
    public async Task Rejection_at_each_stage_is_a_command_exception_that_keeps_the_connection(
        SmtpStage stage, int code, SmtpErrorCode errorCode, SmtpCommand command, CommandErrorType errorType, bool transient)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectAt(stage, code, $"{code / 100}.0.0 Rejected at {stage}");
        using SmtpClient client = await ConnectAsync(server);
        var progress = new RecordingProgress();

        SmtpCommandException exception = await Assert.ThrowsAsync<SmtpCommandException>(
            () => client.SendAsync(new TestMessageBuilder(120).Build().Message, _cancellationToken, progress));

        Assert.Equal(
            (errorCode, command, code, errorType, transient),
            (exception.ErrorCode, exception.Command, (int)exception.StatusCode, exception.ErrorType, exception.IsTransient));
        Assert.Equal($"{code / 100}.0.0 Rejected at {stage}", exception.ResponseText);
        Assert.True(client.IsConnected);
        Assert.Equal(SubmissionOutcome.NotSent, Classify(exception, progress));
        await client.NoOpAsync(_cancellationToken);
    }

    [Theory]
    [InlineData(SmtpStage.Greeting, 554)]
    [InlineData(SmtpStage.Greeting, 421)]
    [InlineData(SmtpStage.Ehlo, 550)]
    public async Task Rejection_of_the_greeting_or_ehlo_fails_the_connect(SmtpStage stage, int code)
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.RejectAt(stage, code, $"Rejected at {stage}");
        using var client = new SmtpClient();

        SmtpCommandException exception = await Assert.ThrowsAsync<SmtpCommandException>(
            () => client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken));

        Assert.Equal(code, (int)exception.StatusCode);
        // EHLO 被拒時 MailKit 改送 HELO，例外屬於最後被拒的 HELO
        Assert.Equal(stage == SmtpStage.Greeting ? SmtpCommand.Connect : SmtpCommand.Helo, exception.Command);
        Assert.Equal(code / 100 == 4, exception.IsTransient);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Connection_refused_is_a_socket_exception_from_connect()
    {
        int closedPort;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            closedPort = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        using var client = new SmtpClient();

        SocketException exception = await Assert.ThrowsAsync<SocketException>(
            () => client.ConnectAsync("127.0.0.1", closedPort, SecureSocketOptions.None, _cancellationToken));

        Assert.Equal(SocketError.ConnectionRefused, exception.SocketErrorCode);
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task Drop_before_the_data_reply_is_a_protocol_exception_for_data_and_certainly_not_sent()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropAt(SmtpStage.Data);
        using SmtpClient client = await ConnectAsync(server);
        var progress = new RecordingProgress();

        SmtpProtocolException exception = await Assert.ThrowsAsync<SmtpProtocolException>(
            () => client.SendAsync(new TestMessageBuilder(121).Build().Message, _cancellationToken, progress));

        Assert.Equal((SmtpCommand.Data, ProtocolErrorType.UnexpectedDisconnect), (exception.Command, exception.ErrorType));
        Assert.Empty(progress.Reports);
        Assert.False(client.IsConnected);
        Assert.Equal(SubmissionOutcome.NotSent, Classify(exception, progress));
        Assert.Empty(server.Messages);
    }

    [Fact]
    public async Task Drop_after_the_complete_body_is_a_protocol_exception_for_message_data_and_the_outcome_is_unknown()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropAt(SmtpStage.EndOfData);
        using SmtpClient client = await ConnectAsync(server);
        MimeMessage message = new TestMessageBuilder(122).WithAttachment("report.bin", 20_000).Build().Message;
        var progress = new RecordingProgress();

        SmtpProtocolException exception = await Assert.ThrowsAsync<SmtpProtocolException>(() => client.SendAsync(message, _cancellationToken, progress));

        Assert.Equal((SmtpCommand.MessageData, ProtocolErrorType.UnexpectedDisconnect), (exception.Command, exception.ErrorType));
        long size = MimeBytes.Of(message).LongLength;
        Assert.Equal((size, size), progress.Reports[^1]);
        Assert.False(client.IsConnected);
        Assert.Equal(SubmissionOutcome.Unknown, Classify(exception, progress));

        // 伺服器其實已經收到完整的郵件；它是否寄出，用戶端無從得知，也不能重送
        Assert.Equal(SmtpMessageOutcome.Dropped, Assert.Single(server.Messages).Outcome);
    }

    [Fact]
    public async Task Drop_in_the_middle_of_the_body_is_also_unknown_to_the_client_although_nothing_was_delivered()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DropInBody(afterBytes: 4_000);
        using SmtpClient client = await ConnectAsync(server);
        var progress = new RecordingProgress();

        Exception? exception = await Record.ExceptionAsync(
            () => client.SendAsync(new TestMessageBuilder(123).WithAttachment("report.bin", 2_000_000).Build().Message, _cancellationToken, progress));

        // 內容寫到一半時對方關閉連線，寫入失敗直接以 IOException 浮出，不會包成 SmtpProtocolException
        Assert.IsType<IOException>(exception);
        Assert.NotEmpty(progress.Reports);
        Assert.False(client.IsConnected);
        Assert.Equal(SubmissionOutcome.Unknown, Classify(exception, progress));
        Assert.Empty(server.Messages);
    }

    [Fact]
    public async Task Stall_before_the_final_reply_times_out_while_the_server_goes_on_to_accept_the_message()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DelayReply(SmtpStage.EndOfData, TimeSpan.FromSeconds(2));
        using SmtpClient client = await ConnectAsync(server);
        client.Timeout = 500;
        var progress = new RecordingProgress();

        Exception? exception = await Record.ExceptionAsync(() => client.SendAsync(new TestMessageBuilder(124).Build().Message, _cancellationToken, progress));

        Assert.IsType<TimeoutException>(exception);
        Assert.False(client.IsConnected);
        Assert.Equal(SubmissionOutcome.Unknown, Classify(exception, progress));
        Assert.Equal(SmtpMessageOutcome.Accepted, (await server.MessageReceived).Outcome);
    }

    [Fact]
    public async Task Cancelling_while_waiting_for_the_final_reply_disconnects_and_leaves_the_outcome_unknown()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        server.DelayReply(SmtpStage.EndOfData, TimeSpan.FromSeconds(30));
        using SmtpClient client = await ConnectAsync(server);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_cancellationToken);
        var progress = new RecordingProgress();

        Task send = client.SendAsync(new TestMessageBuilder(125).Build().Message, cancellation.Token, progress);
        await server.MessageReceived.WaitAsync(_cancellationToken);
        await cancellation.CancelAsync();
        Exception? exception = await Record.ExceptionAsync(() => send);

        Assert.IsAssignableFrom<OperationCanceledException>(exception);
        Assert.False(client.IsConnected);
        Assert.Equal(SubmissionOutcome.Unknown, Classify(exception, progress));
    }

    [Fact]
    public async Task Successful_send_is_certainly_sent()
    {
        await using ScriptedSmtpServer server = ScriptedSmtpServer.Start();
        using SmtpClient client = await ConnectAsync(server);
        var progress = new RecordingProgress();

        Exception? exception = await Record.ExceptionAsync(() => client.SendAsync(new TestMessageBuilder(126).Build().Message, _cancellationToken, progress));

        Assert.Equal(SubmissionOutcome.Sent, Classify(exception, progress));
    }

    /// <summary>
    /// 把一次提交的結果分成三類。伺服器明確拒絕（SmtpCommandException，包含內容送完之後被拒）一定沒有寄出；
    /// 其他例外只要郵件內容已經開始傳送（傳輸進度回報過任何位元組），就無法確定伺服器有沒有收下，一律視為結果不明。
    /// </summary>
    private static SubmissionOutcome Classify(Exception? exception, RecordingProgress progress) => exception switch
    {
        null => SubmissionOutcome.Sent,
        SmtpCommandException => SubmissionOutcome.NotSent,
        _ when progress.Reports.Count == 0 => SubmissionOutcome.NotSent,
        _ => SubmissionOutcome.Unknown,
    };

    private async Task<SmtpClient> ConnectAsync(ScriptedSmtpServer server)
    {
        var client = new SmtpClient();
        await client.ConnectAsync(server.Host, server.Port, SecureSocketOptions.None, _cancellationToken);
        await client.AuthenticateAsync("sender@example.com", "secret", _cancellationToken);
        return client;
    }

    private enum SubmissionOutcome
    {
        Sent,
        NotSent,
        Unknown,
    }

    private sealed class RecordingProgress : ITransferProgress
    {
        public List<(long Transferred, long Total)> Reports { get; } = [];

        public void Report(long bytesTransferred, long totalSize) => Reports.Add((bytesTransferred, totalSize));

        public void Report(long bytesTransferred) => Reports.Add((bytesTransferred, -1));
    }
}
