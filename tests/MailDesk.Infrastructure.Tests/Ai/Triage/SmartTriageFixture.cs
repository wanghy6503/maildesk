using System.Text;
using System.Text.RegularExpressions;
using Dapper;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Ai.Triage;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Infrastructure.Ai.Gateway;
using MailDesk.Infrastructure.Ai.Inputs;
using MailDesk.Infrastructure.Ai.Settings;
using MailDesk.Infrastructure.Ai.Triage;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Sync;
using MailDesk.Infrastructure.Tests.Conversion;
using MailDesk.Infrastructure.Tests.Mime;
using MailDesk.Infrastructure.Tests.OAuth;
using MailDesk.Infrastructure.Tests.Storage.Core;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace MailDesk.Infrastructure.Tests.Ai.Triage;

/// <summary>一個使用資料夾的帳號：收件匣與一般的資料夾。</summary>
internal sealed record TriageMailbox(AccountId Account, FolderId Inbox, FolderId Projects);

/// <summary>寫入的一封郵件與它的討論串。</summary>
internal sealed record TriageMessage(MessageId Message, ThreadId Thread);

/// <summary>
/// 智慧整理的測試環境：暫存目錄中的郵件資料庫與產品的寫入者、讀取端（郵件儲存與智慧整理的交易參與者依桌面程式的順序登錄）、
/// 真正的閘道（可以編寫行為的配接器、依劇本回答的同意詢問）、智慧整理的設定、資料表與背景處理，以及假的郵件內容（討論串、內文與原文）。
/// 時間可以設定（當地時區是 UTC），閘道的計時器使用真實的時間。
/// </summary>
internal sealed partial class SmartTriageFixture : IDisposable
{
    /// <summary>2026-12-15（星期二）10:00 UTC。</summary>
    public static readonly DateTimeOffset Start = new(2026, 12, 15, 10, 0, 0, TimeSpan.Zero);

    private readonly StorageScratch _scratch = new StorageScratch().WithDatabase(StorageSchema.Migrations);
    private readonly ContentStore _content;
    private uint _nextUid = 100;

    public SmartTriageFixture()
    {
        Store = new MailStore(Clock);
        _content = new ContentStore(Path.Combine(_scratch.Root, "content"), NullLogger<ContentStore>.Instance);
        TriageSettings = new SmartTriageSettingsService(SettingsStore);
        Recorder = new SmartTriageArrivalRecorder(TriageSettings, Clock);
        Writer = _scratch.Writer(Clock, participants: [Store, Recorder]);
        Reader = _scratch.Reader();
        Triage = new SmartTriageStore(Writer, Reader, Clock);
        AiSettings = new AiSettingsService(AiSettingsStore, Secrets, Clock, NullLogger<AiSettingsService>.Instance);
        Gateway = new AiGateway(AiSettings, [Adapter], Secrets, Consent, Writer, Reader, AiGatewayFixture.FastOptions, Clock, NullLogger<AiGateway>.Instance);
        Inputs = new AiReadingInputBuilder(Content, Content, Content, null, Clock, NullLogger<AiReadingInputBuilder>.Instance);
        Worker = new SmartTriageWorker(
            Gateway,
            TriageSettings,
            Triage,
            Recorder,
            Writer,
            Content,
            Inputs,
            () => AiOutputLanguage.English,
            Clock,
            NullLogger<SmartTriageWorker>.Instance);
        Briefing = new DailyBriefingService(Gateway, Triage, NullLogger<DailyBriefingService>.Instance);
    }

    public static CancellationToken Token => TestContext.Current.CancellationToken;

    public AiTestClock Clock { get; } = new(Start);

    public MailStore Store { get; }

    public MemorySettingsStore SettingsStore { get; } = new();

    public MemorySettingsStore AiSettingsStore { get; } = new();

    public InMemorySecretStore Secrets { get; } = new();

    public SmartTriageSettingsService TriageSettings { get; }

    public SmartTriageArrivalRecorder Recorder { get; }

    public StorageWriter Writer { get; }

    public StorageReader Reader { get; }

    public SmartTriageStore Triage { get; }

    public AiSettingsService AiSettings { get; }

    public FakeAiAdapter Adapter { get; } = new(AiProviderKind.OpenAiCompatible);

    public ScriptedConsentPrompt Consent { get; } = new();

    public AiGateway Gateway { get; }

    public TriageContent Content { get; } = new();

    public AiReadingInputBuilder Inputs { get; }

    public SmartTriageWorker Worker { get; }

    public DailyBriefingService Briefing { get; }

    /// <summary>本機的 OpenAI 相容供應者與一個模型設定檔（預設模型）；本機端點不需要外傳的同意。</summary>
    public AiModelProfile AddLocalModel(decimal? inputPrice = null, decimal? outputPrice = null) =>
        AddModel(AiSettings.AddProvider(AiProviderKind.OpenAiCompatible, "Local", "http://127.0.0.1:11434/v1", apiKey: null), inputPrice, outputPrice);

    /// <summary>遠端的供應者（帶金鑰，還沒有同意）與一個模型設定檔（預設模型）。</summary>
    public AiModelProfile AddRemoteModel() =>
        AddModel(AiSettings.AddProvider(AiProviderKind.OpenAiCompatible, "Remote", "https://api.example.com/v1", "sk-test-key"), null, null);

    /// <summary>建立使用資料夾的帳號；<paramref name="address"/> 是帳號本身的位址。</summary>
    public Task<TriageMailbox> MailboxAsync(string address = "me@example.com") =>
        WriteAsync(t =>
        {
            AccountId account = Store.AddAccount(t, new NewAccount(address, "Me", AccountProvider.Imap));
            FolderId inbox = Store.UpsertCollection(t, account, CollectionKind.Folder, "INBOX", "/", CollectionRole.Inbox);
            FolderId projects = Store.UpsertCollection(t, account, CollectionKind.Folder, "Projects", "/", CollectionRole.General);
            return new TriageMailbox(account, inbox, projects);
        });

    /// <summary>啟用或停用帳號的智慧整理。</summary>
    public void Enable(TriageMailbox mailbox, bool enabled = true, int dailyMessageLimit = SmartTriageLimits.DefaultDailyMessageLimit, decimal? dailyCostLimit = null) =>
        TriageSettings.Save(new SmartTriageAccountSettings(mailbox.Account, enabled, dailyMessageLimit, dailyCostLimit));

    /// <summary>
    /// 以同步的寫入路徑寫入一封郵件：<paramref name="arrivals"/> 時是新郵件步驟在初次同步已完成的資料夾寫入的（新到達），否則像回補。
    /// <paramref name="download"/> 時同時寫入內文（下載完成），否則內文還沒下載。
    /// </summary>
    public async Task<TriageMessage> DeliverAsync(
        TriageMailbox mailbox,
        string subject,
        string? text = "Hello",
        string? html = null,
        string from = "alice@example.com",
        bool arrivals = true,
        FolderId? folder = null,
        ImapFlagSet flags = ImapFlagSet.None,
        bool download = true)
    {
        var mime = new MimeMessage();
        mime.From.Add(new MailboxAddress("Alice", from));
        mime.To.Add(MailboxAddress.Parse("me@example.com"));
        mime.Subject = subject;
        mime.MessageId = Guid.NewGuid().ToString("N") + "@example.com";
        mime.Date = Clock.GetUtcNow();
        mime.Body = new BodyBuilder { TextBody = html is null ? text : null, HtmlBody = html }.ToMessageBody();

        FullMessageSummary summary = MimeTesting.Summary(mime, _nextUid++) with { Flags = flags };
        var writer = new FolderSyncWriter(Store, mailbox.Account, folder ?? mailbox.Inbox, uidValidity: 1, labels: null, arrivals);
        StoredMessage stored = await WriteAsync(t => writer.WriteMessage(t, summary, IncomingMessageMapper.Map(summary)));
        var thread = new ThreadId(Scalar<long>("SELECT thread_id FROM message WHERE id = @id", new { id = stored.Id.Value }));
        Content.Add(stored.Id, thread, mailbox.Account, subject, new EmailAddress("Alice", from), mime.Date);
        if (download)
        {
            await DownloadAsync(stored.Id, html ?? text ?? string.Empty, html is not null);
        }

        return new TriageMessage(stored.Id, thread);
    }

    /// <summary>
    /// 內文下載完成：寫入每個內文部分的內容（資料庫）。假的內容來源在提交之前就有內文，與產品的讀取一致：
    /// 背景的處理在提交之後被喚醒時一定讀得到。
    /// </summary>
    public async Task DownloadAsync(MessageId message, string body, bool html = false)
    {
        Content.SetBody(message, new BodyText("1", html ? BodyTextFormat.Html : BodyTextFormat.PlainText, body));
        StoredContent stored = await _content.WriteAsync(Encoding.UTF8.GetBytes(body), Token);
        List<string> sections = Query<string>("SELECT section FROM message_part WHERE message_id = @id AND role = 'body'", new { id = message.Value });
        Assert.NotEmpty(sections);
        await WriteAsync(t =>
        {
            foreach (string section in sections)
            {
                Store.WritePartContent(t, message, section, stored.Hash.Value, stored.Length);
            }

            return true;
        });
    }

    /// <summary>處理所有現在可以處理的郵件。</summary>
    public Task<int> ProcessAsync() => Worker.ProcessPendingAsync(Token);

    /// <summary>郵件在智慧整理中的狀態：(狀態, 原因, 重點)；沒有紀錄時為 <see langword="null"/>。</summary>
    public (string State, string? Reason, string? Gist)? Row(TriageMessage message) =>
        Query<(string, string?, string?)>("SELECT state, reason, gist FROM ai_triage WHERE message_id = @id", new { id = message.Message.Value })
            .Select(row => ((string, string?, string?)?)row)
            .SingleOrDefault();

    public Task<T> WriteAsync<T>(Func<IWriteTransaction, T> work) => Writer.ExecuteAsync(WritePriority.Sync, ChangeOrigin.Sync, work, Token);

    public List<T> Query<T>(string sql, object? parameters = null)
    {
        using SqliteConnection connection = _scratch.Connections.OpenReadConnection();
        return connection.Query<T>(sql, parameters).AsList();
    }

    public T Scalar<T>(string sql, object? parameters = null)
    {
        using SqliteConnection connection = _scratch.Connections.OpenReadConnection();
        return connection.ExecuteScalar<T>(sql, parameters)!;
    }

    /// <summary>以智慧整理的 JSON 回覆。</summary>
    public static FakeBehavior Triaged(string gist, string needsAction = "yes", string card = "null", AiUsage? usage = null) =>
        FakeAiAdapter.Reply($$$"""{"gist":"{{{gist}}}","needsAction":"{{{needsAction}}}","card":{{{card}}}}""", usage);

    /// <summary>請求中使用者訊息的文字。</summary>
    public static string UserText(FakeCall call) =>
        string.Concat(call.Request.Messages.SelectMany(m => m.Content).OfType<AiTextContent>().Select(c => c.Text));

    public void Dispose()
    {
        Worker.Dispose();
        Gateway.Dispose();
        Writer.Dispose();
        Reader.Dispose();
        _scratch.Dispose();
    }

    private AiModelProfile AddModel(AiProviderSettings provider, decimal? inputPrice, decimal? outputPrice)
    {
        AiModelProfile profile = AiSettings.AddModel(new AiModelProfileDraft(
            provider.Id,
            "model-" + provider.Name.ToLowerInvariant(),
            provider.Name + " model",
            ContextWindow: 100_000,
            MaxOutputTokens: 500,
            Capabilities: AiModelCapabilities.Streaming | AiModelCapabilities.UsageReporting,
            InputPricePerMillion: inputPrice,
            OutputPricePerMillion: outputPrice));
        AiSettings.SetDefaultModel(profile.Id);
        return profile;
    }
}

/// <summary>
/// 假的郵件內容：討論串的讀取、內文的讀取（有內文的郵件才是已下載）與閱讀的文字服務（原文是純文字內文，HTML 去掉標記）。
/// </summary>
internal sealed partial class TriageContent : IThreadReader, IMessageBodySource, IMessageTextSource
{
    private readonly Lock _gate = new();
    private readonly Dictionary<MessageId, (ThreadId Thread, AccountId Account, string Subject, ThreadMessage Message)> _messages = [];
    private readonly Dictionary<MessageId, BodyText> _bodies = [];

    public void Add(MessageId id, ThreadId thread, AccountId account, string subject, EmailAddress from, DateTimeOffset date)
    {
        lock (_gate)
        {
            _messages[id] = (thread, account, subject, new ThreadMessage(id, from, [new EmailAddress(null, "me@example.com")], [], date, true, false, [], BodyAvailability.HeadersOnly));
        }
    }

    public void SetBody(MessageId id, BodyText body)
    {
        lock (_gate)
        {
            _bodies[id] = body;
        }
    }

    public ValueTask<ThreadContent?> GetThreadAsync(ThreadId thread, CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            var entries = _messages.Values.Where(entry => entry.Thread == thread).ToList();
            return ValueTask.FromResult(entries.Count == 0
                ? null
                : new ThreadContent(thread, entries[0].Account, entries[0].Subject, [.. entries.Select(entry => entry.Message).OrderBy(m => m.Date)]));
        }
    }

    public ValueTask<MessageBody?> GetBodyAsync(MessageId message, CancellationToken cancellationToken) => ValueTask.FromResult<MessageBody?>(null);

    public ValueTask<BodyReadResult> ReadBodiesAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return ValueTask.FromResult(
                _bodies.TryGetValue(message, out BodyText? body) ? new BodyReadResult(BodyReadState.Available, [body], [])
                : _messages.ContainsKey(message) ? new BodyReadResult(BodyReadState.NotDownloaded, [], [])
                : new BodyReadResult(BodyReadState.NotFound, [], []));
        }
    }

    public Task<MessageText> GetTextAsync(MessageRenderRequest request, CancellationToken cancellationToken = default)
    {
        string original = string.Join("\n\n", request.Bodies.Select(b => b.Format == BodyTextFormat.Html ? Tags().Replace(b.Text, " ").Trim() : b.Text));
        return Task.FromResult(new MessageText(original, original));
    }

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();
}
