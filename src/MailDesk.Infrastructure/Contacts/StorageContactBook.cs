using System.Globalization;
using System.Text;
using System.Text.Json;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Contacts;

/// <summary>收件者自動完成要合併的本機聯絡人：手動聯絡人的每個位址，以及被隱藏的往來擷取位址。</summary>
public interface IRecipientContactSource
{
    /// <summary>目前的手動聯絡人位址與隱藏的位址；可以從任何執行緒呼叫。</summary>
    Task<RecipientContactSnapshot> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>手動聯絡人的一個位址與聯絡人的名稱。</summary>
/// <param name="Address">位址（使用者輸入的形式）。</param>
/// <param name="DisplayName">聯絡人的顯示名稱；沒有時為 <see langword="null"/>。</param>
public sealed record RecipientContactAddress(string Address, string? DisplayName);

/// <summary>自動完成合併本機聯絡人時需要的資料。</summary>
/// <param name="Addresses">每個手動聯絡人的每個位址。</param>
/// <param name="Hidden">被隱藏的往來擷取位址（轉為小寫）。</param>
public sealed record RecipientContactSnapshot(IReadOnlyList<RecipientContactAddress> Addresses, IReadOnlySet<string> Hidden);

/// <summary>
/// 以郵件資料庫實作的本機聯絡人：手動聯絡人與隱藏的位址存在 <c>contact</c> 與 <c>contact_hidden</c>，
/// 往來擷取直接讀各帳號的收件者歷史。寫入是互動優先級、來源為本機操作的交易；這兩張表不屬於郵件，寫入不產生郵件的變更。
/// </summary>
/// <remarks>
/// 清單、搜尋與匯出都讀出全部的手動聯絡人與收件者歷史後在程式中合併：兩者都是數千筆以內的資料，
/// 讀取與合併是毫秒等級，不需要另外的索引。近期往來的討論串以本機搜尋（<c>from:</c> 與 <c>to:</c> 該位址的相等比較）
/// 在同一個讀取交易中查詢，不經過會在伺服器上搜尋的清單來源。
/// </remarks>
public sealed class StorageContactBook : IContactBook, IRecipientContactSource
{
    private const string ContactsSql =
        "SELECT id, display_name, emails, phones, company, job_title, note, created_at, modified_at FROM contact ORDER BY id";

    private const string InteractionsSql =
        """
        SELECT r.account_id, a.display_name, a.address, r.address, r.sent_count, r.received_count, r.last_seen_at
        FROM recipient r JOIN account a ON a.id = r.account_id
        WHERE r.address IN (SELECT value FROM json_each(@addresses))
        ORDER BY a.sort_order, a.id, r.address
        """;

    private const string InsertSql =
        """
        INSERT INTO contact (display_name, emails, phones, company, job_title, note, created_at, modified_at)
        VALUES (@name, @emails, @phones, @company, @title, @note, @now, @now)
        RETURNING id
        """;

    private const string UpdateSql =
        """
        UPDATE contact SET display_name = @name, emails = @emails, phones = @phones, company = @company,
            job_title = @title, note = @note, modified_at = @now
        WHERE id = @id
        """;

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;
    private readonly Encoding _fallback;
    private readonly CultureInfo _culture;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="time">建立與修改的時間。</param>
    /// <param name="fallback">
    /// 匯入的檔案沒有 BOM、又不是合法的 UTF-8 時的編碼；沒有指定時是 Windows 系統的 ANSI 字碼頁（「非 Unicode 程式的語言」），
    /// 與介面語言無關：舊的 vCard 多半是同一台電腦上的舊程式以系統字碼頁寫出的。
    /// </param>
    /// <param name="culture">清單排序的文化；沒有指定時是目前的文化。</param>
    public StorageContactBook(IStorageReader reader, IStorageWriter writer, TimeProvider time, Encoding? fallback = null, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(time);
        _reader = reader;
        _writer = writer;
        _time = time;
        _culture = culture ?? CultureInfo.CurrentCulture;
        _fallback = fallback ?? SystemAnsiEncoding();
    }

    public event EventHandler? Changed;

    public async Task<IReadOnlyList<ContactSummary>> ListAsync(string search, bool includeHidden, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(search);
        Snapshot snapshot = await _reader.ReadAsync(Snapshot.Read, cancellationToken).ConfigureAwait(false);
        return [.. Sorted(snapshot.Summaries().Where(summary => (includeHidden || !summary.IsHidden) && ContactValidation.Matches(summary, search)))];
    }

    public Task<ContactDetails?> GetDetailsAsync(ContactKey key, CancellationToken cancellationToken = default) =>
        _reader.ReadAsync((connection, transaction) => ReadDetails(connection, transaction, key, cancellationToken), cancellationToken);

    public async Task<Contact> CreateAsync(ContactFields fields, CancellationToken cancellationToken = default)
    {
        ContactFields normalized = Checked(fields);
        Contact created = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                ThrowIfInUse(normalized, ReadContacts(t.Connection, t.Transaction), except: null);
                long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
                long id = t.Int64(InsertSql, Parameters(normalized, now));
                return ToContact(new ContactRow(new ContactId(id), normalized, now, now));
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return created;
    }

    public async Task<Contact> UpdateAsync(ContactId contact, ContactFields fields, CancellationToken cancellationToken = default)
    {
        ContactFields normalized = Checked(fields);
        Contact updated = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t =>
            {
                List<ContactRow> contacts = ReadContacts(t.Connection, t.Transaction);
                ContactRow existing = contacts.Find(row => row.Id == contact) ?? throw new KeyNotFoundException($"Contact {contact.Value} does not exist.");
                ThrowIfInUse(normalized, contacts, except: contact);
                long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
                t.Execute(UpdateSql, [.. Parameters(normalized, now), ("@id", contact.Value)]);
                return ToContact(existing with { Fields = normalized, ModifiedAt = now });
            },
            cancellationToken).ConfigureAwait(false);
        Changed?.Invoke(this, EventArgs.Empty);
        return updated;
    }

    public async Task<bool> DeleteAsync(ContactId contact, CancellationToken cancellationToken = default)
    {
        bool deleted = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Execute("DELETE FROM contact WHERE id = @id", ("@id", contact.Value)) > 0,
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return deleted;
    }

    public Task HideAsync(string address, CancellationToken cancellationToken = default)
    {
        string normalized = RequiredAddress(address);
        return WriteAsync(
            t => t.Execute(
                "INSERT INTO contact_hidden (address, hidden_at) VALUES (@address, @now) ON CONFLICT (address) DO NOTHING",
                ("@address", normalized),
                ("@now", _time.GetUtcNow().ToUnixTimeMilliseconds())) > 0,
            cancellationToken);
    }

    public Task UnhideAsync(string address, CancellationToken cancellationToken = default)
    {
        string normalized = RequiredAddress(address);
        return WriteAsync(t => t.Execute("DELETE FROM contact_hidden WHERE address = @address", ("@address", normalized)) > 0, cancellationToken);
    }

    public async Task<ContactImportResult> ImportVCardAsync(ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<ContactFields> cards = VCardReader.Read(content.Span, _fallback);
        ContactImportResult result = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => Import(t, cards),
            cancellationToken).ConfigureAwait(false);
        if (result.Created + result.Updated > 0)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }

        return result;
    }

    public async Task<ContactExport> ExportVCardAsync(IReadOnlyCollection<ContactKey>? keys, CancellationToken cancellationToken = default)
    {
        Snapshot snapshot = await _reader.ReadAsync(Snapshot.Read, cancellationToken).ConfigureAwait(false);
        HashSet<ContactKey>? wanted = keys is null ? null : [.. keys];
        Dictionary<ContactId, ContactFields> fields = snapshot.Contacts.ToDictionary(row => row.Id, row => row.Fields);
        List<ContactFields> cards = [.. Sorted(snapshot.Summaries().Where(summary => wanted?.Contains(summary.Key) ?? !summary.IsHidden))
            .Select(summary => summary.Key.Contact is { } id
                ? fields[id]
                : new ContactFields { DisplayName = summary.DisplayName, EmailAddresses = summary.Addresses })];
        return new ContactExport(VCardWriter.Write(cards), cards.Count);
    }

    public async Task<RecipientContactSnapshot> GetAsync(CancellationToken cancellationToken = default)
    {
        (List<ContactRow> contacts, HashSet<string> hidden) = await _reader.ReadAsync(
            (connection, transaction) => (ReadContacts(connection, transaction), ReadHidden(connection, transaction)),
            cancellationToken).ConfigureAwait(false);
        return new RecipientContactSnapshot(
            [.. contacts.SelectMany(row => row.Fields.EmailAddresses.Select(address =>
                new RecipientContactAddress(address, row.Fields.DisplayName.Length > 0 ? row.Fields.DisplayName : null)))],
            hidden);
    }

    private static ContactFields Checked(ContactFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ContactFields normalized = fields.Normalize();
        IReadOnlyList<ContactProblem> problems = ContactValidation.Validate(normalized);
        return problems.Count == 0 ? normalized : throw new ContactValidationException(problems);
    }

    /// <summary>一個位址只能屬於一個手動聯絡人；<paramref name="except"/> 是正在修改的聯絡人本身。</summary>
    private static void ThrowIfInUse(ContactFields fields, List<ContactRow> contacts, ContactId? except)
    {
        Dictionary<string, ContactId> owners = Owners(contacts.Where(row => row.Id != except));
        List<ContactProblem> problems = [.. fields.EmailAddresses
            .Where(address => owners.ContainsKey(ContactAddresses.Normalize(address)))
            .Select(address => new ContactProblem(ContactProblemKind.AddressInUse, address, owners[ContactAddresses.Normalize(address)]))];
        if (problems.Count > 0)
        {
            throw new ContactValidationException(problems);
        }
    }

    private static Dictionary<string, ContactId> Owners(IEnumerable<ContactRow> contacts)
    {
        var owners = new Dictionary<string, ContactId>(StringComparer.Ordinal);
        foreach (ContactRow row in contacts)
        {
            foreach (string address in row.Fields.EmailAddresses)
            {
                owners.TryAdd(ContactAddresses.Normalize(address), row.Id);
            }
        }

        return owners;
    }

    /// <summary>
    /// 在寫入交易中合併每張卡片：卡片的位址已屬於某個手動聯絡人時合併到卡片中最先出現的那一個聯絡人
    /// （屬於其他聯絡人的位址不搬動），否則新增。合併補上新的位址與電話，只填入原本空白的欄位。
    /// </summary>
    private ContactImportResult Import(IWriteTransaction transaction, IReadOnlyList<ContactFields> cards)
    {
        List<ContactRow> contacts = ReadContacts(transaction.Connection, transaction.Transaction);
        Dictionary<ContactId, ContactRow> byId = contacts.ToDictionary(row => row.Id);
        Dictionary<string, ContactId> owners = Owners(contacts);
        long now = _time.GetUtcNow().ToUnixTimeMilliseconds();
        int created = 0, updated = 0, unchanged = 0, skipped = 0;
        foreach (ContactFields card in cards)
        {
            List<string> addresses = UsableAddresses(card.EmailAddresses);
            if (addresses.Count == 0)
            {
                skipped++;
                continue;
            }

            ContactId? target = addresses.Select(address => owners.TryGetValue(ContactAddresses.Normalize(address), out ContactId owner) ? owner : (ContactId?)null)
                .FirstOrDefault(owner => owner is not null);
            if (target is not { } id)
            {
                ContactFields fields = card with { EmailAddresses = addresses };
                long newId = transaction.Int64(InsertSql, Parameters(fields, now));
                var row = new ContactRow(new ContactId(newId), fields, now, now);
                byId[row.Id] = row;
                foreach (string address in addresses)
                {
                    owners[ContactAddresses.Normalize(address)] = row.Id;
                }

                created++;
                continue;
            }

            ContactRow existing = byId[id];
            ContactFields merged = Merge(existing.Fields, card, addresses.Where(address => !owners.ContainsKey(ContactAddresses.Normalize(address))));
            if (merged.Equals(existing.Fields))
            {
                unchanged++;
                continue;
            }

            transaction.Execute(UpdateSql, [.. Parameters(merged, now), ("@id", id.Value)]);
            byId[id] = existing with { Fields = merged, ModifiedAt = now };
            foreach (string address in merged.EmailAddresses)
            {
                owners.TryAdd(ContactAddresses.Normalize(address), id);
            }

            updated++;
        }

        return new ContactImportResult(cards.Count, created, updated, unchanged, skipped);
    }

    /// <summary>卡片中格式合法的位址，同一個位址（不分大小寫）只留第一次出現的。</summary>
    private static List<string> UsableAddresses(IReadOnlyList<string> addresses)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        return [.. addresses.Where(address => AddressValidation.IsValid(address) && seen.Add(ContactAddresses.Normalize(address)))];
    }

    private static ContactFields Merge(ContactFields existing, ContactFields card, IEnumerable<string> newAddresses)
    {
        var phoneKeys = new HashSet<string>(existing.PhoneNumbers.Select(PhoneKey), StringComparer.Ordinal);
        return existing with
        {
            DisplayName = existing.DisplayName.Length > 0 ? existing.DisplayName : card.DisplayName,
            EmailAddresses = [.. existing.EmailAddresses, .. newAddresses],
            PhoneNumbers = [.. existing.PhoneNumbers, .. card.PhoneNumbers.Where(phone => phoneKeys.Add(PhoneKey(phone)))],
            Company = existing.Company.Length > 0 ? existing.Company : card.Company,
            JobTitle = existing.JobTitle.Length > 0 ? existing.JobTitle : card.JobTitle,
            Note = existing.Note.Length > 0 ? existing.Note : card.Note,
        };
    }

    /// <summary>電話的比對形式：只留數字與開頭的 <c>+</c>，所以 <c>02-1234 5678</c> 與 <c>0212345678</c> 是同一支電話。</summary>
    private static string PhoneKey(string phone)
    {
        string digits = new([.. phone.Where(c => char.IsAsciiDigit(c) || c == '+')]);
        return digits.Length > 0 ? digits : phone;
    }

    private ContactDetails? ReadDetails(SqliteConnection connection, SqliteTransaction transaction, ContactKey key, CancellationToken cancellationToken)
    {
        List<ContactRow> contacts = ReadContacts(connection, transaction);
        ContactSummary summary;
        Contact? contact = null;
        if (key.Contact is { } id)
        {
            if (contacts.Find(row => row.Id == id) is not { } row)
            {
                return null;
            }

            contact = ToContact(row);
            summary = Snapshot.ManualSummary(row);
        }
        else if (key.Address is { } address)
        {
            if (Owners(contacts).ContainsKey(address)
                || Snapshot.ReadHarvested(connection, transaction, address).GetValueOrDefault(address) is not { } harvested)
            {
                return null;
            }

            summary = Snapshot.HarvestedSummary(harvested, ReadHidden(connection, transaction));
        }
        else
        {
            return null;
        }

        List<string> normalized = [.. summary.Addresses.Select(ContactAddresses.Normalize).Distinct(StringComparer.Ordinal)];
        return new ContactDetails(
            summary,
            contact,
            ReadInteractions(connection, transaction, normalized),
            RecentThreads(connection, transaction, normalized, cancellationToken));
    }

    private static List<ContactInteraction> ReadInteractions(SqliteConnection connection, SqliteTransaction transaction, List<string> addresses)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = InteractionsSql;
        command.Parameters.AddWithValue("@addresses", MailSql.JsonArray(addresses));
        using SqliteDataReader reader = command.ExecuteReader();
        var interactions = new List<ContactInteraction>();
        while (reader.Read())
        {
            string accountName = reader.GetString(1);
            interactions.Add(new ContactInteraction(
                new AccountId(reader.GetInt64(0)),
                string.IsNullOrWhiteSpace(accountName) ? reader.GetString(2) : accountName,
                reader.GetString(3),
                reader.GetInt64(4),
                reader.GetInt64(5),
                DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(6))));
        }

        return interactions;
    }

    /// <summary>所有帳號的所有郵件中，寄件者或收件者（To、Cc、Bcc）是任何一個位址的討論串，依最後時間由新到舊。</summary>
    private List<ThreadSummary> RecentThreads(SqliteConnection connection, SqliteTransaction transaction, List<string> addresses, CancellationToken cancellationToken)
    {
        SearchNode query = SearchOr.Combine(addresses.SelectMany(address => (SearchNode[])
        [
            new SearchTerm(SearchField.From, address, isPhrase: true),
            new SearchTerm(SearchField.To, address, isPhrase: true),
        ]))!;
        var view = new MailboxView(MailboxViewKind.AllMail) { SearchText = query.ToQueryText() };
        var search = new LocalSearch(NoSearchTextNormalizer.Instance, indexStatus: null, new SearchCoverageCache(NoChanges.Instance, indexStatus: null), _time, _culture);
        LocalSearchRead read = search.ReadPage(connection, transaction, view, ThreadSortKey.Top, ContactDetails.RecentThreadLimit, coverageVersion: null, cancellationToken);
        return read.State == SearchResultState.Completed ? read.Items : [];
    }

    private IEnumerable<ContactSummary> Sorted(IEnumerable<ContactSummary> summaries) => summaries
        .OrderBy(summary => summary.Title, StringComparer.Create(_culture, ignoreCase: true))
        .ThenBy(summary => summary.PrimaryAddress, StringComparer.OrdinalIgnoreCase)
        .ThenBy(summary => summary.Key.Contact?.Value ?? long.MaxValue);

    private async Task WriteAsync(Func<IWriteTransaction, bool> work, CancellationToken cancellationToken)
    {
        if (await _writer.ExecuteAsync(WritePriority.Interactive, ChangeOrigin.LocalAction, work, cancellationToken).ConfigureAwait(false))
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string RequiredAddress(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string normalized = ContactAddresses.Normalize(address);
        return normalized.Length > 0 ? normalized : throw new ArgumentException("An address is required.", nameof(address));
    }

    private static (string Name, object? Value)[] Parameters(ContactFields fields, long now) =>
    [
        ("@name", fields.DisplayName),
        ("@emails", MailSql.JsonArray(fields.EmailAddresses)),
        ("@phones", MailSql.JsonArray(fields.PhoneNumbers)),
        ("@company", fields.Company),
        ("@title", fields.JobTitle),
        ("@note", fields.Note),
        ("@now", now),
    ];

    private static Contact ToContact(ContactRow row) =>
        new(row.Id, row.Fields, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), DateTimeOffset.FromUnixTimeMilliseconds(row.ModifiedAt));

    private static List<ContactRow> ReadContacts(SqliteConnection connection, SqliteTransaction transaction)
    {
        using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = ContactsSql;
        using SqliteDataReader reader = command.ExecuteReader();
        var rows = new List<ContactRow>();
        while (reader.Read())
        {
            rows.Add(new ContactRow(
                new ContactId(reader.GetInt64(0)),
                new ContactFields
                {
                    DisplayName = reader.GetString(1),
                    EmailAddresses = JsonSerializer.Deserialize<string[]>(reader.GetString(2)) ?? [],
                    PhoneNumbers = JsonSerializer.Deserialize<string[]>(reader.GetString(3)) ?? [],
                    Company = reader.GetString(4),
                    JobTitle = reader.GetString(5),
                    Note = reader.GetString(6),
                },
                reader.GetInt64(7),
                reader.GetInt64(8)));
        }

        return rows;
    }

    private static HashSet<string> ReadHidden(SqliteConnection connection, SqliteTransaction transaction) =>
        new(connection.Query<string>("SELECT address FROM contact_hidden", transaction: transaction), StringComparer.Ordinal);

    /// <summary>
    /// 字碼頁提供者對字碼頁 0 在 Windows 上傳回系統目前的 ANSI 字碼頁，不受執行緒文化影響；其他平台傳回
    /// <see langword="null"/>。系統字碼頁設為 UTF-8 時檔案已經不是合法的 UTF-8，改用 windows-1252，至少西歐文字可以還原。
    /// </summary>
    private static Encoding SystemAnsiEncoding() =>
        CodePagesEncodingProvider.Instance.GetEncoding(0) is { CodePage: not 65001 } encoding ? encoding : MailCharsets.Windows1252;

    private sealed record ContactRow(ContactId Id, ContactFields Fields, long CreatedAt, long ModifiedAt);

    /// <summary>一個往來擷取的位址跨帳號合併的結果：最近一次往來看到的名稱。</summary>
    private sealed record HarvestedAddress(string Address, string? DisplayName);

    /// <summary>一次讀取的手動聯絡人、往來擷取與隱藏的位址，以及它們合併成的清單。</summary>
    private sealed record Snapshot(List<ContactRow> Contacts, Dictionary<string, HarvestedAddress> Harvested, HashSet<string> Hidden)
    {
        public static Snapshot Read(SqliteConnection connection, SqliteTransaction transaction) =>
            new(ReadContacts(connection, transaction), ReadHarvested(connection, transaction, address: null), ReadHidden(connection, transaction));

        /// <summary>
        /// 收件者歷史依位址跨帳號合併；名稱取有名稱的紀錄中最後往來時間最新的那一筆。<paramref name="address"/> 指定時只讀那個位址。
        /// </summary>
        public static Dictionary<string, HarvestedAddress> ReadHarvested(SqliteConnection connection, SqliteTransaction transaction, string? address)
        {
            var harvested = new Dictionary<string, HarvestedAddress>(StringComparer.Ordinal);
            IEnumerable<(string Address, string? Name, long LastSeen)> rows = connection.Query<(string, string?, long)>(
                address is null
                    ? "SELECT address, display_name, last_seen_at FROM recipient ORDER BY address, last_seen_at"
                    : "SELECT address, display_name, last_seen_at FROM recipient WHERE address = @address ORDER BY last_seen_at",
                new { address },
                transaction);
            foreach ((string rowAddress, string? name, long _) in rows)
            {
                bool named = !string.IsNullOrWhiteSpace(name);
                if (!harvested.TryGetValue(rowAddress, out HarvestedAddress? current) || named)
                {
                    harvested[rowAddress] = new HarvestedAddress(rowAddress, named ? name!.Trim() : current?.DisplayName);
                }
            }

            return harvested;
        }

        public static ContactSummary ManualSummary(ContactRow row) =>
            new(ContactKey.Manual(row.Id), row.Fields.DisplayName, row.Fields.EmailAddresses, IsHidden: false);

        public static ContactSummary HarvestedSummary(HarvestedAddress harvested, HashSet<string> hidden) =>
            new(ContactKey.Harvested(harvested.Address), harvested.DisplayName ?? string.Empty, [harvested.Address], hidden.Contains(harvested.Address));

        /// <summary>手動聯絡人，加上沒有手動聯絡人的往來擷取位址。</summary>
        public IEnumerable<ContactSummary> Summaries()
        {
            Dictionary<string, ContactId> owners = Owners(Contacts);
            return Contacts.Select(ManualSummary)
                .Concat(Harvested.Values.Where(harvested => !owners.ContainsKey(harvested.Address)).Select(harvested => HarvestedSummary(harvested, Hidden)));
        }
    }

    /// <summary>近期往來的讀取不要涵蓋範圍，計數的快取不會被使用，所以不需要變更的通知。</summary>
    private sealed class NoChanges : IChangeSetFeed, IDisposable
    {
        public static readonly NoChanges Instance = new();

        public IDisposable Subscribe(Action<ChangeSet> handler) => this;

        public void Dispose()
        {
        }
    }
}
