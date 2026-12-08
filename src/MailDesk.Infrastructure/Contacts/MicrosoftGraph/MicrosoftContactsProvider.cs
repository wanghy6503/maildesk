using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Google;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.OAuth;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Contacts.MicrosoftGraph;

/// <summary>
/// Microsoft 帳號的通訊錄（Graph）：預設的聯絡人資料夾與它之下的每個資料夾（含子資料夾）各一本；沒有群組。
/// 以帳號的 refresh token 取得 Graph 的通訊錄範圍的 access token（與郵件的權杖屬於不同的資源，分別快取）。
/// </summary>
/// <remarks>
/// <para>
/// 同步：每本以 <c>contacts/delta</c> 增量取得，保存最後的 <c>@odata.deltaLink</c>（完整的網址，必須與 API 同一個來源）；
/// <c>deltaLink</c> 失效（410，或 <c>syncStateNotFound</c> 等錯誤）時完整取得並與本機比對。
/// </para>
/// <para>
/// 寫入：新增以 <c>POST</c> 到資料夾的聯絡人集合；修改以 <c>PATCH</c> 只送變更的屬性，帶 <c>If-Match</c>（412 是版本衝突）；刪除帶 <c>If-Match</c>。
/// 欄位受能力描述的上限限制（<see cref="GraphContactJson.Limits"/>）。
/// </para>
/// <para>
/// 預設資料夾以 <c>/me/contacts</c> 存取（以 <see cref="DefaultFolder"/> 為識別），其他資料夾以 <c>/me/contactFolders/{id}</c>；
/// 這些路徑集中在 <see cref="Paths"/>，以真實帳號驗證時發現不符只改那裡。
/// </para>
/// </remarks>
public sealed class MicrosoftContactsProvider : IAddressBookProvider
{
    /// <summary>Graph 的基底網址。</summary>
    public static readonly Uri ApiBase = new("https://graph.microsoft.com/v1.0/");

    /// <summary>預設聯絡人資料夾的識別（Graph 以 <c>/me/contacts</c> 存取它，不需要資料夾的識別碼）。</summary>
    public const string DefaultFolder = "contacts";

    /// <summary>預設資料夾的名稱（Outlook 的資料夾名稱；介面可以依語言顯示）。</summary>
    public const string DefaultFolderName = "Contacts";

    private readonly HttpClient _http;
    private readonly IOAuthAccessTokens _tokens;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly Uri _api;

    /// <param name="http">送出請求；不應自動跟隨轉址。</param>
    /// <param name="tokens">通訊錄範圍的 access token。</param>
    /// <param name="time">逾時的時間來源。</param>
    /// <param name="logger">日誌（只記錄方法、狀態碼、數量與耗時）。</param>
    /// <param name="apiBase">API 的基底網址；沒有時是 <see cref="ApiBase"/>。測試以本機回送位址上的假服務取代。</param>
    public MicrosoftContactsProvider(HttpClient http, IOAuthAccessTokens tokens, TimeProvider time, ILogger<MicrosoftContactsProvider> logger, Uri? apiBase = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(tokens);
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(logger);
        _http = http;
        _tokens = tokens;
        _time = time;
        _logger = logger;
        _api = OAuthRestClient.RequireApiBase(apiBase ?? ApiBase);
    }

    public AddressBookSource Source => AddressBookSource.Microsoft;

    /// <summary>每本通訊錄的能力：可以寫入、沒有群組、欄位的數量上限、增量同步。</summary>
    public static AddressBookCapabilities Capabilities { get; } = new()
    {
        CanWrite = true,
        Groups = ContactGroupForm.None,
        Limits = GraphContactJson.Limits,
        IncrementalSync = true,
    };

    public bool Supports(ContactSyncAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.Connection.Incoming.Authentication == AuthenticationMethod.OAuth2 && account.Connection.OAuthClient?.Provider == OAuthProvider.Microsoft;
    }

    public async Task<ContactServiceDiscovery> DiscoverAsync(ContactSyncAccount account, ContactSyncEnableRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        await using IAddressBookSession session = await OpenAsync(account, cancellationToken).ConfigureAwait(false);
        return new ContactServiceDiscovery(null, await session.ListAddressBooksAsync(cancellationToken).ConfigureAwait(false));
    }

    public Task<IAddressBookSession> OpenAsync(ContactSyncAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        GoogleContactsProvider.RequireGrant(account, OAuthProviderDescriptor.Microsoft);
        var client = new OAuthRestClient(_http, _tokens, account.Connection, OAuthScopeKind.Contacts, _api, _time, _logger);
        return Task.FromResult<IAddressBookSession>(new Session(new Paths(_api), client));
    }

    public ParsedRemoteItem Parse(string id, string? content)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (GraphContactJson.Parse(content) is { } json)
        {
            try
            {
                return new ParsedRemoteItem(ContactRawFormat.MicrosoftContact, GraphContactJson.Read(json)) { Uid = id };
            }
            catch (Exception ex) when (ex is InvalidOperationException or FormatException)
            {
                // 以無法解讀保留
            }
        }

        return new ParsedRemoteItem(ContactRawFormat.MicrosoftContact, new ContactCard { DisplayName = id }) { Readable = false };
    }

    private static string? Text(JsonObject json, string name) => json[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>項目的版本：<c>@odata.etag</c>，沒有時是 <c>changeKey</c>。</summary>
    private static string? Version(JsonObject json) => Text(json, "@odata.etag") ?? Text(json, "changeKey");

    /// <summary>Graph 的路徑。識別碼來自伺服器，以跳脫的路徑片段放入，不能改變網址的結構。</summary>
    private sealed class Paths(Uri api)
    {
        public Uri Folders => Url("me/contactFolders");

        public Uri ChildFolders(string folder) => Url($"me/contactFolders/{Segment(folder)}/childFolders");

        public Uri Delta(string folder) => With(
            Url(folder == DefaultFolder ? "me/contacts/delta" : $"me/contactFolders/{Segment(folder)}/contacts/delta"),
            ("$select", GraphContactJson.Select));

        public Uri Collection(string folder) => Url(folder == DefaultFolder ? "me/contacts" : $"me/contactFolders/{Segment(folder)}/contacts");

        public Uri Contact(string id) => With(Url($"me/contacts/{Segment(id)}"), ("$select", GraphContactJson.Select));

        public Uri ContactWithoutQuery(string id) => Url($"me/contacts/{Segment(id)}");

        private static string Segment(string id) => Uri.EscapeDataString(id);

        private Uri Url(string path) => new(api.AbsoluteUri + path);

        private static Uri With(Uri url, (string Name, string Value) query) =>
            new(url.AbsoluteUri + "?" + Uri.EscapeDataString(query.Name) + "=" + Uri.EscapeDataString(query.Value));
    }

    private sealed class Session(Paths paths, OAuthRestClient client) : IAddressBookSession
    {
        /// <summary>這一輪取得變更時已取得的原文。</summary>
        private readonly Dictionary<string, RemoteItem> _listed = new(StringComparer.Ordinal);

        public async Task<IReadOnlyList<RemoteAddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken)
        {
            var books = new List<RemoteAddressBook> { new(DefaultFolder, DefaultFolderName, string.Empty, Capabilities) };
            var pending = new Queue<Uri>([paths.Folders]);
            var seen = new HashSet<string>(StringComparer.Ordinal) { DefaultFolder };
            while (pending.TryDequeue(out Uri? next))
            {
                foreach (JsonObject folder in await PagesAsync(next, cancellationToken).ConfigureAwait(false))
                {
                    if (Text(folder, "id") is { } id && seen.Add(id))
                    {
                        books.Add(new RemoteAddressBook(id, Text(folder, "displayName") ?? id, string.Empty, Capabilities));
                        pending.Enqueue(paths.ChildFolders(id));
                    }
                }
            }

            return books;
        }

        public async Task<RemoteChanges> GetChangesAsync(RemoteAddressBookState book, IReadOnlyDictionary<string, string> knownVersions, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(book);
            ArgumentNullException.ThrowIfNull(knownVersions);
            _listed.Clear();
            Uri? saved = Uri.TryCreate(book.SyncToken, UriKind.Absolute, out Uri? link) && client.IsSameOrigin(link) ? link : null;
            bool full = saved is null;
            Uri next = saved ?? paths.Delta(book.Id);
            var changed = new List<RemoteMember>();
            var removed = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            while (true)
            {
                OAuthRestResponse response = await client.SendAsync(HttpMethod.Get, next, null, null, cancellationToken).ConfigureAwait(false);
                JsonObject? json = response.Json();
                if (!response.IsSuccess)
                {
                    if (!full && (response.Status == 410 || IsSyncStateInvalid(json)))
                    {
                        // deltaLink 失效：完整取得並與本機比對
                        full = true;
                        next = paths.Delta(book.Id);
                        changed.Clear();
                        removed.Clear();
                        seen.Clear();
                        _listed.Clear();
                        continue;
                    }

                    // 只有資料夾不存在（404）才在本機刪除這本通訊錄；預設資料夾一定存在，它的 404 是路徑或服務的問題，不刪除
                    ContactSyncException failure = OAuthRestClient.Failure(response);
                    throw response.Status == 404 && book.Id != DefaultFolder
                        ? new ContactSyncException(failure.Failure) { StatusCode = failure.StatusCode, AddressBookGone = true }
                        : failure;
                }

                if (json is null)
                {
                    throw new ContactSyncException(ContactSyncFailure.InvalidResponse) { StatusCode = response.Status };
                }

                foreach (JsonObject item in json["value"] is JsonArray values ? values.OfType<JsonObject>() : [])
                {
                    if (Text(item, "id") is not { } id)
                    {
                        continue;
                    }

                    if (item["@removed"] is not null)
                    {
                        removed.Add(id);
                        seen.Remove(id);
                        continue;
                    }

                    seen.Add(id);
                    string? version = Version(item);
                    _listed[id] = new RemoteItem(id, RemoteItemStatus.Fetched, version, item.ToJsonString());
                    if (knownVersions.GetValueOrDefault(id) != version)
                    {
                        changed.Add(new RemoteMember(id, version));
                    }
                }

                if (Text(json, "@odata.nextLink") is { } nextLink)
                {
                    next = SameOrigin(nextLink);
                    continue;
                }

                string? deltaLink = Text(json, "@odata.deltaLink");
                if (deltaLink is not null)
                {
                    SameOrigin(deltaLink);
                }

                if (full)
                {
                    removed.AddRange(knownVersions.Keys.Where(id => !seen.Contains(id)));
                }

                return new RemoteChanges(
                    [.. changed.Where(member => seen.Contains(member.Id)).DistinctBy(member => member.Id)],
                    [.. removed.Where(id => !seen.Contains(id)).Distinct(StringComparer.Ordinal)],
                    deltaLink,
                    null)
                {
                    IncrementalSync = true,
                };
            }
        }

        public async IAsyncEnumerable<IReadOnlyList<RemoteItem>> FetchAsync(RemoteAddressBookState book, IReadOnlyList<string> ids, [EnumeratorCancellation] CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(ids);
            foreach (string[] batch in ids.Chunk(100))
            {
                var items = new List<RemoteItem>(batch.Length);
                foreach (string id in batch)
                {
                    if (_listed.TryGetValue(id, out RemoteItem? listed))
                    {
                        items.Add(listed);
                        continue;
                    }

                    RemoteResult read = await GetAsync(book, id, cancellationToken).ConfigureAwait(false);
                    items.Add(read.Outcome switch
                    {
                        RemoteOutcome.Succeeded => read.Item!,
                        RemoteOutcome.NotFound => new RemoteItem(id, RemoteItemStatus.Missing, null, null),
                        _ => throw new ContactSyncException(read.Failure == ContactSyncFailure.None ? ContactSyncFailure.InvalidResponse : read.Failure)
                        {
                            StatusCode = read.StatusCode,
                            RetryAfter = read.RetryAfter,
                        },
                    });
                }

                yield return items;
            }
        }

        public async Task<RemoteResult> GetAsync(RemoteAddressBookState book, string id, CancellationToken cancellationToken) =>
            ContactResult(await client.SendAsync(HttpMethod.Get, paths.Contact(id), null, null, cancellationToken).ConfigureAwait(false));

        public async Task<RemoteResult> ApplyAsync(RemoteAddressBookState book, ContactIntent intent, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(book);
            ArgumentNullException.ThrowIfNull(intent);
            switch (intent)
            {
                case CreateContactIntent create:
                    return ContactResult(await client.SendAsync(HttpMethod.Post, paths.Collection(book.Id), GraphContactJson.Create(create.Card), null, cancellationToken).ConfigureAwait(false));

                case UpdateContactIntent update:
                    {
                        if (update.Target.Version is null)
                        {
                            return RemoteResult.Of(RemoteOutcome.VersionConflict);
                        }

                        if (GraphContactJson.Parse(update.Target.Raw) is not { } raw)
                        {
                            return RemoteResult.Of(RemoteOutcome.Rejected);
                        }

                        if (GraphContactJson.Update(raw, update.Before, update.After) is not { } body)
                        {
                            return new RemoteResult(RemoteOutcome.Succeeded) { Item = new RemoteItem(update.Target.Id, RemoteItemStatus.Fetched, update.Target.Version, update.Target.Raw) };
                        }

                        OAuthRestResponse response = await client.SendAsync(HttpMethod.Patch, paths.ContactWithoutQuery(update.Target.Id), body, [new("If-Match", update.Target.Version)], cancellationToken).ConfigureAwait(false);

                        // PATCH 的回應不一定含有全部的屬性：成功後讀回
                        return response.IsSuccess ? await GetAsync(book, update.Target.Id, cancellationToken).ConfigureAwait(false) : OAuthRestClient.Result(response);
                    }

                case DeleteContactIntent delete:
                    {
                        if (delete.Target.Version is null)
                        {
                            return RemoteResult.Of(RemoteOutcome.VersionConflict);
                        }

                        return OAuthRestClient.Result(await client.SendAsync(HttpMethod.Delete, paths.ContactWithoutQuery(delete.Target.Id), null, [new("If-Match", delete.Target.Version)], cancellationToken).ConfigureAwait(false));
                    }

                default:
                    // Microsoft 的通訊錄沒有群組：能力描述不提供群組的入口，這裡只防止意外送出
                    return RemoteResult.Of(RemoteOutcome.Rejected);
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>Graph 以這些錯誤代碼表示同步狀態失效，需要重新完整同步。</summary>
        private static bool IsSyncStateInvalid(JsonObject? json) =>
            json?["error"] is JsonObject error && Text(error, "code") is { } code
            && (code.Equals("syncStateNotFound", StringComparison.OrdinalIgnoreCase)
                || code.Equals("syncStateInvalid", StringComparison.OrdinalIgnoreCase)
                || code.Equals("resyncRequired", StringComparison.OrdinalIgnoreCase));

        /// <summary>伺服器提供的分頁與同步網址必須與 API 同一個來源，權杖才不會送到別處。</summary>
        private Uri SameOrigin(string link) =>
            Uri.TryCreate(link, UriKind.Absolute, out Uri? url) && client.IsSameOrigin(url)
                ? url
                : throw new ContactSyncException(ContactSyncFailure.OutsideOrigin);

        private async Task<List<JsonObject>> PagesAsync(Uri first, CancellationToken cancellationToken)
        {
            var items = new List<JsonObject>();
            Uri? next = first;
            while (next is not null)
            {
                OAuthRestResponse response = await client.SendAsync(HttpMethod.Get, next, null, null, cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccess)
                {
                    throw OAuthRestClient.Failure(response);
                }

                JsonObject json = response.Json() ?? throw new ContactSyncException(ContactSyncFailure.InvalidResponse) { StatusCode = response.Status };
                items.AddRange(json["value"] is JsonArray values ? values.OfType<JsonObject>() : []);
                next = Text(json, "@odata.nextLink") is { } link ? SameOrigin(link) : null;
            }

            return items;
        }

        private static RemoteResult ContactResult(OAuthRestResponse response)
        {
            if (!response.IsSuccess)
            {
                return OAuthRestClient.Result(response);
            }

            if (response.Json() is not { } json || Text(json, "id") is not { } id)
            {
                return new RemoteResult(RemoteOutcome.Rejected) { StatusCode = response.Status };
            }

            return OAuthRestClient.Result(response, new RemoteItem(id, RemoteItemStatus.Fetched, Version(json), json.ToJsonString()));
        }
    }
}
