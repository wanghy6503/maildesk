using System.Globalization;
using System.Text.Json.Nodes;

namespace MailDesk.ProtocolTesting.Contacts;

/// <summary>
/// 行程內的假 Google People API（本機回送位址上的 HTTP 伺服器）：「我的聯絡人」的聯絡人與聯絡人群組、帶版本的修改、同步權杖與分頁，
/// 以及可以設定為過期的同步權杖。只接受 <see cref="AcceptedTokens"/> 中的 Bearer 權杖，其他以 401 拒絕。
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>聯絡人的每次改變（含刪除與成員的增減）記一個序號；同步權杖是序號，增量列出這之後改變的聯絡人，刪除的帶 <c>metadata.deleted</c>。</item>
/// <item>修改只取代 <c>updatePersonFields</c> 列出的欄位；本文的 <c>etag</c> 與目前的不同時以 400 <c>FAILED_PRECONDITION</c> 拒絕。</item>
/// <item>群組的成員記在聯絡人的 <c>memberships</c>；讀取群組（<c>maxMembers</c>）時由聯絡人算出 <c>memberResourceNames</c>。成員的增減不改變群組的版本（與真實的服務一樣不保證）。</item>
/// <item>系統群組 <c>myContacts</c> 與 <c>starred</c> 一律存在，列出時帶 <c>SYSTEM_CONTACT_GROUP</c>。</item>
/// </list>
/// </remarks>
public sealed class FakeGooglePeopleServer : IAsyncDisposable
{
    private readonly Dictionary<string, JsonObject> _people = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _personChanged = new(StringComparer.Ordinal);
    private readonly Dictionary<string, JsonObject> _groups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _groupChanged = new(StringComparer.Ordinal);
    private long _sequence = 1;
    private int _ids;

    public FakeGooglePeopleServer()
    {
        Server = new FakeRestServer(Handle);
        foreach (string system in new[] { "myContacts", "starred" })
        {
            _groups["contactGroups/" + system] = new JsonObject
            {
                ["resourceName"] = "contactGroups/" + system,
                ["etag"] = "g-system",
                ["name"] = system,
                ["formattedName"] = system == "myContacts" ? "My Contacts" : "Starred",
                ["groupType"] = "SYSTEM_CONTACT_GROUP",
            };
        }
    }

    public FakeRestServer Server { get; }

    /// <summary>API 的基底網址（<c>/v1/</c>）。</summary>
    public Uri ApiBase => new(Server.BaseAddress, "v1/");

    /// <summary>接受的 access token。</summary>
    public ISet<string> AcceptedTokens { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>設定時以它判斷權杖是否被接受（取代 <see cref="AcceptedTokens"/>），例如接受假授權伺服器發出的任何權杖。</summary>
    public Func<string, bool>? AcceptToken { get; set; }

    /// <summary>每頁最多幾個項目（小於請求的 <c>pageSize</c> 時以它為準，用來測試分頁）。</summary>
    public int MaxPageSize { get; set; } = 1000;

    /// <summary>早於這個序號的同步權杖視為過期。</summary>
    public long ExpiredBefore { get; set; }

    /// <summary>目前的序號（之後發出的同步權杖不早於它）。</summary>
    public long Sequence => _sequence;

    public IReadOnlyList<FakeRestRequest> Requests => Server.Requests;

    /// <summary>目前的聯絡人（複本）。</summary>
    public JsonObject Person(string resourceName)
    {
        lock (_people)
        {
            return (JsonObject)_people[resourceName].DeepClone();
        }
    }

    /// <summary>以其他用戶端的身分新增一位聯絡人，傳回它的資源名稱。</summary>
    public string AddPerson(JsonObject fields)
    {
        lock (_people)
        {
            return Create(fields);
        }
    }

    /// <summary>以其他用戶端的身分修改一位聯絡人（取代指定的欄位）。</summary>
    public void ChangePerson(string resourceName, JsonObject fields)
    {
        lock (_people)
        {
            foreach ((string name, JsonNode? value) in fields)
            {
                _people[resourceName][name] = value?.DeepClone();
            }

            Touch(resourceName);
        }
    }

    /// <summary>以其他用戶端的身分刪除一位聯絡人。</summary>
    public void DeletePerson(string resourceName)
    {
        lock (_people)
        {
            _people.Remove(resourceName);
            _personChanged[resourceName] = ++_sequence;
        }
    }

    /// <summary>以其他用戶端的身分新增使用者群組，傳回它的資源名稱。</summary>
    public string AddGroup(string name)
    {
        lock (_people)
        {
            return CreateGroup(name);
        }
    }

    /// <summary>群組目前的成員（由聯絡人的 <c>memberships</c> 算出）。</summary>
    public IReadOnlyList<string> Members(string group)
    {
        lock (_people)
        {
            return MembersOf(group);
        }
    }

    /// <summary>目前的群組；不存在時為 <see langword="null"/>。</summary>
    public JsonObject? Group(string resourceName)
    {
        lock (_people)
        {
            return _groups.TryGetValue(resourceName, out JsonObject? group) ? (JsonObject)group.DeepClone() : null;
        }
    }

    public ValueTask DisposeAsync() => Server.DisposeAsync();

    private static FakeRestResponse Error(int status, string state, string? reason = null) => new(status, new JsonObject
    {
        ["error"] = new JsonObject
        {
            ["code"] = status,
            ["message"] = "Rejected by the fake People API.",
            ["status"] = state,
            ["details"] = reason is null ? new JsonArray() : new JsonArray(new JsonObject { ["@type"] = "type.googleapis.com/google.rpc.ErrorInfo", ["reason"] = reason }),
        },
    });

    private FakeRestResponse Handle(FakeRestRequest request)
    {
        lock (_people)
        {
            if (request.BearerToken is not { } token || !(AcceptToken?.Invoke(token) ?? AcceptedTokens.Contains(token)))
            {
                return Error(401, "UNAUTHENTICATED");
            }

            string path = request.Path.StartsWith("/v1/", StringComparison.Ordinal) ? request.Path["/v1/".Length..] : request.Path;
            return (request.Method, path) switch
            {
                ("GET", "people/me/connections") => ListPeople(request),
                ("POST", "people:createContact") => FakeRestResponse.Ok(Public(_people[Create(request.Json!)])),
                ("GET", "contactGroups") => ListGroups(request),
                ("POST", "contactGroups") => CreateGroupRequest(request),
                ("GET", _) when path.StartsWith("people/", StringComparison.Ordinal) => _people.TryGetValue(path, out JsonObject? person) ? FakeRestResponse.Ok(Public(person)) : Error(404, "NOT_FOUND"),
                ("PATCH", _) when path.EndsWith(":updateContact", StringComparison.Ordinal) => Update(path[..^":updateContact".Length], request),
                ("DELETE", _) when path.EndsWith(":deleteContact", StringComparison.Ordinal) => DeleteRequest(path[..^":deleteContact".Length]),
                ("POST", _) when path.EndsWith("/members:modify", StringComparison.Ordinal) => Modify(path[..^"/members:modify".Length], request),
                ("GET", _) when path.StartsWith("contactGroups/", StringComparison.Ordinal) => GetGroup(path, request),
                ("PUT", _) when path.StartsWith("contactGroups/", StringComparison.Ordinal) => RenameGroup(path, request),
                ("DELETE", _) when path.StartsWith("contactGroups/", StringComparison.Ordinal) => DeleteGroup(path, request),
                _ => Error(404, "NOT_FOUND"),
            };
        }
    }

    private FakeRestResponse ListPeople(FakeRestRequest request)
    {
        if (!request.Query.ContainsKey("personFields"))
        {
            return Error(400, "INVALID_ARGUMENT");
        }

        IEnumerable<JsonObject> items;
        if (request.Query.TryGetValue("syncToken", out string? syncToken))
        {
            long since = long.Parse(syncToken, CultureInfo.InvariantCulture);
            if (since < ExpiredBefore)
            {
                return Error(400, "FAILED_PRECONDITION", "EXPIRED_SYNC_TOKEN");
            }

            items = _personChanged.Where(pair => pair.Value > since).OrderBy(pair => pair.Value).Select(pair => _people.TryGetValue(pair.Key, out JsonObject? person)
                ? Public(person)
                : new JsonObject { ["resourceName"] = pair.Key, ["etag"] = "deleted", ["metadata"] = new JsonObject { ["deleted"] = true } });
        }
        else
        {
            items = _people.Values.OrderBy(person => person["resourceName"]!.GetValue<string>(), StringComparer.Ordinal).Select(Public);
        }

        return Page(request, [.. items], "connections", request.Query.GetValueOrDefault("requestSyncToken") == "true");
    }

    private FakeRestResponse ListGroups(FakeRestRequest request)
    {
        IEnumerable<JsonObject> items;
        if (request.Query.TryGetValue("syncToken", out string? syncToken))
        {
            long since = long.Parse(syncToken, CultureInfo.InvariantCulture);
            if (since < ExpiredBefore)
            {
                return Error(400, "FAILED_PRECONDITION", "EXPIRED_SYNC_TOKEN");
            }

            items = _groupChanged.Where(pair => pair.Value > since).OrderBy(pair => pair.Value).Select(pair => _groups.TryGetValue(pair.Key, out JsonObject? group)
                ? WithoutMembers(group)
                : new JsonObject { ["resourceName"] = pair.Key, ["etag"] = "deleted", ["metadata"] = new JsonObject { ["deleted"] = true } });
        }
        else
        {
            items = _groups.Values.OrderBy(group => group["resourceName"]!.GetValue<string>(), StringComparer.Ordinal).Select(WithoutMembers);
        }

        return Page(request, [.. items], "contactGroups", true);
    }

    private FakeRestResponse Page(FakeRestRequest request, List<JsonObject> items, string field, bool syncToken)
    {
        int size = Math.Min(MaxPageSize, int.TryParse(request.Query.GetValueOrDefault("pageSize"), CultureInfo.InvariantCulture, out int requested) && requested > 0 ? requested : 100);
        int offset = int.TryParse(request.Query.GetValueOrDefault("pageToken"), CultureInfo.InvariantCulture, out int start) ? start : 0;
        var body = new JsonObject { [field] = new JsonArray([.. items.Skip(offset).Take(size)]), ["totalItems"] = items.Count };
        if (offset + size < items.Count)
        {
            body["nextPageToken"] = (offset + size).ToString(CultureInfo.InvariantCulture);
        }
        else if (syncToken)
        {
            body["nextSyncToken"] = _sequence.ToString(CultureInfo.InvariantCulture);
        }

        return FakeRestResponse.Ok(body);
    }

    private FakeRestResponse Update(string resourceName, FakeRestRequest request)
    {
        if (!_people.TryGetValue(resourceName, out JsonObject? person))
        {
            return Error(404, "NOT_FOUND");
        }

        JsonObject body = request.Json!;
        string? etag = body["etag"]?.GetValue<string>();
        string? sourceEtag = body["metadata"]?["sources"]?[0]?["etag"]?.GetValue<string>();
        if (etag != person["etag"]!.GetValue<string>() || sourceEtag != person["etag"]!.GetValue<string>())
        {
            return new FakeRestResponse(400, new JsonObject
            {
                ["error"] = new JsonObject
                {
                    ["code"] = 400,
                    ["message"] = "Request person.etag is different than the current person.etag.",
                    ["status"] = "FAILED_PRECONDITION",
                    ["errors"] = new JsonArray(new JsonObject { ["reason"] = "failedPrecondition" }),
                },
            });
        }

        if (!request.Query.TryGetValue("updatePersonFields", out string? fields) || fields.Length == 0)
        {
            return Error(400, "INVALID_ARGUMENT");
        }

        foreach (string field in fields.Split(','))
        {
            person[field] = body[field]?.DeepClone() ?? new JsonArray();
        }

        Touch(resourceName);
        return FakeRestResponse.Ok(Public(person));
    }

    private FakeRestResponse DeleteRequest(string resourceName)
    {
        if (!_people.Remove(resourceName))
        {
            return Error(404, "NOT_FOUND");
        }

        _personChanged[resourceName] = ++_sequence;
        return FakeRestResponse.Ok(new JsonObject());
    }

    private FakeRestResponse CreateGroupRequest(FakeRestRequest request)
    {
        string name = request.Json!["contactGroup"]!["name"]!.GetValue<string>();
        if (_groups.Values.Any(group => group["name"]!.GetValue<string>() == name))
        {
            return Error(409, "ALREADY_EXISTS");
        }

        return FakeRestResponse.Ok(WithoutMembers(_groups[CreateGroup(name)]));
    }

    private FakeRestResponse GetGroup(string resourceName, FakeRestRequest request)
    {
        if (!_groups.TryGetValue(resourceName, out JsonObject? group))
        {
            return Error(404, "NOT_FOUND");
        }

        JsonObject result = WithoutMembers(group);
        int max = int.TryParse(request.Query.GetValueOrDefault("maxMembers"), CultureInfo.InvariantCulture, out int value) ? value : 0;
        if (max > 0)
        {
            result["memberResourceNames"] = new JsonArray([.. MembersOf(resourceName).Take(max).Select(member => JsonValue.Create(member))]);
        }

        return FakeRestResponse.Ok(result);
    }

    private FakeRestResponse RenameGroup(string resourceName, FakeRestRequest request)
    {
        if (!_groups.TryGetValue(resourceName, out JsonObject? group))
        {
            return Error(404, "NOT_FOUND");
        }

        JsonObject body = request.Json!["contactGroup"]!.AsObject();
        if (body["etag"]?.GetValue<string>() != group["etag"]!.GetValue<string>())
        {
            return Error(400, "FAILED_PRECONDITION", "failedPrecondition");
        }

        string name = body["name"]!.GetValue<string>();
        if (_groups.Values.Any(other => other != group && other["name"]!.GetValue<string>() == name))
        {
            return Error(409, "ALREADY_EXISTS");
        }

        group["name"] = name;
        group["formattedName"] = name;
        TouchGroup(resourceName);
        return FakeRestResponse.Ok(WithoutMembers(group));
    }

    private FakeRestResponse DeleteGroup(string resourceName, FakeRestRequest request)
    {
        if (request.Query.GetValueOrDefault("deleteContacts") == "true")
        {
            return Error(400, "INVALID_ARGUMENT");
        }

        if (!_groups.Remove(resourceName))
        {
            return Error(404, "NOT_FOUND");
        }

        _groupChanged[resourceName] = ++_sequence;
        foreach (string member in MembersOf(resourceName))
        {
            SetMembership(member, resourceName, false);
        }

        return FakeRestResponse.Ok(new JsonObject());
    }

    private FakeRestResponse Modify(string resourceName, FakeRestRequest request)
    {
        if (!_groups.ContainsKey(resourceName))
        {
            return Error(404, "NOT_FOUND");
        }

        JsonObject body = request.Json!;
        var notFound = new JsonArray();
        foreach ((string field, bool add) in new[] { ("resourceNamesToAdd", true), ("resourceNamesToRemove", false) })
        {
            foreach (string member in (body[field] as JsonArray ?? []).Select(node => node!.GetValue<string>()))
            {
                if (_people.ContainsKey(member))
                {
                    SetMembership(member, resourceName, add);
                }
                else
                {
                    notFound.Add(member);
                }
            }
        }

        return FakeRestResponse.Ok(new JsonObject { ["notFoundResourceNames"] = notFound });
    }

    private string Create(JsonObject fields)
    {
        string resourceName = "people/c" + (++_ids).ToString(CultureInfo.InvariantCulture);
        var person = new JsonObject();
        foreach ((string name, JsonNode? value) in fields)
        {
            if (name is not ("resourceName" or "etag" or "metadata"))
            {
                person[name] = value?.DeepClone();
            }
        }

        person["resourceName"] = resourceName;
        person["memberships"] ??= new JsonArray(Membership("contactGroups/myContacts"));
        _people[resourceName] = person;
        Touch(resourceName);
        return resourceName;
    }

    private string CreateGroup(string name)
    {
        string resourceName = "contactGroups/g" + (++_ids).ToString(CultureInfo.InvariantCulture);
        _groups[resourceName] = new JsonObject { ["resourceName"] = resourceName, ["name"] = name, ["formattedName"] = name, ["groupType"] = "USER_CONTACT_GROUP" };
        TouchGroup(resourceName);
        return resourceName;
    }

    private void SetMembership(string person, string group, bool member)
    {
        JsonArray memberships = _people[person]["memberships"] as JsonArray ?? [];
        JsonNode? existing = memberships.FirstOrDefault(node => node?["contactGroupMembership"]?["contactGroupResourceName"]?.GetValue<string>() == group);
        if (member && existing is null)
        {
            memberships.Add(Membership(group));
        }
        else if (!member && existing is not null)
        {
            memberships.Remove(existing);
        }

        _people[person]["memberships"] = memberships;
        Touch(person);
    }

    private List<string> MembersOf(string group) =>
        [.. _people.Values
            .Where(person => (person["memberships"] as JsonArray ?? []).Any(node => node?["contactGroupMembership"]?["contactGroupResourceName"]?.GetValue<string>() == group))
            .Select(person => person["resourceName"]!.GetValue<string>())
            .Order(StringComparer.Ordinal)];

    private static JsonObject Membership(string group) =>
        new() { ["contactGroupMembership"] = new JsonObject { ["contactGroupResourceName"] = group, ["contactGroupId"] = group.Split('/')[^1] } };

    private void Touch(string resourceName)
    {
        long sequence = ++_sequence;
        string etag = "e" + sequence.ToString(CultureInfo.InvariantCulture);
        JsonObject person = _people[resourceName];
        person["etag"] = etag;
        person["metadata"] = new JsonObject
        {
            ["sources"] = new JsonArray(new JsonObject { ["type"] = "CONTACT", ["id"] = resourceName.Split('/')[^1], ["etag"] = etag }),
            ["objectType"] = "PERSON",
        };
        _personChanged[resourceName] = sequence;
    }

    private void TouchGroup(string resourceName)
    {
        long sequence = ++_sequence;
        _groups[resourceName]["etag"] = "g" + sequence.ToString(CultureInfo.InvariantCulture);
        _groupChanged[resourceName] = sequence;
    }

    private JsonObject WithoutMembers(JsonObject group)
    {
        var copy = (JsonObject)group.DeepClone();
        copy["memberCount"] = MembersOf(group["resourceName"]!.GetValue<string>()).Count;
        return copy;
    }

    private static JsonObject Public(JsonObject person) => (JsonObject)person.DeepClone();
}
