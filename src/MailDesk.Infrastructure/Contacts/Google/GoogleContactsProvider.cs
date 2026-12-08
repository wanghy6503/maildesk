using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using MailDesk.Core.Accounts;
using MailDesk.Core.Contacts;
using MailDesk.Infrastructure.Contacts.Sync;
using MailDesk.Infrastructure.OAuth;
using Microsoft.Extensions.Logging;

namespace MailDesk.Infrastructure.Contacts.Google;

/// <summary>
/// Google 帳號的通訊錄（People API）：「我的聯絡人」一本，群組是使用者自建的聯絡人群組（系統群組不顯示）。
/// 以帳號的 refresh token 取得通訊錄範圍的 access token（與郵件的權杖分別快取）。
/// </summary>
/// <remarks>
/// <para>
/// 同步：聯絡人以 <c>people.connections.list</c> 的同步權杖、群組以 <c>contactGroups.list</c> 的同步權杖增量取得（前者存在通訊錄的同步權杖、後者存在 <c>getctag</c> 的位置）；
/// 權杖過期（400 <c>EXPIRED_SYNC_TOKEN</c> 或 410）時完整列出並與本機比對。群組的成員以群組上的成員清單表達：群組的原文是帶有 <c>memberResourceNames</c> 的 ContactGroup，
/// 聯絡人以 <c>resourceName</c> 為成員的識別。任何聯絡人改變的一輪重新讀取所有群組（成員可能改變）。
/// </para>
/// <para>
/// 寫入：新增以 <c>createContact</c>；修改以 <c>updateContact</c> 只送變更的欄位（<c>updatePersonFields</c>），帶原文的來源版本，
/// 版本不符（400 <c>failedPrecondition</c>）是版本衝突；刪除以 <c>deleteContact</c>（Google 的刪除不帶版本）。
/// 群組以 <c>contactGroups</c> 的建立、改名、刪除（不刪除成員）與 <c>members:modify</c>。同一個帳號的寫入依序送出。
/// </para>
/// </remarks>
public sealed class GoogleContactsProvider : IAddressBookProvider
{
    /// <summary>People API 的基底網址。</summary>
    public static readonly Uri ApiBase = new("https://people.googleapis.com/v1/");

    /// <summary>「我的聯絡人」在伺服器上的識別（通訊錄只有這一本）。</summary>
    public const string MyContacts = "people/me";

    /// <summary>一次讀取群組成員的上限（Google 每個帳號最多 25,000 位聯絡人）。</summary>
    private const int MaxMembers = 25000;

    private const string GroupFields = "name,groupType,memberCount,metadata";

    /// <summary>建立群組的回應可以要求的欄位（不含成員數）。</summary>
    private const string CreatedGroupFields = "name,groupType,metadata";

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
    public GoogleContactsProvider(HttpClient http, IOAuthAccessTokens tokens, TimeProvider time, ILogger<GoogleContactsProvider> logger, Uri? apiBase = null)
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

    public AddressBookSource Source => AddressBookSource.Google;

    /// <summary>「我的聯絡人」的能力：可以寫入、原生的群組、增量同步。</summary>
    public static AddressBookCapabilities Capabilities { get; } = new()
    {
        CanWrite = true,
        Groups = ContactGroupForm.Native,
        IncrementalSync = true,
    };

    public bool Supports(ContactSyncAccount account)
    {
        ArgumentNullException.ThrowIfNull(account);
        return account.Connection.Incoming.Authentication == AuthenticationMethod.OAuth2 && account.Connection.OAuthClient?.Provider == OAuthProvider.Google;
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
        RequireGrant(account, OAuthProviderDescriptor.Google);
        var client = new OAuthRestClient(_http, _tokens, account.Connection, OAuthScopeKind.Contacts, _api, _time, _logger);
        return Task.FromResult<IAddressBookSession>(new Session(this, client));
    }

    public ParsedRemoteItem Parse(string id, string? content)
    {
        ArgumentNullException.ThrowIfNull(id);
        if (GooglePersonJson.Parse(content) is not { } json)
        {
            return new ParsedRemoteItem(ContactRawFormat.GooglePerson, new ContactCard { DisplayName = LastSegment(id) }) { Readable = false };
        }

        string resourceName = Text(json, "resourceName") ?? id;
        if (resourceName.StartsWith("contactGroups/", StringComparison.Ordinal))
        {
            return new ParsedRemoteItem(ContactRawFormat.GooglePerson, new ContactCard { DisplayName = Text(json, "name") ?? string.Empty })
            {
                Uid = resourceName,
                IsGroup = true,
                GroupForm = ContactGroupForm.Native,
                MemberUids = json["memberResourceNames"] is JsonArray members ? [.. members.OfType<JsonValue>().Select(member => member.TryGetValue(out string? uid) ? uid : null).OfType<string>()] : [],
            };
        }

        try
        {
            return new ParsedRemoteItem(ContactRawFormat.GooglePerson, GooglePersonJson.Read(json)) { Uid = resourceName };
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException)
        {
            return new ParsedRemoteItem(ContactRawFormat.GooglePerson, new ContactCard { DisplayName = LastSegment(id) }) { Readable = false };
        }
    }

    /// <summary>帳號設定中已授予通訊錄的範圍；沒有時以「未授予範圍」失敗（介面據此要求同意）。</summary>
    internal static void RequireGrant(ContactSyncAccount account, OAuthProviderDescriptor descriptor)
    {
        if (!OAuthProtocol.GrantsAll(account.Settings.GrantedScopes.Count == 0 ? string.Empty : string.Join(' ', account.Settings.GrantedScopes), descriptor.ScopesFor(OAuthScopeKind.Contacts)))
        {
            throw new ContactSyncException(ContactSyncFailure.ScopeNotGranted);
        }
    }

    private static string LastSegment(string id) => id.Split('/')[^1];

    private static string? Text(JsonObject json, string name) => json[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static string? Error(JsonObject? json, string name) =>
        json?["error"] is JsonObject error && error[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    /// <summary>錯誤回應帶有指定的原因（<c>error.details[].reason</c> 或 <c>error.errors[].reason</c>）。</summary>
    private static bool HasReason(JsonObject? json, string reason)
    {
        if (json?["error"] is not JsonObject error)
        {
            return false;
        }

        IEnumerable<JsonNode?> reasons = new[] { error["details"], error["errors"] }
            .OfType<JsonArray>()
            .SelectMany(array => array.OfType<JsonObject>())
            .Select(item => item["reason"]);
        return reasons.Any(node => node is JsonValue value && value.TryGetValue(out string? text) && string.Equals(text, reason, StringComparison.OrdinalIgnoreCase));
    }

    private sealed class Session(GoogleContactsProvider provider, OAuthRestClient client) : IAddressBookSession
    {
        /// <summary>這一輪列出時已取得的原文（避免逐筆再讀一次）。</summary>
        private readonly Dictionary<string, RemoteItem> _listed = new(StringComparer.Ordinal);

        public async Task<IReadOnlyList<RemoteAddressBook>> ListAddressBooksAsync(CancellationToken cancellationToken)
        {
            // 系統群組「我的聯絡人」的名稱由伺服器依帳號的語言提供；讀不到名稱時以識別代替
            OAuthRestResponse response = await GetAsync(Url("contactGroups/myContacts"), cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccess)
            {
                throw OAuthRestClient.Failure(response);
            }

            JsonObject? group = response.Json();
            string name = (group is null ? null : Text(group, "formattedName") ?? Text(group, "name")) ?? "myContacts";
            return [new RemoteAddressBook(MyContacts, name, string.Empty, Capabilities)];
        }

        public async Task<RemoteChanges> GetChangesAsync(RemoteAddressBookState book, IReadOnlyDictionary<string, string> knownVersions, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(book);
            ArgumentNullException.ThrowIfNull(knownVersions);
            _listed.Clear();
            var changed = new List<RemoteMember>();
            var removed = new List<string>();

            (List<JsonObject> people, string? peopleToken, bool peopleFull) = await ListAsync(
                token => Url("people/me/connections", ("personFields", GooglePersonJson.PersonFields), ("pageSize", "1000"), ("requestSyncToken", "true"), ("syncToken", token)),
                "connections",
                book.SyncToken,
                cancellationToken).ConfigureAwait(false);
            var seenPeople = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonObject person in people)
            {
                if (Text(person, "resourceName") is not { } id)
                {
                    continue;
                }

                if (person["metadata"]?["deleted"]?.GetValueKind() == JsonValueKind.True)
                {
                    removed.Add(id);
                    continue;
                }

                seenPeople.Add(id);
                string? etag = Text(person, "etag");
                _listed[id] = new RemoteItem(id, RemoteItemStatus.Fetched, etag, person.ToJsonString());
                if (knownVersions.GetValueOrDefault(id) != etag)
                {
                    changed.Add(new RemoteMember(id, etag));
                }
            }

            if (peopleFull)
            {
                removed.AddRange(knownVersions.Keys.Where(id => id.StartsWith("people/", StringComparison.Ordinal) && !seenPeople.Contains(id)));
            }

            (List<JsonObject> groups, string? groupToken, bool groupsFull) = await ListAsync(
                token => Url("contactGroups", ("groupFields", GroupFields), ("pageSize", "1000"), ("syncToken", token)),
                "contactGroups",
                book.CTag,
                cancellationToken).ConfigureAwait(false);
            var userGroups = new HashSet<string>(StringComparer.Ordinal);
            var groupVersions = new Dictionary<string, string?>(StringComparer.Ordinal);
            foreach (JsonObject group in groups)
            {
                if (Text(group, "resourceName") is not { } id)
                {
                    continue;
                }

                if (group["metadata"]?["deleted"]?.GetValueKind() == JsonValueKind.True || Text(group, "groupType") != "USER_CONTACT_GROUP")
                {
                    // 系統群組（我的聯絡人、已加星號等）不顯示；以前是使用者群組而現在不是的也移除
                    if (knownVersions.ContainsKey(id))
                    {
                        removed.Add(id);
                    }

                    continue;
                }

                userGroups.Add(id);
                groupVersions[id] = Text(group, "etag");
            }

            if (groupsFull)
            {
                removed.AddRange(knownVersions.Keys.Where(id => id.StartsWith("contactGroups/", StringComparison.Ordinal) && !userGroups.Contains(id)));
            }

            // 成員的改變不一定改變群組的版本：有聯絡人改變或消失時，重新讀取所有已知與新的群組
            IEnumerable<string> refetch = people.Count > 0 || peopleFull
                ? knownVersions.Keys.Where(id => id.StartsWith("contactGroups/", StringComparison.Ordinal)).Concat(userGroups)
                : userGroups.Where(id => knownVersions.GetValueOrDefault(id) != groupVersions[id]);
            foreach (string id in refetch.Except(removed, StringComparer.Ordinal).Distinct(StringComparer.Ordinal))
            {
                changed.Add(new RemoteMember(id, groupVersions.GetValueOrDefault(id)));
            }

            return new RemoteChanges(changed, [.. removed.Distinct(StringComparer.Ordinal)], peopleToken, groupToken) { IncrementalSync = true };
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

                    RemoteResult read = await ReadAsync(id, cancellationToken).ConfigureAwait(false);
                    items.Add(read.Outcome switch
                    {
                        RemoteOutcome.Succeeded => read.Item!,
                        RemoteOutcome.NotFound => new RemoteItem(id, RemoteItemStatus.Missing, null, null),
                        RemoteOutcome.CredentialRejected => throw new ContactSyncException(ContactSyncFailure.CredentialRejected) { StatusCode = read.StatusCode },
                        _ => throw new ContactSyncException(read.Outcome == RemoteOutcome.Transient ? ContactSyncFailure.ServerUnavailable : ContactSyncFailure.InvalidResponse)
                        {
                            StatusCode = read.StatusCode,
                            RetryAfter = read.RetryAfter,
                        },
                    });
                }

                yield return items;
            }
        }

        public Task<RemoteResult> GetAsync(RemoteAddressBookState book, string id, CancellationToken cancellationToken) => ReadAsync(id, cancellationToken);

        public async Task<RemoteResult> ApplyAsync(RemoteAddressBookState book, ContactIntent intent, CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(intent);
            switch (intent)
            {
                case CreateContactIntent create:
                    {
                        OAuthRestResponse response = await client.SendAsync(HttpMethod.Post, Url("people:createContact", ("personFields", GooglePersonJson.PersonFields)), GooglePersonJson.Create(create.Card), null, cancellationToken).ConfigureAwait(false);
                        return PersonResult(response);
                    }

                case UpdateContactIntent update:
                    {
                        if (GooglePersonJson.Parse(update.Target.Raw) is not { } raw)
                        {
                            return RemoteResult.Of(RemoteOutcome.Rejected);
                        }

                        (JsonObject body, IReadOnlyList<string> fields) = GooglePersonJson.Update(raw, update.Before, update.After);
                        if (fields.Count == 0)
                        {
                            return new RemoteResult(RemoteOutcome.Succeeded) { Item = new RemoteItem(update.Target.Id, RemoteItemStatus.Fetched, update.Target.Version, update.Target.Raw) };
                        }

                        OAuthRestResponse response = await client.SendAsync(
                            HttpMethod.Patch,
                            Url(update.Target.Id + ":updateContact", ("updatePersonFields", string.Join(',', fields)), ("personFields", GooglePersonJson.PersonFields)),
                            body,
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return PersonResult(response);
                    }

                case DeleteContactIntent delete:
                    return OAuthRestClient.Result(await client.SendAsync(HttpMethod.Delete, Url(delete.Target.Id + ":deleteContact"), null, null, cancellationToken).ConfigureAwait(false));

                case CreateGroupIntent group:
                    {
                        OAuthRestResponse created = await client.SendAsync(
                            HttpMethod.Post,
                            Url("contactGroups"),
                            new JsonObject { ["contactGroup"] = new JsonObject { ["name"] = group.Name }, ["readGroupFields"] = CreatedGroupFields },
                            null,
                            cancellationToken).ConfigureAwait(false);
                        if (!created.IsSuccess || created.Json() is not { } json || Text(json, "resourceName") is not { } id)
                        {
                            return Conflict(created) ?? OAuthRestClient.Result(created);
                        }

                        if (group.MemberUids.Count > 0)
                        {
                            OAuthRestResponse added = await ModifyAsync(id, group.MemberUids, [], cancellationToken).ConfigureAwait(false);
                            if (!added.IsSuccess)
                            {
                                return OAuthRestClient.Result(added);
                            }
                        }

                        return await ReadAsync(id, cancellationToken).ConfigureAwait(false);
                    }

                case RenameGroupIntent rename:
                    {
                        if (rename.Target.Version is null)
                        {
                            return RemoteResult.Of(RemoteOutcome.VersionConflict);
                        }

                        OAuthRestResponse renamed = await client.SendAsync(
                            HttpMethod.Put,
                            Url(rename.Target.Id),
                            new JsonObject
                            {
                                ["contactGroup"] = new JsonObject { ["resourceName"] = rename.Target.Id, ["etag"] = rename.Target.Version, ["name"] = rename.Name },
                                ["updateGroupFields"] = "name",
                                ["readGroupFields"] = GroupFields,
                            },
                            null,
                            cancellationToken).ConfigureAwait(false);
                        return renamed.IsSuccess ? await ReadAsync(rename.Target.Id, cancellationToken).ConfigureAwait(false) : Conflict(renamed) ?? OAuthRestClient.Result(renamed);
                    }

                case ChangeGroupMembersIntent members:
                    {
                        OAuthRestResponse modified = await ModifyAsync(members.Target.Id, members.Add, members.Remove, cancellationToken).ConfigureAwait(false);
                        return modified.IsSuccess ? await ReadAsync(members.Target.Id, cancellationToken).ConfigureAwait(false) : OAuthRestClient.Result(modified);
                    }

                case DeleteGroupIntent delete:
                    return OAuthRestClient.Result(await client.SendAsync(HttpMethod.Delete, Url(delete.Target.Id, ("deleteContacts", "false")), null, null, cancellationToken).ConfigureAwait(false));

                default:
                    throw new ArgumentException("The intent is not supported by Google contacts.", nameof(intent));
            }
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        /// <summary>
        /// 分頁列出：有同步權杖時增量；權杖過期（400 <c>EXPIRED_SYNC_TOKEN</c> 或 410）時改為完整列出。傳回項目、最後一頁的新權杖與是否完整列出。
        /// </summary>
        private async Task<(List<JsonObject> Items, string? NextSyncToken, bool Full)> ListAsync(Func<string?, Uri> first, string field, string? syncToken, CancellationToken cancellationToken)
        {
            while (true)
            {
                var items = new List<JsonObject>();
                Uri url = first(syncToken);
                string? pageToken = null;
                while (true)
                {
                    OAuthRestResponse response = await GetAsync(pageToken is null ? url : With(url, ("pageToken", pageToken)), cancellationToken).ConfigureAwait(false);
                    JsonObject? json = response.Json();
                    if (!response.IsSuccess)
                    {
                        if (syncToken is not null && (response.Status == 410 || (response.Status == 400 && HasReason(json, "EXPIRED_SYNC_TOKEN"))))
                        {
                            syncToken = null;
                            break;
                        }

                        throw OAuthRestClient.Failure(response);
                    }

                    if (json is null)
                    {
                        throw new ContactSyncException(ContactSyncFailure.InvalidResponse) { StatusCode = response.Status };
                    }

                    items.AddRange(json[field] is JsonArray array ? array.OfType<JsonObject>() : []);
                    pageToken = Text(json, "nextPageToken");
                    if (pageToken is null)
                    {
                        return (items, Text(json, "nextSyncToken"), syncToken is null);
                    }
                }
            }
        }

        private async Task<RemoteResult> ReadAsync(string id, CancellationToken cancellationToken)
        {
            Uri url = id.StartsWith("contactGroups/", StringComparison.Ordinal)
                ? Url(id, ("maxMembers", OAuthRestClient.Number(MaxMembers)), ("groupFields", GroupFields))
                : Url(id, ("personFields", GooglePersonJson.PersonFields));
            OAuthRestResponse response = await GetAsync(url, cancellationToken).ConfigureAwait(false);
            return response.IsSuccess ? PersonResult(response) : OAuthRestClient.Result(response);
        }

        private Task<OAuthRestResponse> ModifyAsync(string group, IReadOnlyList<string> add, IReadOnlyList<string> remove, CancellationToken cancellationToken)
        {
            var body = new JsonObject();
            if (add.Count > 0)
            {
                body["resourceNamesToAdd"] = new JsonArray([.. add.Select(uid => JsonValue.Create(uid))]);
            }

            if (remove.Count > 0)
            {
                body["resourceNamesToRemove"] = new JsonArray([.. remove.Select(uid => JsonValue.Create(uid))]);
            }

            return client.SendAsync(HttpMethod.Post, Url(group + "/members:modify"), body, null, cancellationToken);
        }

        /// <summary>成功的回應是伺服器的新版本；版本不符是版本衝突。</summary>
        private static RemoteResult PersonResult(OAuthRestResponse response)
        {
            if (Conflict(response) is { } conflict)
            {
                return conflict;
            }

            if (!response.IsSuccess)
            {
                return OAuthRestClient.Result(response);
            }

            JsonObject? json = response.Json();
            if (json is null || Text(json, "resourceName") is not { } id)
            {
                return new RemoteResult(RemoteOutcome.Rejected) { StatusCode = response.Status };
            }

            return OAuthRestClient.Result(response, new RemoteItem(id, RemoteItemStatus.Fetched, Text(json, "etag"), json.ToJsonString()));
        }

        /// <summary>Google 以 400 <c>failedPrecondition</c>（或狀態 <c>FAILED_PRECONDITION</c>）表示版本不符。</summary>
        private static RemoteResult? Conflict(OAuthRestResponse response)
        {
            if (response.Status != 400)
            {
                return null;
            }

            JsonObject? json = response.Json();
            return Error(json, "status") == "FAILED_PRECONDITION" || HasReason(json, "failedPrecondition")
                ? new RemoteResult(RemoteOutcome.VersionConflict) { StatusCode = response.Status, Condition = "failedPrecondition" }
                : null;
        }

        private Task<OAuthRestResponse> GetAsync(Uri url, CancellationToken cancellationToken) => client.SendAsync(HttpMethod.Get, url, null, null, cancellationToken);

        /// <summary>
        /// API 的網址：基底網址加上路徑。路徑中的識別碼來自伺服器，只接受 People API 資源名稱的字元，不能改變網址的結構。
        /// </summary>
        private Uri Url(string path, params (string Name, string? Value)[] query)
        {
            if (path.Length == 0 || !path.All(c => char.IsAsciiLetterOrDigit(c) || c is '/' or ':' or '_' or '-') || path.Contains("//", StringComparison.Ordinal) || path[0] == '/')
            {
                throw new ContactSyncException(ContactSyncFailure.InvalidResponse);
            }

            return With(new Uri(provider._api.AbsoluteUri + path), query);
        }

        private static Uri With(Uri url, params (string Name, string? Value)[] query)
        {
            string extra = string.Join('&', query.Where(pair => pair.Value is not null).Select(pair => Uri.EscapeDataString(pair.Name) + "=" + Uri.EscapeDataString(pair.Value!)));
            if (extra.Length == 0)
            {
                return url;
            }

            return new Uri(url.AbsoluteUri + (url.Query.Length == 0 ? "?" : "&") + extra);
        }
    }
}
