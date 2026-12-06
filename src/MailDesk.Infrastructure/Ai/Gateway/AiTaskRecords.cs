using System.Text.Json;
using System.Text.Json.Serialization;
using MailDesk.Core.Ai;

namespace MailDesk.Infrastructure.Ai.Gateway;

/// <summary>
/// 任務列中的 JSON：凍結的內容與結束的原因。只有代碼、識別碼與雜湊，沒有任何提示詞、郵件內容或回應。
/// </summary>
internal static class AiTaskRecords
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    /// <summary>凍結的內容。</summary>
    public static string Frozen(AiTaskDefinition definition, AiCallTarget? target)
    {
        var frozen = new FrozenTask(
            AiCodes.Action(definition.Action),
            AiCodes.Priority(definition.Priority),
            definition.Account?.Value,
            Source(definition.Source),
            target?.Provider.Id.Value,
            target?.Provider.Kind,
            target?.Endpoint.Origin,
            target?.Profile.Id.Value,
            target?.Profile.Version,
            target?.Profile.ModelId,
            target?.Effort,
            definition.PromptVersion,
            definition.OutputOptions,
            definition.Content,
            [.. definition.Segments.Select(s => s.Id)],
            definition.Combine is not null,
            definition.ReadCache);
        return JsonSerializer.Serialize(frozen, Options);
    }

    /// <summary>結束的原因。</summary>
    public static string Reasons(IReadOnlyList<AiFailure> failures, IReadOnlyList<AiTaskGap> gaps, AiCancelReason? cancel) =>
        JsonSerializer.Serialize(
            new FinishReasons(failures.Count == 0 ? null : failures, gaps.Count == 0 ? null : gaps, cancel),
            Options);

    private static FrozenSource Source(AiTaskSource source) => source switch
    {
        AiTaskSource.MessagesSource messages => new FrozenSource("messages", [.. messages.Messages.Select(m => new FrozenMessage(m.Message.Value, m.ContentHash))], null, null, null),
        AiTaskSource.SelectionSource selection => new FrozenSource(
            "selection",
            [new FrozenMessage(selection.Message.Message.Value, selection.Message.ContentHash)],
            selection.SelectionHash,
            null,
            null),
        AiTaskSource.DraftSource draft => new FrozenSource("draft", null, draft.SelectionHash, draft.Draft.Value, draft.Revision),
        _ => new FrozenSource("none", null, null, null, null),
    };

    private sealed record FrozenTask(
        string Action,
        string Priority,
        long? Account,
        FrozenSource Source,
        string? Provider,
        AiProviderKind? ProviderKind,
        string? Origin,
        string? ModelProfile,
        int? ModelProfileVersion,
        string? ModelId,
        AiEffort? Effort,
        string PromptVersion,
        string OutputOptions,
        AiOutboundContent Content,
        IReadOnlyList<string> Segments,
        bool Combine,
        bool ReadCache);

    private sealed record FrozenSource(string Kind, IReadOnlyList<FrozenMessage>? Messages, string? SelectionHash, long? Draft, long? Revision);

    private sealed record FrozenMessage(long Id, string ContentHash);

    private sealed record FinishReasons(IReadOnlyList<AiFailure>? Failures, IReadOnlyList<AiTaskGap>? Gaps, AiCancelReason? Cancel);
}
