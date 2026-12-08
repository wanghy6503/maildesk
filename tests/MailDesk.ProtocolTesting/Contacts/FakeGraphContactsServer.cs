using System.Globalization;
using System.Text.Json.Nodes;

namespace MailDesk.ProtocolTesting.Contacts;

/// <summary>
/// 行程內的假 Microsoft Graph 聯絡人服務（本機回送位址上的 HTTP 伺服器）：預設的聯絡人資料夾（<c>/me/contacts</c>）、它之下的資料夾與子資料夾、
/// 每個資料夾的 <c>contacts/delta</c>（分頁的 <c>@odata.nextLink</c> 與最後的 <c>@odata.deltaLink</c>）、帶 <c>If-Match</c> 的修改與刪除。
/// 只接受 <see cref="AcceptedTokens"/> 中的 Bearer 權杖，其他以 401 拒絕。
/// </summary>
/// <remarks>
/// 每次改變記一個序號；<c>deltaLink</c> 帶序號，增量取得那之後改變的聯絡人，刪除的以 <c>@removed</c> 表示。
/// <see cref="InvalidateDeltaLinks"/> 之後，之前發出的 <c>deltaLink</c> 以 410 <c>syncStateNotFound</c> 拒絕。
/// </remarks>
public sealed class FakeGraphContactsServer : IAsyncDisposable
{
    /// <summary>預設資料夾的識別。</summary>
    public const string DefaultFolder = "contacts";

    private readonly Dictionary<string, (string Name, string Parent)> _folders = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject> _contacts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Folder, long Sequence)> _changed = new(StringComparer.Ordinal);
    private long _sequence = 1;
    private long _validFrom;
    private int _ids;

    public FakeGraphContactsServer()
    {
        Server = new FakeRestServer(Handle);
    }

    public FakeRestServer Server { get; }

    /// <summary>API 的基底網址（<c>/v1.0/</c>）。</summary>
    public Uri ApiBase => new(Server.BaseAddress, "v1.0/");

    public ISet<string> AcceptedTokens { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>設定時以它判斷權杖是否被接受（取代 <see cref="AcceptedTokens"/>），例如接受假授權伺服器發出的任何權杖。</summary>
    public Func<string, bool>? AcceptToken { get; set; }

    /// <summary>每頁最多幾個項目（用來測試分頁）。</summary>
    public int MaxPageSize { get; set; } = 100;

    /// <summary>每個 <c>PATCH</c> 的本文，依順序。</summary>
    public List<(string Id, string? IfMatch, JsonObject Body)> Patches { get; } = [];

    public IReadOnlyList<FakeRestRequest> Requests => Server.Requests;

    /// <summary>新增一個資料夾（<paramref name="parent"/> 是預設資料夾或另一個資料夾），傳回識別碼。</summary>
    public string AddFolder(string name, string parent = DefaultFolder)
    {
        lock (_contacts)
        {
            string id = "folder-" + (++_ids).ToString(CultureInfo.InvariantCulture);
            _folders[id] = (name, parent);
            return id;
        }
    }

    /// <summary>以其他用戶端的身分新增一位聯絡人，傳回識別碼。</summary>
    public string AddContact(string folder, JsonObject fields)
    {
        lock (_contacts)
        {
            return Create(folder, fields);
        }
    }

    public void ChangeContact(string id, JsonObject fields)
    {
        lock (_contacts)
        {
            foreach ((string name, JsonNode? value) in fields)
            {
                _contacts[id][name] = value?.DeepClone();
            }

            Touch(id);
        }
    }

    public void DeleteContact(string id)
    {
        lock (_contacts)
        {
            Remove(id);
        }
    }

    public JsonObject Contact(string id)
    {
        lock (_contacts)
        {
            return (JsonObject)_contacts[id].DeepClone();
        }
    }

    /// <summary>之前發出的 <c>deltaLink</c> 全部失效。</summary>
    public void InvalidateDeltaLinks()
    {
        lock (_contacts)
        {
            _validFrom = _sequence + 1;
        }
    }

    public ValueTask DisposeAsync() => Server.DisposeAsync();

    private static FakeRestResponse Error(int status, string code) =>
        new(status, new JsonObject { ["error"] = new JsonObject { ["code"] = code, ["message"] = "Rejected by the fake Graph service." } });

    private FakeRestResponse Handle(FakeRestRequest request)
    {
        lock (_contacts)
        {
            if (request.BearerToken is not { } token || !(AcceptToken?.Invoke(token) ?? AcceptedTokens.Contains(token)))
            {
                return Error(401, "InvalidAuthenticationToken");
            }

            string path = request.Path.StartsWith("/v1.0/", StringComparison.Ordinal) ? request.Path["/v1.0/".Length..] : request.Path;
            string[] parts = path.Split('/');
            return (request.Method, parts) switch
            {
                ("GET", ["me", "contactFolders"]) => Folders(request, DefaultFolder, path),
                ("GET", ["me", "contactFolders", var folder, "childFolders"]) => _folders.ContainsKey(folder) ? Folders(request, folder, path) : Error(404, "ErrorItemNotFound"),
                ("GET", ["me", "contacts", "delta"]) => Delta(request, DefaultFolder, path),
                ("GET", ["me", "contactFolders", var folder, "contacts", "delta"]) => _folders.ContainsKey(folder) ? Delta(request, folder, path) : Error(404, "ErrorItemNotFound"),
                ("POST", ["me", "contacts"]) => new FakeRestResponse(201, Public(_contacts[Create(DefaultFolder, request.Json!)])),
                ("POST", ["me", "contactFolders", var folder, "contacts"]) => _folders.ContainsKey(folder) ? new FakeRestResponse(201, Public(_contacts[Create(folder, request.Json!)])) : Error(404, "ErrorItemNotFound"),
                ("GET", ["me", "contacts", var id]) => _contacts.TryGetValue(id, out JsonObject? contact) ? FakeRestResponse.Ok(Public(contact)) : Error(404, "ErrorItemNotFound"),
                ("PATCH", ["me", "contacts", var id]) => Patch(id, request),
                ("DELETE", ["me", "contacts", var id]) => DeleteRequest(id, request),
                _ => Error(404, "ResourceNotFound"),
            };
        }
    }

    private FakeRestResponse Folders(FakeRestRequest request, string parent, string path)
    {
        List<JsonObject> folders = [.. _folders.Where(pair => pair.Value.Parent == parent).OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new JsonObject { ["id"] = pair.Key, ["displayName"] = pair.Value.Name, ["parentFolderId"] = parent })];
        int offset = int.TryParse(request.Query.GetValueOrDefault("$skip"), CultureInfo.InvariantCulture, out int skip) ? skip : 0;
        var body = new JsonObject { ["value"] = new JsonArray([.. folders.Skip(offset).Take(MaxPageSize)]) };
        if (offset + MaxPageSize < folders.Count)
        {
            body["@odata.nextLink"] = new Uri(ApiBase, path + "?$skip=" + (offset + MaxPageSize).ToString(CultureInfo.InvariantCulture)).AbsoluteUri;
        }

        return FakeRestResponse.Ok(body);
    }

    private FakeRestResponse Delta(FakeRestRequest request, string folder, string path)
    {
        long since = 0;
        if (request.Query.TryGetValue("$deltatoken", out string? token))
        {
            since = long.Parse(token, CultureInfo.InvariantCulture);
            if (since < _validFrom)
            {
                return Error(410, "syncStateNotFound");
            }
        }

        int offset = 0;
        if (request.Query.TryGetValue("$skiptoken", out string? skip))
        {
            string[] state = skip.Split('.');
            since = long.Parse(state[0], CultureInfo.InvariantCulture);
            offset = int.Parse(state[1], CultureInfo.InvariantCulture);
        }

        List<JsonObject> items = since == 0
            ? [.. _contacts.Where(pair => pair.Value["parentFolderId"]!.GetValue<string>() == folder).OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => Public(pair.Value))]
            : [.. _changed.Where(pair => pair.Value.Folder == folder && pair.Value.Sequence > since).OrderBy(pair => pair.Value.Sequence).Select(pair => _contacts.TryGetValue(pair.Key, out JsonObject? contact)
                ? Public(contact)
                : new JsonObject { ["id"] = pair.Key, ["@removed"] = new JsonObject { ["reason"] = "deleted" } })];
        var body = new JsonObject { ["value"] = new JsonArray([.. items.Skip(offset).Take(MaxPageSize)]) };
        if (offset + MaxPageSize < items.Count)
        {
            body["@odata.nextLink"] = new Uri(ApiBase, path + "?$skiptoken=" + since.ToString(CultureInfo.InvariantCulture) + "." + (offset + MaxPageSize).ToString(CultureInfo.InvariantCulture)).AbsoluteUri;
        }
        else
        {
            body["@odata.deltaLink"] = new Uri(ApiBase, path + "?$deltatoken=" + _sequence.ToString(CultureInfo.InvariantCulture)).AbsoluteUri;
        }

        return FakeRestResponse.Ok(body);
    }

    private FakeRestResponse Patch(string id, FakeRestRequest request)
    {
        if (!_contacts.TryGetValue(id, out JsonObject? contact))
        {
            return Error(404, "ErrorItemNotFound");
        }

        string? ifMatch = request.Header("If-Match");
        JsonObject body = request.Json!;
        Patches.Add((id, ifMatch, (JsonObject)body.DeepClone()));
        if (ifMatch is not null && ifMatch != contact["@odata.etag"]!.GetValue<string>())
        {
            return Error(412, "ErrorIrresolvableConflict");
        }

        foreach ((string name, JsonNode? value) in body)
        {
            contact[name] = value?.DeepClone();
        }

        Touch(id);
        return FakeRestResponse.Ok(Public(contact));
    }

    private FakeRestResponse DeleteRequest(string id, FakeRestRequest request)
    {
        if (!_contacts.TryGetValue(id, out JsonObject? contact))
        {
            return Error(404, "ErrorItemNotFound");
        }

        if (request.Header("If-Match") is { } ifMatch && ifMatch != contact["@odata.etag"]!.GetValue<string>())
        {
            return Error(412, "ErrorIrresolvableConflict");
        }

        Remove(id);
        return FakeRestResponse.NoContent;
    }

    private string Create(string folder, JsonObject fields)
    {
        string id = "AAMk-" + (++_ids).ToString(CultureInfo.InvariantCulture) + "=";
        var contact = new JsonObject();
        foreach ((string name, JsonNode? value) in fields)
        {
            contact[name] = value?.DeepClone();
        }

        contact["id"] = id;
        contact["parentFolderId"] = folder;
        _contacts[id] = contact;
        Touch(id);
        return id;
    }

    private void Remove(string id)
    {
        string folder = _contacts[id]["parentFolderId"]!.GetValue<string>();
        _contacts.Remove(id);
        _changed[id] = (folder, ++_sequence);
    }

    private void Touch(string id)
    {
        long sequence = ++_sequence;
        JsonObject contact = _contacts[id];
        string key = "ck" + sequence.ToString(CultureInfo.InvariantCulture);
        contact["changeKey"] = key;
        contact["@odata.etag"] = "W/\"" + key + "\"";
        _changed[id] = (contact["parentFolderId"]!.GetValue<string>(), sequence);
    }

    private static JsonObject Public(JsonObject contact) => (JsonObject)contact.DeepClone();
}
