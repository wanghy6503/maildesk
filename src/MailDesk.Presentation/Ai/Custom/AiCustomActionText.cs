using MailDesk.Core.Ai;

namespace MailDesk.Presentation.Ai.Custom;

/// <summary>自訂動作的範圍與輸出類型轉成介面文字。</summary>
public static class AiCustomActionText
{
    /// <summary>每一種範圍，依顯示的順序。</summary>
    public static IReadOnlyList<AiCustomActionScopes> EachScope { get; } =
        [AiCustomActionScopes.Message, AiCustomActionScopes.Thread, AiCustomActionScopes.Selection, AiCustomActionScopes.Draft];

    /// <summary>一種範圍的名稱，例如「整串」。</summary>
    public static string Scope(AiCustomActionScopes scope) => AiCustomActionStrings.Get("Scope." + scope);

    /// <summary>適用範圍的清單，例如「單封郵件、整串」；依顯示的順序。</summary>
    public static string Scopes(AiCustomActionScopes scopes) =>
        string.Join(AiStrings.Get("ListSeparator"), EachScope.Where(scope => scopes.HasFlag(scope)).Select(Scope));

    /// <summary>輸出類型的名稱，例如「建議回覆」。</summary>
    public static string Output(AiCustomActionOutput output) => AiCustomActionStrings.Get("Output." + output);
}
