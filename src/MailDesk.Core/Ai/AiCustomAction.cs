using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Ai.Reading;

namespace MailDesk.Core.Ai;

/// <summary>自訂動作的識別碼：建立時隨機產生，永遠不重複使用。</summary>
[JsonConverter(typeof(AiCustomActionIdJsonConverter))]
public readonly record struct AiCustomActionId
{
    /// <exception cref="ArgumentException"><paramref name="value"/> 是空白。</exception>
    public AiCustomActionId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        Value = value;
    }

    public string Value { get; }

    /// <summary>新的隨機識別碼。</summary>
    public static AiCustomActionId New() => new(Guid.NewGuid().ToString("N"));

    public override string ToString() => Value ?? string.Empty;
}

/// <summary>自訂動作適用的範圍，可以多選。閱讀助手與撰寫助手的動作清單只列出適用於目前範圍的自訂動作。</summary>
[Flags]
[JsonConverter(typeof(JsonStringEnumConverter<AiCustomActionScopes>))]
public enum AiCustomActionScopes
{
    None = 0,

    /// <summary>閱讀區的單封郵件。</summary>
    Message = 1,

    /// <summary>閱讀區的整串。</summary>
    Thread = 2,

    /// <summary>閱讀區中選取的文字。</summary>
    Selection = 4,

    /// <summary>撰寫中的草稿（撰寫助手）。</summary>
    Draft = 8,
}

/// <summary>自訂動作的輸出類型；結果沿用閱讀助手的結果模型。</summary>
[JsonConverter(typeof(JsonStringEnumConverter<AiCustomActionOutput>))]
public enum AiCustomActionOutput
{
    /// <summary>文字：閱讀的範圍是受限的 Markdown（可以以代號引用來源），草稿的範圍是純文字。</summary>
    Text,

    /// <summary>建議回覆：最多三則，各有語氣與內文。</summary>
    ReplySuggestions,
}

/// <summary>
/// 使用者自訂的動作：名稱、使用者撰寫的指示、適用範圍、輸出類型與模型。存在 AI 設定中（<see cref="AiSettings.CustomActions"/>），
/// 由 <see cref="IAiSettingsService"/> 建立與修改：內容任何實際的修改都讓 <see cref="Version"/> 加一，內容相同的修改不改變版本。
/// </summary>
/// <remarks>
/// 自訂動作只是提示詞的範本：執行時沿用內容處理類動作的任務、圍欄、外傳與結果機制，請求沒有任何工具，
/// 也不能改變存取政策或授權；結果只是文字或建議回覆。
/// </remarks>
public sealed record AiCustomAction
{
    public required AiCustomActionId Id { get; init; }

    /// <summary>顯示的名稱（去掉前後空白，最多 <see cref="AiCustomActionRules.MaxNameLength"/> 個字元）。</summary>
    public required string Name { get; init; }

    /// <summary>使用者撰寫的指示（換行正規化為 <c>\n</c>、去掉前後空白，最多 <see cref="AiCustomActionRules.MaxInstructionsLength"/> 個字元）。</summary>
    public required string Instructions { get; init; }

    /// <summary>適用的範圍，至少一種。</summary>
    public AiCustomActionScopes Scopes { get; init; }

    public AiCustomActionOutput Output { get; init; }

    /// <summary>指定的模型設定檔；<see langword="null"/> 時使用「自訂動作」這個動作的模型或預設模型。模型設定檔被刪除時改回未指定。</summary>
    public AiModelProfileId? Model { get; init; }

    /// <summary>版本，從 1 開始；任何實際的修改都加一。</summary>
    public int Version { get; init; } = 1;

    /// <summary>適用於 <paramref name="scope"/>（一種範圍）。</summary>
    public bool AppliesTo(AiCustomActionScopes scope) => scope != AiCustomActionScopes.None && (Scopes & scope) == scope;
}

/// <summary>新增或修改自訂動作的內容；以 <see cref="AiCustomActionRules.Validate"/> 檢查。</summary>
/// <param name="Name">名稱。</param>
/// <param name="Instructions">使用者的指示。</param>
/// <param name="Scopes">適用的範圍，至少一種。</param>
/// <param name="Output">輸出類型。</param>
/// <param name="Model">指定的模型設定檔；<see langword="null"/> 是使用預設。</param>
public sealed record AiCustomActionDraft(
    string Name,
    string Instructions,
    AiCustomActionScopes Scopes,
    AiCustomActionOutput Output,
    AiModelProfileId? Model = null);

/// <summary>自訂動作的內容不合法的原因（可以同時有多項）。</summary>
[Flags]
public enum AiCustomActionProblems
{
    None = 0,

    /// <summary>名稱是空白。</summary>
    NameRequired = 1,

    /// <summary>名稱超過 <see cref="AiCustomActionRules.MaxNameLength"/> 個字元。</summary>
    NameTooLong = 2,

    /// <summary>指示是空白。</summary>
    InstructionsRequired = 4,

    /// <summary>指示超過 <see cref="AiCustomActionRules.MaxInstructionsLength"/> 個字元。</summary>
    InstructionsTooLong = 8,

    /// <summary>沒有選任何適用的範圍，或範圍、輸出類型不是定義的值。</summary>
    ScopeRequired = 16,
}

/// <summary>自訂動作的規則：長度上限、正規化、檢查與範圍的對應。設定服務與介面使用同一套規則。</summary>
public static class AiCustomActionRules
{
    /// <summary>名稱的長度上限（字元）：名稱顯示在助手的動作清單中。</summary>
    public const int MaxNameLength = 60;

    /// <summary>指示的長度上限（字元）：指示每次執行都會送出，計入輸入的預算。</summary>
    public const int MaxInstructionsLength = 4000;

    private const AiCustomActionScopes AllScopes =
        AiCustomActionScopes.Message | AiCustomActionScopes.Thread | AiCustomActionScopes.Selection | AiCustomActionScopes.Draft;

    /// <summary>正規化：名稱去掉前後空白，指示的換行統一為 <c>\n</c> 並去掉前後空白；其他欄位不變。</summary>
    public static AiCustomActionDraft Normalize(AiCustomActionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return draft with
        {
            Name = (draft.Name ?? string.Empty).Trim(),
            Instructions = (draft.Instructions ?? string.Empty).ReplaceLineEndings("\n").Trim(),
        };
    }

    /// <summary>以正規化之後的內容檢查名稱、指示與範圍；模型設定檔是否存在由設定服務檢查。</summary>
    public static AiCustomActionProblems Validate(AiCustomActionDraft draft)
    {
        AiCustomActionDraft normalized = Normalize(draft);
        AiCustomActionProblems problems = AiCustomActionProblems.None;
        if (normalized.Name.Length == 0)
        {
            problems |= AiCustomActionProblems.NameRequired;
        }
        else if (normalized.Name.Length > MaxNameLength)
        {
            problems |= AiCustomActionProblems.NameTooLong;
        }

        if (normalized.Instructions.Length == 0)
        {
            problems |= AiCustomActionProblems.InstructionsRequired;
        }
        else if (normalized.Instructions.Length > MaxInstructionsLength)
        {
            problems |= AiCustomActionProblems.InstructionsTooLong;
        }

        if (normalized.Scopes == AiCustomActionScopes.None || (normalized.Scopes & ~AllScopes) != 0 || !Enum.IsDefined(normalized.Output))
        {
            problems |= AiCustomActionProblems.ScopeRequired;
        }

        return problems;
    }

    /// <summary>
    /// 以內容建立自訂動作（正規化之後）。設定服務與測試用的替身以它維持相同的規則。
    /// </summary>
    /// <param name="settings">目前的設定；指定的模型設定檔必須存在於其中。</param>
    /// <param name="draft">內容。</param>
    /// <param name="id">識別碼。</param>
    /// <param name="version">版本。</param>
    /// <exception cref="ArgumentException">內容不合法，或指定的模型設定檔不存在。</exception>
    public static AiCustomAction Build(AiSettings settings, AiCustomActionDraft draft, AiCustomActionId id, int version)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(draft);
        AiCustomActionProblems problems = Validate(draft);
        if (problems != AiCustomActionProblems.None)
        {
            throw new ArgumentException($"The custom action is not valid ({problems}).", nameof(draft));
        }

        if (draft.Model is { } model && settings.FindModel(model) is null)
        {
            throw new ArgumentException("The custom action's model profile does not exist.", nameof(draft));
        }

        AiCustomActionDraft normalized = Normalize(draft);
        return new AiCustomAction
        {
            Id = id,
            Name = normalized.Name,
            Instructions = normalized.Instructions,
            Scopes = normalized.Scopes,
            Output = normalized.Output,
            Model = normalized.Model,
            Version = version,
        };
    }

    /// <summary>
    /// 修改的結果：內容實際改變時是版本加一的新物件；正規化之後與 <paramref name="current"/> 相同時傳回 <paramref name="current"/> 本身。
    /// </summary>
    /// <exception cref="ArgumentException">內容不合法，或指定的模型設定檔不存在。</exception>
    public static AiCustomAction Update(AiSettings settings, AiCustomAction current, AiCustomActionDraft draft)
    {
        ArgumentNullException.ThrowIfNull(current);
        AiCustomAction candidate = Build(settings, draft, current.Id, current.Version);
        return candidate == current ? current : candidate with { Version = current.Version + 1 };
    }

    /// <summary>
    /// 把清單中的一個自訂動作移到 <paramref name="index"/>（從 0 開始，超出範圍時限制在清單之內），其餘的相對順序不變。
    /// </summary>
    /// <exception cref="KeyNotFoundException">清單中沒有這個自訂動作。</exception>
    public static IReadOnlyList<AiCustomAction> Move(IReadOnlyList<AiCustomAction> actions, AiCustomActionId id, int index)
    {
        ArgumentNullException.ThrowIfNull(actions);
        AiCustomAction moving = actions.FirstOrDefault(action => action.Id == id) ?? throw new KeyNotFoundException("The custom action does not exist.");
        List<AiCustomAction> rest = [.. actions.Where(action => action.Id != id)];
        rest.Insert(Math.Clamp(index, 0, rest.Count), moving);
        return rest;
    }

    /// <summary>
    /// 刪除模型設定檔之後的自訂動作：指向被刪除的模型設定檔的改回未指定（使用預設），版本加一；其他的不變。
    /// </summary>
    public static IReadOnlyList<AiCustomAction> WithoutModels(IReadOnlyList<AiCustomAction> actions, IReadOnlySet<AiModelProfileId> removed)
    {
        ArgumentNullException.ThrowIfNull(actions);
        ArgumentNullException.ThrowIfNull(removed);
        return [.. actions.Select(action => action.Model is { } model && removed.Contains(model) ? action with { Model = null, Version = action.Version + 1 } : action)];
    }

    /// <summary>閱讀助手的範圍對應的自訂動作範圍。</summary>
    /// <exception cref="ArgumentOutOfRangeException">不是定義的範圍。</exception>
    public static AiCustomActionScopes ScopeOf(AiReadingScopeKind kind) => kind switch
    {
        AiReadingScopeKind.Message => AiCustomActionScopes.Message,
        AiReadingScopeKind.Thread => AiCustomActionScopes.Thread,
        AiReadingScopeKind.Selection => AiCustomActionScopes.Selection,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a reading scope."),
    };
}

internal sealed class AiCustomActionIdJsonConverter : JsonConverter<AiCustomActionId>
{
    public override AiCustomActionId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        string? text = reader.GetString();
        return string.IsNullOrWhiteSpace(text) ? throw new JsonException("A custom action identifier must not be empty.") : new AiCustomActionId(text);
    }

    public override void Write(Utf8JsonWriter writer, AiCustomActionId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
}
