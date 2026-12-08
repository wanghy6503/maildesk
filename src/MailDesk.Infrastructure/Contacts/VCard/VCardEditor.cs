namespace MailDesk.Infrastructure.Contacts.VCard;

/// <summary>一個屬性與它在欄位中對應的值。</summary>
internal readonly record struct VCardBound<T>(T Item, VCardProperty Property);

/// <summary>
/// 修改一張卡片的屬性序列：以參照（不是內容）辨認屬性，所以內容相同的兩行也能分別修改。只有 3.0 與 4.0 的卡片會被修改。
/// </summary>
internal sealed class VCardEditor(VCardVersion version, IEnumerable<VCardProperty> properties)
{
    private readonly List<VCardProperty> _properties = [.. properties];

    public VCardVersion Version { get; } = version;

    public IReadOnlyList<VCardProperty> Properties => _properties;

    public VCardDocument ToDocument() => new(Version, [.. _properties]);

    public VCardProperty? First(string name) => _properties.FirstOrDefault(property => property.Is(name));

    public int IndexOf(VCardProperty property) => _properties.FindIndex(candidate => ReferenceEquals(candidate, property));

    public void Replace(VCardProperty property, VCardProperty replacement) => _properties[IndexOf(property)] = replacement;

    public void Add(VCardProperty property) => _properties.Add(property);

    public void Insert(int index, VCardProperty property) => _properties.Insert(index, property);

    /// <summary>
    /// 刪除屬性，以及只屬於它們的群組前綴的伴隨屬性：刪除之後，一個群組前綴剩下的屬性都是 <c>X-</c> 開頭的
    /// （例如 <c>item1.X-ABLabel</c>）時一併刪除；同一個前綴還有其他屬性（例如另一個欄位）時保留。
    /// </summary>
    public void Remove(IEnumerable<VCardProperty> targets)
    {
        List<VCardProperty> removed = [.. targets];
        _properties.RemoveAll(property => removed.Exists(target => ReferenceEquals(target, property)));
        foreach (string group in removed.Select(property => property.Group).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            List<VCardProperty> rest = _properties.FindAll(property => string.Equals(property.Group, group, StringComparison.OrdinalIgnoreCase));
            if (rest.TrueForAll(property => property.Name.StartsWith("X-", StringComparison.OrdinalIgnoreCase)))
            {
                _properties.RemoveAll(property => rest.Exists(companion => ReferenceEquals(companion, property)));
            }
        }
    }

    /// <summary>
    /// 設定第一個名稱是 <paramref name="name"/> 的屬性的文字值（跳脫後寫入，參數保留）；沒有時在最後新增。
    /// 值是空的而且 <paramref name="keepWhenEmpty"/> 為否時刪除那個屬性。
    /// </summary>
    public void SetText(string name, string value, bool keepWhenEmpty = false)
    {
        VCardProperty? property = First(name);
        if (value.Length == 0 && !keepWhenEmpty)
        {
            if (property is not null)
            {
                Remove([property]);
            }

            return;
        }

        string escaped = VCardSyntax.Escape(value);
        if (property is null)
        {
            Add(VCardProperty.Create(null, name, [], escaped));
        }
        else if (VCardSyntax.Unescape(property.Value, escaped: true).Trim() != value)
        {
            Replace(property, property.WithValue(escaped));
        }
    }

    /// <summary>
    /// 設定結構化屬性（以分號分隔的值）中指定的部分；其他部分（包含模型沒有的部分）的原文不變，只有值不同的部分重新跳脫寫入。
    /// 沒有這個屬性時以 <paramref name="parts"/> 新增（只有在有非空白的部分時）；每個部分都空白而且 <paramref name="deleteWhenEmpty"/> 時刪除。
    /// </summary>
    /// <param name="name">屬性名稱。</param>
    /// <param name="parts">部分的位置與新值。</param>
    /// <param name="deleteWhenEmpty">每個部分都空白時刪除屬性；否則保留空白的部分（例如 3.0 必須有的 <c>N</c>）。</param>
    /// <param name="minimumComponents">新增時至少寫出的部分數（例如 <c>N</c> 的五個）。</param>
    public void SetComponents(string name, IReadOnlyList<(int Index, string Value)> parts, bool deleteWhenEmpty, int minimumComponents)
    {
        VCardProperty? property = First(name);
        if (property is null)
        {
            if (parts.Any(part => part.Value.Length > 0) || !deleteWhenEmpty)
            {
                Add(VCardProperty.Create(null, name, [], ComposeComponents([.. Enumerable.Repeat(string.Empty, minimumComponents)], parts)));
            }

            return;
        }

        string value = ComposeComponents(VCardSyntax.SplitStructured(property.Value, ';'), parts);
        if (deleteWhenEmpty && VCardSyntax.SplitStructured(value, ';').TrueForAll(part => VCardSyntax.Unescape(part, escaped: true).Trim().Length == 0))
        {
            Remove([property]);
        }
        else if (value != property.Value)
        {
            Replace(property, property.WithValue(value));
        }
    }

    /// <summary>
    /// 以 <paramref name="target"/> 取代一個多值欄位對應的屬性，盡量少改動：
    /// 先配對值與種類都相同的（不改），再配對值相同、種類不同的（只改類型），剩下的依順序配對（改值，保留參數與群組前綴），
    /// 多出的刪除（連同伴隨屬性）、不足的新增在前一個項目之後。結果的順序與 <paramref name="target"/> 不同時才搬動屬性，
    /// 仍然不同（例如偏好的標示決定順序）時交給 <paramref name="fixOrder"/>。
    /// </summary>
    public void ApplyList<T>(
        Func<IReadOnlyList<VCardProperty>, List<VCardBound<T>>> project,
        IReadOnlyList<T> target,
        Func<T, T, bool> sameValue,
        Func<VCardProperty, T, T, VCardProperty> modify,
        Func<T, VCardProperty> create,
        Action<VCardEditor, IReadOnlyList<VCardProperty>>? fixOrder = null)
        where T : notnull
    {
        List<VCardBound<T>> current = project(_properties);
        int[] assigned = [.. Enumerable.Repeat(-1, target.Count)];
        bool[] used = new bool[current.Count];
        Match((item, wanted) => EqualityComparer<T>.Default.Equals(item, wanted));
        Match(sameValue);
        Match((_, _) => true);

        var placed = new VCardProperty?[target.Count];
        for (int t = 0; t < target.Count; t++)
        {
            if (assigned[t] >= 0)
            {
                VCardBound<T> bound = current[assigned[t]];
                VCardProperty property = bound.Property;
                if (!EqualityComparer<T>.Default.Equals(bound.Item, target[t]))
                {
                    VCardProperty modified = modify(property, bound.Item, target[t]);
                    Replace(property, modified);
                    property = modified;
                }

                placed[t] = property;
            }
        }

        Remove(current.Where((_, c) => !used[c]).Select(bound => bound.Property));

        for (int t = 0; t < target.Count; t++)
        {
            if (placed[t] is not null)
            {
                continue;
            }

            VCardProperty created = create(target[t]);
            int index = t > 0 ? IndexOf(placed[t - 1]!) + 1
                : placed.OfType<VCardProperty>().Select(IndexOf).DefaultIfEmpty(_properties.Count).Min();
            Insert(index, created);
            placed[t] = created;
        }

        if (Projects(project, target))
        {
            return;
        }

        VCardProperty[] ordered = [.. placed.OfType<VCardProperty>()];
        int[] slots = [.. ordered.Select(IndexOf).Order()];
        for (int i = 0; i < slots.Length; i++)
        {
            _properties[slots[i]] = ordered[i];
        }

        if (fixOrder is not null && !Projects(project, target))
        {
            fixOrder(this, ordered);
        }

        void Match(Func<T, T, bool> matches)
        {
            for (int t = 0; t < target.Count; t++)
            {
                for (int c = 0; c < current.Count && assigned[t] < 0; c++)
                {
                    if (!used[c] && matches(current[c].Item, target[t]))
                    {
                        assigned[t] = c;
                        used[c] = true;
                    }
                }
            }
        }
    }

    /// <summary>
    /// 改寫類型：所有 <c>TYPE</c> 參數（與 2.1 不帶名稱的類型）合併為一個，去掉 <paramref name="remove"/> 認得的值、加上 <paramref name="add"/>，
    /// 其他值（含不認得的）保留原文；放在原本第一個類型參數的位置，沒有任何值時不寫 <c>TYPE</c>。
    /// </summary>
    public static VCardProperty WithTypes(VCardProperty property, Func<string, bool> remove, IReadOnlyList<string> add, params string[] dropParameters)
    {
        var tokens = new List<string>();
        var kept = new List<VCardParameter>();
        int position = -1;
        foreach (VCardParameter parameter in property.Parameters)
        {
            if (!parameter.Is("TYPE") && (parameter.Name is not null || parameter.IsBareEncoding))
            {
                if (parameter.Name is null || !dropParameters.Contains(parameter.Name))
                {
                    kept.Add(parameter);
                }

                continue;
            }

            position = position < 0 ? kept.Count : position;
            tokens.AddRange(TypeTokens(parameter));
        }

        tokens.RemoveAll(token => remove(token));
        tokens.AddRange(add.Where(token => !tokens.Contains(token, StringComparer.OrdinalIgnoreCase)));
        if (tokens.Count > 0)
        {
            kept.Insert(position < 0 ? kept.Count : position, VCardParameter.Create("TYPE", tokens));
        }

        return property.Rebuild(kept, property.Value);
    }

    /// <summary>屬性的所有類型值（<c>TYPE=a,b</c>、<c>TYPE="a,b"</c>、重複的 <c>TYPE</c>、2.1 不帶名稱的類型），依原文的順序。</summary>
    public static IEnumerable<string> TypeTokens(VCardProperty property) =>
        property.Parameters.Where(parameter => parameter.Is("TYPE") || (parameter.Name is null && !parameter.IsBareEncoding)).SelectMany(TypeTokens);

    private static IEnumerable<string> TypeTokens(VCardParameter parameter) =>
        parameter.Values.SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    /// <summary>
    /// 把 <paramref name="parts"/> 寫入結構化值的各部分（<paramref name="components"/> 是尚未解除跳脫的原文）：
    /// 解除跳脫後與新值相同的部分保留原文，不同的部分寫入跳脫後的新值，不足的部分以空白補上；傳回以分號接起的值。
    /// </summary>
    public static string ComposeComponents(List<string> components, IReadOnlyList<(int Index, string Value)> parts)
    {
        foreach ((int index, string value) in parts)
        {
            string current = index < components.Count ? VCardSyntax.Unescape(components[index], escaped: true).Trim() : string.Empty;
            if (current == value)
            {
                continue;
            }

            while (components.Count <= index)
            {
                components.Add(string.Empty);
            }

            components[index] = VCardSyntax.Escape(value);
        }

        return string.Join(';', components);
    }

    private bool Projects<T>(Func<IReadOnlyList<VCardProperty>, List<VCardBound<T>>> project, IReadOnlyList<T> target) =>
        project(_properties).Select(bound => bound.Item).SequenceEqual(target);
}
