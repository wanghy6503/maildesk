using System.Text.RegularExpressions;
using MailDesk.Core.Ai.Reading;
using MailDesk.Infrastructure.Ai.Prompts;

namespace MailDesk.Infrastructure.Ai.PostProcessing;

/// <summary>
/// 把閱讀動作的輸出文字解析成型別化的結果，並套用確定性的後處理（來源、引用的原文、期限、負責人）。
/// 解析的文字是任務快照的文字：有彙整時是彙整的輸出；沒有彙整而分段時是各段的輸出以空行相接（擷取待辦合併各段的項目，翻譯依代號分開）。
/// </summary>
public static partial class AiReadingResultParser
{
    /// <summary>最多保留的建議回覆數。</summary>
    public const int MaxReplies = 3;

    /// <summary>摘要；沒有合格的 JSON 時為 <see langword="null"/>。</summary>
    public static AiSummaryResult? Summary(AiReadingRequest request, string? text)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (AiReadingPrompts.Summary.Parse(text) is not { } output)
        {
            return null;
        }

        return new AiSummaryResult(
            Sourced(output.Points!, request),
            Sourced(output.Asks!, request),
            output.NeedsAction!.ToLowerInvariant() switch
            {
                "yes" => AiNeedsAction.Yes,
                "no" => AiNeedsAction.No,
                _ => AiNeedsAction.Unclear,
            },
            output.Reason!.Trim());
    }

    /// <summary>
    /// 擷取的待辦，合併文字中每一個合格的 JSON 物件（分段處理時各段一個）並去掉重複的項目；沒有任何合格的 JSON 時為 <see langword="null"/>。
    /// 每一項：無效的來源代號移除並標示；引用的原文不在所引用的郵件中時標示；負責人與期限必須出現在所引用的郵件中，
    /// 期限再以第一封引用的郵件的日期為基準解析到日，否則是空值。沒有有效來源的項目以全部的來源驗證。
    /// </summary>
    public static AiTodoResult? Todos(AiReadingRequest request, string? text)
    {
        ArgumentNullException.ThrowIfNull(request);
        IReadOnlyList<TodosOutput> outputs = AiReadingPrompts.Todos.ParseAll(text);
        if (outputs.Count == 0)
        {
            return null;
        }

        var items = new List<AiTodoItem>();
        var seen = new HashSet<(string, string)>();
        foreach (TodoOutput item in outputs.SelectMany(output => output.Items!).OfType<TodoOutput>())
        {
            string task = item.Task!.Trim();
            string quote = AiTextMatch.Unwrap(item.Quote);
            if (!seen.Add((AiTextMatch.Normalize(task), AiTextMatch.Normalize(quote))))
            {
                continue;
            }

            (IReadOnlyList<AiCitation> citations, AiItemMarks marks) = AiSourceCodes.Resolve(item.Sources, request.Sources);
            List<AiReadingSource> evidence = citations.Count > 0
                ? [.. citations.Select(c => request.Sources.First(s => s.Code == c.Code))]
                : [.. request.Sources];
            string evidenceText = string.Join("\n\n", evidence.Select(s => s.Text));
            if (!AiTextMatch.OccursIn(quote, evidenceText))
            {
                marks |= AiItemMarks.QuoteNotFound;
            }

            string? owner = null;
            if (!AiTextMatch.IsNoValue(item.Owner))
            {
                if (AiTextMatch.OccursIn(item.Owner, evidenceText))
                {
                    owner = AiTextMatch.Unwrap(item.Owner);
                }
                else
                {
                    marks |= AiItemMarks.OwnerNotFound;
                }
            }

            string? dueText = null;
            DateOnly? due = null;
            if (!AiTextMatch.IsNoValue(item.Due))
            {
                if (AiTextMatch.OccursIn(item.Due, evidenceText))
                {
                    dueText = AiTextMatch.Unwrap(item.Due);
                    due = AiDateResolver.Resolve(dueText, DateOnly.FromDateTime(evidence[0].Date.DateTime));
                }

                if (due is null)
                {
                    marks |= AiItemMarks.DueNotResolved;
                }
            }

            items.Add(new AiTodoItem(task, owner, dueText, due, quote, citations, marks));
        }

        return new AiTodoResult(items);
    }

    /// <summary>建議回覆（最多 <see cref="MaxReplies"/> 則）；沒有合格的 JSON 時為 <see langword="null"/>。</summary>
    public static AiReplySuggestionsResult? Replies(string? text)
    {
        if (AiReadingPrompts.Replies.Parse(text) is not { } output)
        {
            return null;
        }

        return new AiReplySuggestionsResult([.. output.Replies!.Take(MaxReplies).Select(reply => new AiReplySuggestion(
            reply!.Tone!.ToLowerInvariant() switch
            {
                "formal" => AiReplyTone.Formal,
                "friendly" => AiReplyTone.Friendly,
                _ => AiReplyTone.Direct,
            },
            reply.Body!.Trim()))]);
    }

    /// <summary>
    /// 翻譯：依 <c>[m1]</c>、<c>[m1#2]</c> 這類單獨一行的代號分開，同一封郵件的各段依序合併，再以空行分段與原文對照。
    /// 只有一封郵件而模型沒有寫代號時，整段是那封郵件的翻譯。沒有任何文字時為 <see langword="null"/>。
    /// </summary>
    public static AiTranslationResult? Translation(AiReadingRequest request, string? text)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var translated = new Dictionary<string, List<string>>();
        string? current = request.Sources.Count == 1 ? request.Sources[0].Code : null;
        foreach (string line in text.ReplaceLineEndings("\n").Split('\n'))
        {
            Match marker = CodeLine().Match(line);
            if (marker.Success && AiSourceCodes.Normalize(marker.Groups[1].Value) is { } code && request.Sources.Any(s => s.Code == code))
            {
                current = code;
                if (marker.Groups[2].Value.Length > 0)
                {
                    Add(translated, current, marker.Groups[2].Value);
                }

                continue;
            }

            if (current is not null)
            {
                Add(translated, current, line);
            }
        }

        var messages = new List<AiTranslatedMessage>();
        foreach (AiReadingSource source in request.Sources)
        {
            if (translated.TryGetValue(source.Code, out List<string>? lines) && string.Join('\n', lines).Trim() is { Length: > 0 } translation)
            {
                messages.Add(new AiTranslatedMessage(source.Code, source.Message, SplitParagraphs(source.Text), SplitParagraphs(translation)));
            }
        }

        return messages.Count == 0 ? null : new AiTranslationResult(messages);
    }

    /// <summary>提問的回答與它的引用；沒有任何文字時為 <see langword="null"/>。</summary>
    public static AiThreadAnswer? Answer(AiReadingRequest request, string? text)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        string answer = text.Trim();
        (IReadOnlyList<AiCitation> citations, IReadOnlyList<string> invalid) = AiSourceCodes.FromText(answer, request.Sources);
        return new AiThreadAnswer(answer, citations, invalid);
    }

    /// <summary>以空行分段，每段去掉前後的空白。</summary>
    public static IReadOnlyList<string> SplitParagraphs(string text) =>
        [.. Paragraph().Split(text.ReplaceLineEndings("\n").Trim()).Select(p => p.Trim()).Where(p => p.Length > 0)];

    private static List<AiSourcedText> Sourced(List<SourcedOutput?> items, AiReadingRequest request)
    {
        var result = new List<AiSourcedText>();
        foreach (SourcedOutput item in items.OfType<SourcedOutput>())
        {
            if (AiTextMatch.IsNoValue(item.Text))
            {
                continue;
            }

            (IReadOnlyList<AiCitation> citations, AiItemMarks marks) = AiSourceCodes.Resolve(item.Sources, request.Sources);
            result.Add(new AiSourcedText(item.Text!.Trim(), citations, marks));
        }

        return result;
    }

    private static void Add(Dictionary<string, List<string>> translated, string code, string line)
    {
        if (!translated.TryGetValue(code, out List<string>? lines))
        {
            translated[code] = lines = [];
        }

        lines.Add(line);
    }

    // 單獨一行的代號（可以接著同一行的文字）：[m1]、[m1#2]
    [GeneratedRegex(@"^\s*\[\s*([mM]\d{1,6}(?:#\d{1,4})?)\s*\]\s*(.*)$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeLine();

    [GeneratedRegex(@"\n[ \t]*\n\s*", RegexOptions.CultureInvariant)]
    private static partial Regex Paragraph();
}
