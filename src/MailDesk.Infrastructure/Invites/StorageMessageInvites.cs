using System.Text;
using System.Text.Json;
using Dapper;
using MailDesk.Core.Calendar;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;
using MailDesk.Core.Compose.Identities;
using MailDesk.Core.Content;
using MailDesk.Core.Invites;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sending.Freezing;
using MailDesk.Infrastructure.Invites.Calendar;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Content;
using MailDesk.Infrastructure.Storage.Drafts;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Invites;

/// <summary>
/// 以郵件資料庫、內容的下載與寄送的管線實作 <see cref="IMessageInvites"/>。答案記錄在 <c>invite_response</c>（只存在這台電腦）。
/// </summary>
/// <remarks>
/// <para>
/// 回覆不經撰寫檢視：在一個寫入交易中建立一份未修改的新信草稿（純文字的說明、寄給主辦人、帶 iTIP 回覆的行事曆部分），
/// 立即以凍結交給寄送的管線；凍結失敗時刪除這份草稿。未修改的草稿不會上傳到伺服器的草稿資料夾，
/// 所以回覆在凍結之前不會出現在其他地方。凍結之後與一般寄出的郵件相同：待寄匣、寄件副本、返回草稿都照常。
/// </para>
/// <para>
/// 有 <see cref="InviteCalendarPlanner"/> 時另有行事曆的部分：卡片的副本、衝突與可以加入的行事曆，以及回覆之後的寫入意圖。
/// 回覆在凍結並記錄答案之後才新增意圖，而且不因行事曆的錯誤或取消而改變回覆的結果：回覆的郵件照舊寄出。
/// </para>
/// <para>日誌只記錄郵件與寄送的識別碼與結果，不記錄位址、主旨與行事曆的內容。</para>
/// </remarks>
public sealed partial class StorageMessageInvites : IMessageInvites, IDisposable
{
    /// <summary>行事曆檔大於這個大小（伺服器提供的估計）時不下載也不解析。</summary>
    public const long MaxCalendarBytes = 1_000_000;

    /// <summary>找較新的版本時最多比對幾封郵件（依收信時間由新到舊）。</summary>
    public const int MaxVersionCandidates = 20;

    /// <summary>回覆的行事曆部分的類型：寄送的組裝依 <c>method</c> 參數把它放進 <c>multipart/alternative</c>。</summary>
    public const string ReplyContentType = "text/calendar; charset=utf-8; method=REPLY";

    /// <summary>回覆的行事曆部分在草稿中的檔名（返回草稿時撰寫檢視以它列出）。</summary>
    public const string ReplyFileName = "invite.ics";

    // 行事曆檔：類型是 text/calendar 或 application/ics，或檔名是 .ics（附件的類型常被寫成 application/octet-stream）
    internal const string CalendarPartCondition =
        "(p.content_type IN ('text/calendar', 'application/ics') OR lower(coalesce(p.file_name, '')) LIKE '%.ics')"
        + " AND (p.size IS NULL OR p.size <= 1000000)";

    // 孤兒（沒有副本的郵件）不提供，與討論串內容的規則相同
    private const string MessageSql =
        """
        SELECT m.id AS Id, m.account_id AS Account, m.thread_id AS Thread, m.header_message_id AS MessageIdHeader,
               m.reference_ids AS ReferenceIds
        FROM message m
        WHERE m.id = @id AND EXISTS (SELECT 1 FROM placement x WHERE x.message_id = m.id)
        """;

    // 內文中的部分（不是附件）優先：它帶 method 參數，是寄件者的程式為這封郵件產生的版本
    private const string PartsSql =
        "SELECT p.section AS Section, p.charset AS Charset FROM message_part p WHERE p.message_id = @id AND " + CalendarPartCondition
        + " ORDER BY CASE WHEN p.role = 'attachment' THEN 1 ELSE 0 END, length(p.section), p.section";

    private const string ResponseSql = "SELECT response FROM invite_response WHERE message_id = @id";

    // 驅動表是行事曆部分（很少），再以同一個討論串或寄件者是主辦人篩選
    private const string CandidatesSql =
        """
        SELECT DISTINCT m.id AS Id, m.thread_id AS Thread, m.received_at AS ReceivedAt
        FROM message_part p JOIN message m ON m.id = p.message_id
        WHERE
        """
        + " " + CalendarPartCondition +
        """
         AND m.account_id = @account AND m.id <> @id AND m.is_draft = 0
          AND EXISTS (SELECT 1 FROM placement x WHERE x.message_id = m.id)
          AND (m.thread_id = @thread
               OR (@organizer <> '' AND EXISTS (
                   SELECT 1 FROM json_each(m.addresses, '$.from') f WHERE lower(json_extract(f.value, '$.address')) = @organizer)))
        ORDER BY m.received_at DESC, m.id DESC
        LIMIT @limit
        """;

    private const string RecordSql =
        """
        INSERT INTO invite_response (message_id, uid, sequence, response, submission_id, responded_at)
        VALUES (@message, @uid, @sequence, @response, @submission, @now)
        ON CONFLICT (message_id) DO UPDATE SET
            uid = excluded.uid, sequence = excluded.sequence, response = excluded.response,
            submission_id = excluded.submission_id, responded_at = excluded.responded_at
        """;

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly IMessageContentService _content;
    private readonly IIdentityDirectory _identities;
    private readonly DraftStore _drafts;
    private readonly ISendFreezer _freezer;
    private readonly ContentStore _store;
    private readonly TimeProvider _time;
    private readonly RandomFill _random;
    private readonly ILogger<StorageMessageInvites> _logger;
    private readonly InviteCalendarPlanner? _calendar;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者（回覆的草稿與答案）。</param>
    /// <param name="content">行事曆檔尚未在本機時以它下載。</param>
    /// <param name="identities">寄件身分：判斷「我」是哪一位與會者、主辦人是不是自己。</param>
    /// <param name="drafts">草稿儲存：建立回覆的草稿，凍結失敗時刪除它。</param>
    /// <param name="freezer">凍結：把回覆交給寄送的管線。</param>
    /// <param name="store">內容檔案區：回覆的行事曆部分寫在這裡，成為草稿的附件內容。</param>
    /// <param name="timeProvider">現在的時間（回覆的 <c>DTSTAMP</c>、答案的時間）與本機時區（浮動時間與重複期限的日期）。</param>
    /// <param name="random">回覆的 Message-ID 的亂數來源；正式環境是密碼學等級的亂數。</param>
    /// <param name="logger">日誌。</param>
    /// <param name="calendar">行事曆的部分；沒有時（沒有行事曆同步的組態）卡片只有郵件中的邀請。由這個物件擁有並釋放。</param>
    public StorageMessageInvites(
        IStorageReader reader,
        IStorageWriter writer,
        IMessageContentService content,
        IIdentityDirectory identities,
        DraftStore drafts,
        ISendFreezer freezer,
        ContentStore store,
        TimeProvider timeProvider,
        RandomFill random,
        ILogger<StorageMessageInvites> logger,
        InviteCalendarPlanner? calendar = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(identities);
        ArgumentNullException.ThrowIfNull(drafts);
        ArgumentNullException.ThrowIfNull(freezer);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(timeProvider);
        ArgumentNullException.ThrowIfNull(random);
        ArgumentNullException.ThrowIfNull(logger);
        _reader = reader;
        _writer = writer;
        _content = content;
        _identities = identities;
        _drafts = drafts;
        _freezer = freezer;
        _store = store;
        _time = timeProvider;
        _random = random;
        _logger = logger;
        _calendar = calendar;
    }

    /// <inheritdoc/>
    public event EventHandler? CalendarChanged
    {
        add
        {
            if (_calendar is not null)
            {
                _calendar.Changed += value;
            }
        }

        remove
        {
            if (_calendar is not null)
            {
                _calendar.Changed -= value;
            }
        }
    }

    /// <inheritdoc/>
    public async Task<MessageInvite?> GetAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        Loaded? loaded = await LoadAsync(message, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return null;
        }

        InviteNewerVersion? newer = loaded.Invite.Invite.Method is InviteMethod.Request or InviteMethod.Cancel
            ? await NewerAsync(loaded, cancellationToken).ConfigureAwait(false)
            : null;
        return loaded.Invite with { Newer = newer, Calendar = await DescribeCalendarAsync(loaded, cancellationToken).ConfigureAwait(false) };
    }

    /// <inheritdoc/>
    public async Task<InviteCalendar?> GetCalendarAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        if (_calendar is null || await LoadAsync(message, cancellationToken).ConfigureAwait(false) is not { } loaded)
        {
            return null;
        }

        return await DescribeCalendarAsync(loaded, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc/>
    public async Task<CalendarWriteResult?> AddToCalendarAsync(MessageId message, CancellationToken cancellationToken = default)
    {
        if (_calendar is null || await LoadAsync(message, cancellationToken).ConfigureAwait(false) is not { } loaded)
        {
            return null;
        }

        return await _calendar.AddToDefaultAsync(loaded.Facts.Account, loaded.Text, message, loaded.Invite.Answer, cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => _calendar?.Dispose();

    /// <inheritdoc/>
    public async Task<InviteReplyResult> ReplyAsync(InviteReplyRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(request.Text);
        Loaded? loaded = await LoadAsync(request.Message, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return Rejected(request.Message, InviteReplyStatus.NoInvite);
        }

        if (loaded.Invite.ReplyTarget is not { } target || loaded.Identity is not { } identity)
        {
            return Rejected(request.Message, InviteReplyStatus.NotReplyable);
        }

        DateTimeOffset now = _time.GetUtcNow();
        string? calendar = InviteReplyCalendar.Build(loaded.Text, new EmailAddress(identity.DisplayName, identity.Address), request.Answer, now);
        if (calendar is null)
        {
            return Rejected(request.Message, InviteReplyStatus.Failed);
        }

        cancellationToken.ThrowIfCancellationRequested();
        StoredContent stored = await _store.WriteAsync(Encoding.UTF8.GetBytes(calendar), cancellationToken).ConfigureAwait(false);
        NewDraft draft = ReplyDraft(loaded, target, identity, request, stored);
        DraftId created = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => _drafts.Create(t, draft),
            cancellationToken).ConfigureAwait(false);

        // 草稿已經寫入：之後不再因取消而中斷，凍結或刪除它，不留下半途的草稿
        SendFreezeResult frozen = await _freezer.FreezeAsync(new SendFreezeRequest(created, ExpectedRevision: 1), CancellationToken.None).ConfigureAwait(false);
        if (frozen.Submission is not { } submission)
        {
            await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, t => _drafts.Delete(t, created), CancellationToken.None)
                .ConfigureAwait(false);
            return Rejected(request.Message, frozen.Status == SendFreezeStatus.IdentityUnavailable ? InviteReplyStatus.IdentityUnavailable : InviteReplyStatus.Failed);
        }

        await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Connection.Execute(
                RecordSql,
                new
                {
                    message = request.Message.Value,
                    uid = loaded.Invite.Invite.Uid,
                    sequence = loaded.Invite.Invite.Sequence,
                    response = Name(request.Answer),
                    submission = submission.Value,
                    now = now.ToUnixTimeMilliseconds(),
                },
                t.Transaction),
            CancellationToken.None).ConfigureAwait(false);
        LogReplyQueued(request.Message.Value, submission.Value);
        CalendarWriteResult? calendarWrite = await WriteCalendarAsync(loaded, request).ConfigureAwait(false);
        return new InviteReplyResult(InviteReplyStatus.Queued, submission) { Calendar = calendarWrite };
    }

    /// <inheritdoc/>
    public async Task<bool> ExportAsync(MessageId message, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Loaded? loaded = await LoadAsync(message, cancellationToken).ConfigureAwait(false);
        if (loaded is null)
        {
            return false;
        }

        await destination.WriteAsync(loaded.Bytes, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// 郵件中解析出邀請的那一份行事曆檔（與 <see cref="ExportAsync"/> 寫出的是同一份），以那個部分宣告的字元集解碼的原文；
    /// 沒有可以解析的邀請或無法下載時為 <see langword="null"/>。卡片上與行事曆有關的動作以它組成要寄的內容，
    /// 所以宣告 Big5 等字元集的邀請的標題與地點不會變成亂碼。
    /// </summary>
    internal async Task<string?> ReadCalendarTextAsync(MessageId message, CancellationToken cancellationToken = default) =>
        (await LoadAsync(message, cancellationToken).ConfigureAwait(false))?.Text;

    private static string Name(InviteAnswer answer) => answer switch
    {
        InviteAnswer.Accepted => "accepted",
        InviteAnswer.Tentative => "tentative",
        _ => "declined",
    };

    private static InviteAnswer? Answer(string? name) => name switch
    {
        "accepted" => InviteAnswer.Accepted,
        "tentative" => InviteAnswer.Tentative,
        "declined" => InviteAnswer.Declined,
        _ => null,
    };

    private static InviteAnswer? Answer(InviteParticipation participation) => participation switch
    {
        InviteParticipation.Accepted => InviteAnswer.Accepted,
        InviteParticipation.Tentative => InviteAnswer.Tentative,
        InviteParticipation.Declined => InviteAnswer.Declined,
        _ => null,
    };

    /// <summary>
    /// 「我」是誰、能不能回覆：主辦人不能是自己；帳號的身分中出現在與會者裡的那一個（依身分的排序）是寄件身分，
    /// 都不在時以帳號身分回覆並標示不是與會者。
    /// </summary>
    private static (InviteReplyTarget? Target, InviteReplyBlock Block, SendingIdentity? Identity) Plan(
        CalendarInvite invite,
        AccountId account,
        IReadOnlyList<SendingIdentity> identities)
    {
        if (invite.Method != InviteMethod.Request)
        {
            return (null, invite.Method == InviteMethod.Cancel ? InviteReplyBlock.Cancelled : InviteReplyBlock.NotARequest, null);
        }

        if (invite.IsCancelled)
        {
            return (null, InviteReplyBlock.Cancelled, null);
        }

        if (invite.Organizer is not { Address.Length: > 0 } organizer)
        {
            return (null, InviteReplyBlock.NoOrganizer, null);
        }

        if (MyAddresses.From(identities).IsMe(organizer.Address))
        {
            return (null, InviteReplyBlock.OrganizerIsMe, null);
        }

        List<SendingIdentity> mine = [.. identities.Where(identity => identity.Account == account)];
        SendingIdentity? attendee = mine.FirstOrDefault(identity =>
            invite.Attendees.Any(item => item.Person.Address.Length > 0 && AddressEquivalence.AreEquivalent(item.Person.Address, identity.Address)));
        SendingIdentity? chosen = attendee ?? mine.FirstOrDefault(identity => identity.IsAccountIdentity) ?? mine.FirstOrDefault();
        if (chosen is null)
        {
            return (null, InviteReplyBlock.NoIdentity, null);
        }

        var target = new InviteReplyTarget(new EmailAddress(organizer.Name, organizer.Address), chosen.Id, chosen.Address, IsAttendee: attendee is not null);
        return (target, InviteReplyBlock.None, chosen);
    }

    /// <summary>編輯器的文件模型：每一行一個段落（空行是沒有內容的段落）。返回草稿時撰寫檢視以它開啟。</summary>
    internal static string PlainDocument(string text)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WriteString("type", "doc");
            writer.WriteStartArray("content");
            foreach (string line in text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n'))
            {
                writer.WriteStartObject();
                writer.WriteString("type", "paragraph");
                if (line.Length > 0)
                {
                    writer.WriteStartArray("content");
                    writer.WriteStartObject();
                    writer.WriteString("type", "text");
                    writer.WriteString("text", line);
                    writer.WriteEndObject();
                    writer.WriteEndArray();
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static Encoding EncodingOf(string? charset) =>
        MailCharsets.TryResolve(charset, out Encoding? declared) ? MailCharsets.Lenient(declared) : MailCharsets.Lenient(Encoding.UTF8);

    private NewDraft ReplyDraft(Loaded loaded, InviteReplyTarget target, SendingIdentity identity, InviteReplyRequest request, StoredContent stored)
    {
        // 回覆接在邀請的討論串之後：In-Reply-To 是邀請，References 是邀請的 References 加上邀請（超過上限時保留第一個與最後幾個）
        List<string> references = [.. loaded.Facts.References];
        if (loaded.Facts.MessageIdHeader is { Length: > 0 } header)
        {
            references.Add(header);
        }

        if (references.Count > DraftReferences.MaxReferences)
        {
            references = [references[0], .. references.Skip(references.Count - (DraftReferences.MaxReferences - 1))];
        }

        return new NewDraft(loaded.Facts.Account, DraftKind.New, DraftMessageId.Create(identity.Address, _random), DraftFormat.Plain)
        {
            Identity = identity.Id,
            Addresses = new DraftAddresses([target.Organizer], [], []),
            Subject = request.Subject,
            Document = PlainDocument(request.Text),
            BodyText = request.Text,
            InReplyTo = loaded.Facts.MessageIdHeader,
            References = references,
            Attachments =
            [
                new NewDraftAttachment(ReplyFileName, ReplyContentType, DraftAttachmentSource.Message)
                {
                    ContentHash = stored.Hash.Value,
                    Size = stored.Length,
                    SourceMessage = loaded.Facts.Id,
                },
            ],
        };
    }

    /// <summary>卡片的行事曆部分；讀取失敗時當作沒有（卡片仍然顯示郵件中的邀請），只有取消會傳出。</summary>
    private async Task<InviteCalendar?> DescribeCalendarAsync(Loaded loaded, CancellationToken cancellationToken)
    {
        if (_calendar is null)
        {
            return null;
        }

        try
        {
            return await _calendar.DescribeAsync(loaded.Facts.Account, loaded.Text, loaded.Invite, loaded.MyAddresses, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
#pragma warning disable CA1031 // 行事曆的部分是附加的資訊：讀不到時卡片照常顯示邀請
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogCalendarUnavailable(loaded.Facts.Id.Value, exception);
            return null;
        }
    }

    /// <summary>
    /// 回覆已經凍結之後的行事曆寫入：不再因取消而中斷，任何錯誤都只記錄，回覆的結果不變。
    /// </summary>
    private async Task<CalendarWriteResult?> WriteCalendarAsync(Loaded loaded, InviteReplyRequest request)
    {
        if (_calendar is null)
        {
            return null;
        }

        try
        {
            return await _calendar.RecordAnswerAsync(loaded.Facts.Account, loaded.Text, request.Message, request.Answer, request.AddToCalendar, CancellationToken.None)
                .ConfigureAwait(false);
        }
#pragma warning disable CA1031 // 行事曆的寫入失敗不影響已經交給寄送的回覆
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogCalendarWriteFailed(request.Message.Value, exception);
            return null;
        }
    }

    private InviteReplyResult Rejected(MessageId message, InviteReplyStatus status)
    {
        LogReplyNotQueued(message.Value, status);
        return new InviteReplyResult(status);
    }

    /// <summary>
    /// 讀取郵件、它的行事曆檔（依偏好的順序，第一份能解析的）、本機的答案與回覆的計畫；沒有時為 <see langword="null"/>。
    /// </summary>
    private async Task<Loaded?> LoadAsync(MessageId message, CancellationToken cancellationToken)
    {
        (MessageFacts? facts, List<PartRow> parts, string? response) = await _reader.ReadAsync(
            (connection, transaction) => (
                connection.QuerySingleOrDefault<MessageFacts>(MessageSql, new { id = message.Value }, transaction),
                connection.Query<PartRow>(PartsSql, new { id = message.Value }, transaction).AsList(),
                connection.ExecuteScalar<string?>(ResponseSql, new { id = message.Value }, transaction)),
            cancellationToken).ConfigureAwait(false);
        if (facts is null || parts.Count == 0)
        {
            return null;
        }

        if (await ParseFirstAsync(message, parts, cancellationToken).ConfigureAwait(false) is not { } parsed)
        {
            return null;
        }

        IReadOnlyList<SendingIdentity> identities = await _identities.ListAsync(cancellationToken).ConfigureAwait(false);
        AccountId account = new(facts.Account);
        (InviteReplyTarget? target, InviteReplyBlock block, SendingIdentity? identity) = Plan(parsed.Invite, account, identities);
        InviteAnswer? answer = Answer(response) ?? Mine(parsed.Invite, account, identities);
        var invite = new MessageInvite(message, parsed.Invite)
        {
            Answer = answer,
            ReplyTarget = target,
            ReplyBlock = block,
            OrganizerIsMe = parsed.Invite.Organizer is { Address.Length: > 0 } organizer && MyAddresses.From(identities).IsMe(organizer.Address),
        };
        string[] addresses = [.. identities.Where(item => item.Account == account).Select(item => item.Address)];
        return new Loaded(facts.ToFacts(), parsed.Bytes, parsed.Text, invite, identity, addresses);
    }

    /// <summary>檔案中我的與會者（帳號的任何身分）的答覆狀態。</summary>
    private static InviteAnswer? Mine(CalendarInvite invite, AccountId account, IReadOnlyList<SendingIdentity> identities)
    {
        var mine = new MyAddresses(identities.Where(identity => identity.Account == account).Select(identity => identity.Address));
        return invite.Attendees.FirstOrDefault(item => item.Person.Address.Length > 0 && mine.IsMe(item.Person.Address)) is { } attendee
            ? Answer(attendee.Participation)
            : null;
    }

    private async Task<ParsedPart?> ParseFirstAsync(MessageId message, List<PartRow> parts, CancellationToken cancellationToken)
    {
        foreach (PartRow part in parts)
        {
            using var buffer = new MemoryStream();
            ContentOutcome outcome = await _content.DownloadPartAsync(message, part.Section, buffer, progress: null, cancellationToken).ConfigureAwait(false);
            if (outcome != ContentOutcome.Completed)
            {
                LogPartUnavailable(message.Value, outcome);
                continue;
            }

            if (buffer.Length > MaxCalendarBytes)
            {
                continue;
            }

            byte[] bytes = buffer.ToArray();
            string text = EncodingOf(part.Charset).GetString(bytes).TrimStart('﻿');
            if (CalendarInviteParser.Parse(text, _time.LocalTimeZone) is { } invite)
            {
                return new ParsedPart(bytes, text, invite);
            }

            LogPartNotParsed(message.Value);
        }

        return null;
    }

    /// <summary>
    /// 同一個 <c>UID</c>、在同一個討論串或主辦人相同的邀請與取消中，比這一份新的最新那一份。
    /// 候選是同一個帳號中有行事曆檔、在同一個討論串或寄件者是主辦人的郵件，依收信時間由新到舊最多 <see cref="MaxVersionCandidates"/> 封。
    /// </summary>
    private async Task<InviteNewerVersion?> NewerAsync(Loaded loaded, CancellationToken cancellationToken)
    {
        CalendarInvite current = loaded.Invite.Invite;
        string organizer = current.Organizer?.Address.ToLowerInvariant() ?? string.Empty;
        List<CandidateRow> candidates = await _reader.ReadAsync(
            (connection, transaction) => connection.Query<CandidateRow>(
                CandidatesSql,
                new
                {
                    id = loaded.Facts.Id.Value,
                    account = loaded.Facts.Account.Value,
                    thread = loaded.Facts.Thread.Value,
                    organizer,
                    limit = MaxVersionCandidates,
                },
                transaction).AsList(),
            cancellationToken).ConfigureAwait(false);

        CalendarInvite newest = current;
        CandidateRow? newestRow = null;
        foreach (CandidateRow candidate in candidates)
        {
            List<PartRow> parts = await _reader.ReadAsync(
                (connection, transaction) => connection.Query<PartRow>(PartsSql, new { id = candidate.Id }, transaction).AsList(),
                cancellationToken).ConfigureAwait(false);
            if (await ParseFirstAsync(new MessageId(candidate.Id), parts, cancellationToken).ConfigureAwait(false) is not { } parsed)
            {
                continue;
            }

            CalendarInvite other = parsed.Invite;
            bool related = candidate.Thread == loaded.Facts.Thread.Value
                || (organizer.Length > 0 && other.Organizer is { } person && AddressEquivalence.AreEquivalent(person.Address, organizer));
            if (related && other.Method is (InviteMethod.Request or InviteMethod.Cancel) && other.IsNewerThan(newest))
            {
                newest = other;
                newestRow = candidate;
            }
        }

        return newestRow is null
            ? null
            : new InviteNewerVersion(new MessageId(newestRow.Id), new ThreadId(newestRow.Thread), newest.Method == InviteMethod.Cancel);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "The invite reply for message {MessageId} was frozen into submission {SubmissionId}")]
    private partial void LogReplyQueued(long messageId, long submissionId);

    [LoggerMessage(Level = LogLevel.Information, Message = "The invite reply for message {MessageId} was not sent: {Status}")]
    private partial void LogReplyNotQueued(long messageId, InviteReplyStatus status);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A calendar part of message {MessageId} is not available: {Outcome}")]
    private partial void LogPartUnavailable(long messageId, ContentOutcome outcome);

    [LoggerMessage(Level = LogLevel.Debug, Message = "A calendar part of message {MessageId} could not be parsed")]
    private partial void LogPartNotParsed(long messageId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The calendar state of the invite in message {MessageId} could not be read")]
    private partial void LogCalendarUnavailable(long messageId, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The calendar write after the invite reply for message {MessageId} failed; the reply is still sent")]
    private partial void LogCalendarWriteFailed(long messageId, Exception exception);

    /// <summary>郵件的事實：回覆的帳號、討論串與 References 需要它們。</summary>
    private sealed record Facts(MessageId Id, AccountId Account, ThreadId Thread, string? MessageIdHeader, IReadOnlyList<string> References);

    /// <summary>讀到的邀請：行事曆檔的位元組與文字、介面的模型、回覆的寄件身分與帳號的所有身分的位址。</summary>
    private sealed record Loaded(Facts Facts, byte[] Bytes, string Text, MessageInvite Invite, SendingIdentity? Identity, IReadOnlyList<string> MyAddresses);

    private sealed record ParsedPart(byte[] Bytes, string Text, CalendarInvite Invite);

#pragma warning disable CA1812 // 由 Dapper 以反射建立
    private sealed class MessageFacts
    {
        public long Id { get; init; }

        public long Account { get; init; }

        public long Thread { get; init; }

        public string? MessageIdHeader { get; init; }

        public string ReferenceIds { get; init; } = "[]";

        public Facts ToFacts()
        {
            string[] references;
            try
            {
                references = JsonSerializer.Deserialize<string[]>(ReferenceIds) ?? [];
            }
            catch (JsonException)
            {
                references = [];
            }

            return new Facts(new MessageId(Id), new AccountId(Account), new ThreadId(Thread), MessageIdHeader, references);
        }
    }

    private sealed class PartRow
    {
        public string Section { get; init; } = string.Empty;

        public string? Charset { get; init; }
    }

    private sealed class CandidateRow
    {
        public long Id { get; init; }

        public long Thread { get; init; }

        public long ReceivedAt { get; init; }
    }
#pragma warning restore CA1812
}
