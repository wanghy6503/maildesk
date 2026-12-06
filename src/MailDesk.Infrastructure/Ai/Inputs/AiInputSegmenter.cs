using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Mailbox;

namespace MailDesk.Infrastructure.Ai.Inputs;

/// <summary>一段輸入：段落識別與它的資料（一或多個圍欄）。</summary>
/// <param name="Id">段落識別：沒有分段時是 <c>m1</c> 或 <c>m1-m5</c>；分段時是郵件的代號，太長的郵件是 <c>m1#1</c>、<c>m1#2</c>。</param>
/// <param name="Data">圍欄的文字，依時間順序。</param>
public sealed record AiInputPart(string Id, string Data);

/// <summary>
/// 依輸入的預算（token，以保守的估計計算）分段：全部放得下時是一段；否則每封郵件一段，
/// 太長的郵件依段落（空行）切成多段，每段都帶那封郵件的標頭，代號是 <c>m1#1</c>、<c>m1#2</c>…；一個段落本身太長時再依長度切開。
/// </summary>
public static class AiInputSegmenter
{
    /// <summary>每段資料的最小預算；模型的 context 很小時仍以這個大小分段，由端點決定是否接受。</summary>
    public const long MinimumBudget = 500;

    /// <summary>分段。</summary>
    /// <param name="messages">送出的郵件，依時間順序；至少一封。</param>
    /// <param name="budget">每段資料的預算（token）。</param>
    public static IReadOnlyList<AiInputPart> Split(IReadOnlyList<AiInputMessage> messages, long budget)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentOutOfRangeException.ThrowIfZero(messages.Count);
        budget = Math.Max(budget, MinimumBudget);
        List<string> fences = [.. messages.Select(m => m.Fenced)];
        if (fences.Sum(AiTokenEstimator.Estimate) <= budget)
        {
            string id = messages.Count == 1 ? messages[0].Code : messages[0].Code + "-" + messages[^1].Code;
            return [new AiInputPart(id, string.Concat(fences))];
        }

        var parts = new List<AiInputPart>();
        for (int i = 0; i < messages.Count; i++)
        {
            if (AiTokenEstimator.Estimate(fences[i]) <= budget)
            {
                parts.Add(new AiInputPart(messages[i].Code, fences[i]));
                continue;
            }

            List<string> chunks = Chunks(messages[i], budget);
            for (int k = 0; k < chunks.Count; k++)
            {
                string code = messages[i].Code + "#" + (k + 1).ToString(CultureInfo.InvariantCulture);
                parts.Add(new AiInputPart(code, AiDataFence.Wrap(messages[i].Tag, code, Join(messages[i].Header, chunks[k]))));
            }
        }

        return parts;
    }

    /// <summary>
    /// 只保留放得下的最近的郵件（建議回覆只需要最近的往來）：從最新的郵件往前加入，放不下的較舊郵件不送出；
    /// 最新的一封本身就放不下時只送出它的開頭。傳回送出的郵件（依時間順序）與沒有送出或只送出一部分的郵件。
    /// </summary>
    public static (IReadOnlyList<AiInputMessage> Kept, IReadOnlyList<MessageId> Omitted) KeepLatest(IReadOnlyList<AiInputMessage> messages, long budget)
    {
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentOutOfRangeException.ThrowIfZero(messages.Count);
        budget = Math.Max(budget, MinimumBudget);
        var kept = new List<AiInputMessage>();
        long used = 0;
        for (int i = messages.Count - 1; i >= 0; i--)
        {
            long cost = AiTokenEstimator.Estimate(messages[i].Fenced);
            if (used + cost > budget)
            {
                break;
            }

            kept.Insert(0, messages[i]);
            used += cost;
        }

        // 沒有送出的較舊郵件；一封都放不下時是全部（最新的一封只送出開頭，也列在其中）
        List<MessageId> omitted = [.. messages.Take(messages.Count - kept.Count).Select(m => m.Message)];
        if (kept.Count == 0)
        {
            AiInputMessage latest = messages[^1];
            kept.Add(latest with { Body = Prefix(latest.Body, budget - AiTokenEstimator.Estimate((latest with { Body = string.Empty }).Fenced) - 2) });
        }

        return (kept, omitted);
    }

    /// <summary>把郵件的內文依段落切成多塊，每塊加上標頭與圍欄之後不超過預算。</summary>
    private static List<string> Chunks(AiInputMessage message, long budget)
    {
        long available = Math.Max(budget - AiTokenEstimator.Estimate(AiDataFence.Wrap(message.Tag, message.Code + "#99", Join(message.Header, string.Empty))) - 2, MinimumBudget / 5);
        var chunks = new List<string>();
        var current = new StringBuilder();
        foreach (string paragraph in Paragraphs(message.Body))
        {
            foreach (string piece in Pieces(paragraph, available))
            {
                string candidate = current.Length == 0 ? piece : current + "\n\n" + piece;
                if (current.Length > 0 && AiTokenEstimator.Estimate(candidate) > available)
                {
                    chunks.Add(current.ToString());
                    current.Clear().Append(piece);
                }
                else
                {
                    current.Clear().Append(candidate);
                }
            }
        }

        if (current.Length > 0)
        {
            chunks.Add(current.ToString());
        }

        return chunks;
    }

    /// <summary>以空行分開的段落（去掉前後的空行）。</summary>
    private static IEnumerable<string> Paragraphs(string text) =>
        text.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(p => p.Length > 0);

    /// <summary>一個段落本身超過預算時依長度切開，每塊不超過預算。</summary>
    private static IEnumerable<string> Pieces(string paragraph, long available)
    {
        string rest = paragraph;
        while (AiTokenEstimator.Estimate(rest) > available)
        {
            string piece = Prefix(rest, available);
            yield return piece;
            rest = rest[piece.Length..].TrimStart();
        }

        if (rest.Length > 0)
        {
            yield return rest;
        }
    }

    /// <summary>估計不超過 <paramref name="available"/> 的最長開頭（至少一個字元，不切開代理字組）。</summary>
    private static string Prefix(string text, long available)
    {
        int low = 1;
        int high = text.Length;
        while (low < high)
        {
            int middle = (low + high + 1) / 2;
            if (AiTokenEstimator.Estimate(text[..middle]) <= available)
            {
                low = middle;
            }
            else
            {
                high = middle - 1;
            }
        }

        if (low < text.Length && char.IsHighSurrogate(text[low - 1]))
        {
            low = low > 1 ? low - 1 : low + 1;
        }

        return text[..Math.Min(low, text.Length)];
    }

    private static string Join(string header, string body) => header.Length == 0 ? body : body.Length == 0 ? header : header + "\n\n" + body;
}
