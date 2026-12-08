using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Dapper;
using MailDesk.Core.Compose;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Contacts.Storage;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Mail;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Contacts;

/// <summary>收件者自動完成要合併的聯絡人：所有通訊錄中聯絡人的每個位址，以及被隱藏的往來擷取位址。</summary>
public interface IRecipientContactSource
{
    /// <summary>目前的聯絡人位址與隱藏的位址；可以從任何執行緒呼叫。</summary>
    Task<RecipientContactSnapshot> GetAsync(CancellationToken cancellationToken = default);
}

/// <summary>聯絡人的一個位址與聯絡人的名稱。</summary>
/// <param name="Address">位址（使用者輸入的形式）。</param>
/// <param name="DisplayName">聯絡人的顯示名稱；沒有時為 <see langword="null"/>。</param>
public sealed record RecipientContactAddress(string Address, string? DisplayName);

/// <summary>自動完成合併聯絡人時需要的資料。</summary>
/// <param name="Addresses">
/// 聯絡人的位址，同一個位址（不分大小寫）只出現一次：名稱依「這台電腦」、再依通訊錄的排列取第一位有名稱的聯絡人。
/// 無法解讀與等待刪除的聯絡人不列入。
/// </param>
/// <param name="Hidden">被隱藏的往來擷取位址（轉為小寫）。</param>
public sealed record RecipientContactSnapshot(IReadOnlyList<RecipientContactAddress> Addresses, IReadOnlySet<string> Hidden);

/// <summary>
/// 以郵件資料庫實作的聯絡人：通訊錄、聯絡人、群組與待送出的變更存在 <c>address_book</c>、<c>contact</c>、<c>contact_group</c>、
/// <c>contact_group_member</c> 與 <c>contact_change</c>，隱藏的位址在 <c>contact_hidden</c>，往來擷取直接讀各帳號的收件者歷史。
/// 寫入是互動優先級、來源為本機操作的交易；這些表不屬於郵件，寫入不產生郵件的變更。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IContactBook"/> 是只有一本通訊錄時的介面，只涵蓋「這台電腦」與往來擷取（一個位址只屬於「這台電腦」的一位聯絡人）；
/// <see cref="IAddressBookContacts"/> 涵蓋所有通訊錄。自動完成（<see cref="IRecipientContactSource"/>）合併所有通訊錄。
/// </para>
/// <para>
/// 清單、搜尋與匯出都讀出全部的聯絡人後在程式中合併與排序：都是數千筆以內的資料，讀取與合併是毫秒等級。
/// 近期往來的討論串以本機搜尋（<c>from:</c> 與 <c>to:</c> 該位址的相等比較）在同一個讀取交易中查詢，不經過會在伺服器上搜尋的清單來源。
/// </para>
/// </remarks>
public sealed partial class StorageContactBook : IContactBook, IRecipientContactSource, IAddressBookContacts, IContactGroupDirectory
{
    private const string InteractionsSql =
        """
        SELECT r.account_id, a.display_name, a.address, r.address, r.sent_count, r.received_count, r.last_seen_at
        FROM recipient r JOIN account a ON a.id = r.account_id
        WHERE r.address IN (SELECT value FROM json_each(@addresses))
        ORDER BY a.sort_order, a.id, r.address
        """;

    private const long LocalBook = 1;

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly TimeProvider _time;
    private readonly Encoding _fallback;
    private readonly CultureInfo _culture;
    private readonly RandomFill _random;

    /// <param name="reader">唯讀的資料庫讀取。</param>
    /// <param name="writer">寫入者。</param>
    /// <param name="time">建立與修改的時間。</param>
    /// <param name="fallback">
    /// 匯入的檔案沒有 BOM、又不是合法的 UTF-8 時的編碼；沒有指定時是 Windows 系統的 ANSI 字碼頁（「非 Unicode 程式的語言」），
    /// 與介面語言無關：舊的 vCard 多半是同一台電腦上的舊程式以系統字碼頁寫出的。
    /// </param>
    /// <param name="culture">清單排序與名稱組成的文化；沒有指定時是目前的文化。</param>
    /// <param name="random">新聯絡人與群組的 UUID 的亂數；沒有指定時是密碼學等級的亂數。</param>
    public StorageContactBook(
        IStorageReader reader,
        IStorageWriter writer,
        TimeProvider time,
        Encoding? fallback = null,
        CultureInfo? culture = null,
        RandomFill? random = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(time);
        _reader = reader;
        _writer = writer;
        _time = time;
        _culture = culture ?? CultureInfo.CurrentCulture;
        _fallback = fallback ?? SystemAnsiEncoding();
        _random = random ?? RandomNumberGenerator.Fill;
    }

    public event EventHandler? Changed;

    /// <summary>同步的通訊錄有新的待送出變更之後引發（帳號），在完成寫入的執行緒上；同步據此提早開始一輪。</summary>
    public event Action<AccountId>? ChangesQueued;

    internal CultureInfo Culture => _culture;

    internal Encoding Fallback => _fallback;

    internal RandomFill Random => _random;

    /// <summary>同步或其他服務寫入了聯絡人之後呼叫，讓清單重新讀取。</summary>
    internal void NotifyChanged() => Changed?.Invoke(this, EventArgs.Empty);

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
                ThrowIfInUse(normalized, ReadManual(t.Connection, t.Transaction), except: null);
                long now = Now();
                long id = ContactRows.InsertContact(t.Connection, t.Transaction, LocalBook, ContactCard.FromFields(normalized), _culture, now);
                return new Contact(new ContactId(id), normalized, DateTimeOffset.FromUnixTimeMilliseconds(now), DateTimeOffset.FromUnixTimeMilliseconds(now));
            },
            cancellationToken).ConfigureAwait(false);
        NotifyChanged();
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
                List<ManualRow> contacts = ReadManual(t.Connection, t.Transaction);
                ManualRow existing = contacts.Find(row => row.Id == contact) ?? throw new KeyNotFoundException($"Contact {contact.Value} does not exist.");
                ThrowIfInUse(normalized, contacts, except: contact);
                long now = Now();
                ContactRows.SetCard(t.Connection, t.Transaction, contact.Value, WithFields(existing.Card, normalized), _culture, now);
                return new Contact(contact, normalized, DateTimeOffset.FromUnixTimeMilliseconds(existing.CreatedAt), DateTimeOffset.FromUnixTimeMilliseconds(now));
            },
            cancellationToken).ConfigureAwait(false);
        NotifyChanged();
        return updated;
    }

    public async Task<bool> DeleteAsync(ContactId contact, CancellationToken cancellationToken = default)
    {
        bool deleted = await _writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            t => t.Execute("DELETE FROM contact WHERE id = @id AND address_book_id = 1", ("@id", contact.Value)) > 0,
            cancellationToken).ConfigureAwait(false);
        if (deleted)
        {
            NotifyChanged();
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
                ("@now", Now())) > 0,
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
            t => ImportToThisComputer(t.Connection, t.Transaction, cards),
            cancellationToken).ConfigureAwait(false);
        if (result.Created + result.Updated > 0)
        {
            NotifyChanged();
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
        (List<BookRow> books, List<ContactRow> contacts, HashSet<string> hidden) = await _reader.ReadAsync(
            (connection, transaction) => (
                ContactRows.Books(connection, transaction, _culture),
                ContactRows.Contacts(connection, transaction, book: null),
                ReadHidden(connection, transaction)),
            cancellationToken).ConfigureAwait(false);
        Dictionary<long, int> order = books.Select((book, index) => (book.Id, index)).ToDictionary(pair => pair.Id, pair => pair.index);
        var byAddress = new Dictionary<string, RecipientContactAddress>(StringComparer.Ordinal);
        var addresses = new List<string>();
        foreach (ContactRow row in contacts.Where(row => !row.Unreadable).OrderBy(row => order.GetValueOrDefault(row.Book, int.MaxValue)).ThenBy(row => row.Id))
        {
            string name = ContactRows.NameOf(row.Card, _culture);
            foreach (ContactEmail email in row.Card.Emails)
            {
                string key = ContactAddresses.Normalize(email.Address);
                if (key.Length == 0)
                {
                    continue;
                }

                if (!byAddress.TryGetValue(key, out RecipientContactAddress? existing))
                {
                    byAddress[key] = new RecipientContactAddress(email.Address, name.Length > 0 ? name : null);
                    addresses.Add(key);
                }
                else if (existing.DisplayName is null && name.Length > 0)
                {
                    byAddress[key] = existing with { DisplayName = name };
                }
            }
        }

        return new RecipientContactSnapshot([.. addresses.Select(key => byAddress[key])], hidden);
    }

    private long Now() => _time.GetUtcNow().ToUnixTimeMilliseconds();

    private static ContactFields Checked(ContactFields fields)
    {
        ArgumentNullException.ThrowIfNull(fields);
        ContactFields normalized = fields.Normalize();
        IReadOnlyList<ContactProblem> problems = ContactValidation.Validate(normalized);
        return problems.Count == 0 ? normalized : throw new ContactValidationException(problems);
    }

    /// <summary>一個位址只能屬於「這台電腦」的一位聯絡人；<paramref name="except"/> 是正在修改的聯絡人本身。</summary>
    private static void ThrowIfInUse(ContactFields fields, List<ManualRow> contacts, ContactId? except)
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

    private static Dictionary<string, ContactId> Owners(IEnumerable<ManualRow> contacts)
    {
        var owners = new Dictionary<string, ContactId>(StringComparer.Ordinal);
        foreach (ManualRow row in contacts)
        {
            foreach (string address in row.Fields.EmailAddresses)
            {
                owners.TryAdd(ContactAddresses.Normalize(address), row.Id);
            }
        }

        return owners;
    }

    /// <summary>
    /// 在寫入交易中把卡片合併到「這台電腦」：卡片的位址已屬於某位聯絡人時合併到卡片中最先出現的那一位
    /// （屬於其他聯絡人的位址不搬動），否則新增。合併補上新的位址與電話，只填入原本空白的欄位。
    /// </summary>
    private ContactImportResult ImportToThisComputer(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyList<ContactFields> cards)
    {
        List<ManualRow> contacts = ReadManual(connection, transaction);
        Dictionary<ContactId, ManualRow> byId = contacts.ToDictionary(row => row.Id);
        Dictionary<string, ContactId> owners = Owners(contacts);
        long now = Now();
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
                ContactCard newCard = ContactCard.FromFields(fields);
                long newId = ContactRows.InsertContact(connection, transaction, LocalBook, newCard, _culture, now);
                var row = new ManualRow(new ContactId(newId), fields, newCard.Normalize(), now, now);
                byId[row.Id] = row;
                foreach (string address in addresses)
                {
                    owners[ContactAddresses.Normalize(address)] = row.Id;
                }

                created++;
                continue;
            }

            ManualRow existing = byId[id];
            ContactFields merged = Merge(existing.Fields, card, addresses.Where(address => !owners.ContainsKey(ContactAddresses.Normalize(address))));
            if (merged.Equals(existing.Fields))
            {
                unchanged++;
                continue;
            }

            ContactCard mergedCard = WithFields(existing.Card, merged);
            ContactRows.SetCard(connection, transaction, id.Value, mergedCard, _culture, now);
            byId[id] = existing with { Fields = merged, Card = mergedCard, ModifiedAt = now };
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
        var phoneKeys = new HashSet<string>(existing.PhoneNumbers.Select(ContactRows.PhoneKey), StringComparer.Ordinal);
        return existing with
        {
            DisplayName = existing.DisplayName.Length > 0 ? existing.DisplayName : card.DisplayName,
            EmailAddresses = [.. existing.EmailAddresses, .. newAddresses],
            PhoneNumbers = [.. existing.PhoneNumbers, .. card.PhoneNumbers.Where(phone => phoneKeys.Add(ContactRows.PhoneKey(phone)))],
            Company = existing.Company.Length > 0 ? existing.Company : card.Company,
            JobTitle = existing.JobTitle.Length > 0 ? existing.JobTitle : card.JobTitle,
            Note = existing.Note.Length > 0 ? existing.Note : card.Note,
        };
    }

    /// <summary>
    /// 以手動聯絡人的六個欄位（<see cref="ContactFields"/>）取代聯絡人的對應欄位，其他欄位（結構化姓名、地址等）不變。位址與電話沿用值相同的既有項目的種類，新的值是其他。
    /// </summary>
    internal static ContactCard WithFields(ContactCard card, ContactFields fields) => card with
    {
        DisplayName = fields.DisplayName,
        Emails = Reuse(card.Emails, fields.EmailAddresses, email => email.Address, address => new ContactEmail(address)),
        Phones = Reuse(card.Phones, fields.PhoneNumbers, phone => phone.Number, number => new ContactPhone(number)),
        Organization = fields.Company,
        JobTitle = fields.JobTitle,
        Note = fields.Note,
    };

    private static T[] Reuse<T>(IReadOnlyList<T> existing, IReadOnlyList<string> values, Func<T, string> value, Func<string, T> create)
    {
        var unused = new List<T>(existing);
        var result = new T[values.Count];
        for (int i = 0; i < values.Count; i++)
        {
            int match = unused.FindIndex(item => string.Equals(value(item), values[i], StringComparison.Ordinal));
            if (match >= 0)
            {
                result[i] = unused[match];
                unused.RemoveAt(match);
            }
            else
            {
                result[i] = create(values[i]);
            }
        }

        return result;
    }

    private ContactDetails? ReadDetails(SqliteConnection connection, SqliteTransaction transaction, ContactKey key, CancellationToken cancellationToken)
    {
        List<ManualRow> contacts = ReadManual(connection, transaction);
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
        if (addresses.Count == 0)
        {
            return [];
        }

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
            NotifyChanged();
        }
    }

    private static string RequiredAddress(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string normalized = ContactAddresses.Normalize(address);
        return normalized.Length > 0 ? normalized : throw new ArgumentException("An address is required.", nameof(address));
    }

    private static Contact ToContact(ManualRow row) =>
        new(row.Id, row.Fields, DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), DateTimeOffset.FromUnixTimeMilliseconds(row.ModifiedAt));

    /// <summary>「這台電腦」的聯絡人，以手動聯絡人的六個欄位表示。</summary>
    private static List<ManualRow> ReadManual(SqliteConnection connection, SqliteTransaction transaction) =>
        [.. ContactRows.Contacts(connection, transaction, LocalBook).Select(row => new ManualRow(new ContactId(row.Id), row.Card.ToFields(), row.Card, row.CreatedAt, row.ModifiedAt))];

    private static HashSet<string> ReadHidden(SqliteConnection connection, SqliteTransaction transaction) =>
        new(connection.Query<string>("SELECT address FROM contact_hidden", transaction: transaction), StringComparer.Ordinal);

    /// <summary>
    /// 字碼頁提供者對字碼頁 0 在 Windows 上傳回系統目前的 ANSI 字碼頁，不受執行緒文化影響；其他平台傳回
    /// <see langword="null"/>。系統字碼頁設為 UTF-8 時檔案已經不是合法的 UTF-8，改用 windows-1252，至少西歐文字可以還原。
    /// </summary>
    private static Encoding SystemAnsiEncoding() =>
        CodePagesEncodingProvider.Instance.GetEncoding(0) is { CodePage: not 65001 } encoding ? encoding : MailCharsets.Windows1252;

    /// <summary>「這台電腦」的一位聯絡人：手動聯絡人的六個欄位與完整的欄位。</summary>
    private sealed record ManualRow(ContactId Id, ContactFields Fields, ContactCard Card, long CreatedAt, long ModifiedAt);

    /// <summary>一個往來擷取的位址跨帳號合併的結果：最近一次往來看到的名稱。</summary>
    private sealed record HarvestedAddress(string Address, string? DisplayName);

    /// <summary>一次讀取的「這台電腦」的聯絡人、往來擷取與隱藏的位址，以及它們合併成的清單。</summary>
    private sealed record Snapshot(List<ManualRow> Contacts, Dictionary<string, HarvestedAddress> Harvested, HashSet<string> Hidden)
    {
        public static Snapshot Read(SqliteConnection connection, SqliteTransaction transaction) =>
            new(ReadManual(connection, transaction), ReadHarvested(connection, transaction, address: null), ReadHidden(connection, transaction));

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

        public static ContactSummary ManualSummary(ManualRow row) =>
            new(ContactKey.Manual(row.Id), row.Fields.DisplayName, row.Fields.EmailAddresses, IsHidden: false);

        public static ContactSummary HarvestedSummary(HarvestedAddress harvested, HashSet<string> hidden) =>
            new(ContactKey.Harvested(harvested.Address), harvested.DisplayName ?? string.Empty, [harvested.Address], hidden.Contains(harvested.Address));

        /// <summary>「這台電腦」的聯絡人，加上不屬於它們的往來擷取位址。</summary>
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
