using System.Globalization;
using System.Text;

namespace MailDesk.Core.Ai.Compose;

/// <summary>差異比較中一段文字的種類。</summary>
public enum TextDiffKind
{
    /// <summary>兩邊相同。</summary>
    Unchanged,

    /// <summary>只在原文中：採用之後被刪除。</summary>
    Deleted,

    /// <summary>只在建議中：採用之後被加入。</summary>
    Inserted,
}

/// <summary>差異比較的一段文字。</summary>
/// <param name="Kind">種類。</param>
/// <param name="Text">文字（不是空字串）。</param>
public sealed record TextDiffSegment(TextDiffKind Kind, string Text);

/// <summary>
/// 原文與建議的差異比較：英文等以空白分詞的文字以詞為單位，中日韓文字以字為單位，空白、換行與標點各自是一個單位。
/// 結果依原文與建議的順序排列，同一處的修改先列刪除再列加入；把兩段修改隔開的只有空白時，空白併入修改，讓「整句換掉」不會被切成許多小段。
/// </summary>
/// <remarks>
/// 以最長共同子序列對齊兩邊的單位（先去掉相同的開頭與結尾）。中間不同的部分太大（兩邊單位數的乘積超過 <see cref="MaxCells"/>）時，
/// 不再逐單位對齊，整段列為刪除與加入：結果仍然正確，只是比較粗。
/// </remarks>
public static class AiTextDiff
{
    /// <summary>逐單位對齊時，兩邊單位數的乘積上限。</summary>
    public const int MaxCells = 4_000_000;

    /// <summary>比較原文與建議。兩邊都是空字串時是空的清單。</summary>
    public static IReadOnlyList<TextDiffSegment> Compare(string original, string suggestion)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(suggestion);
        List<string> before = Tokenize(original);
        List<string> after = Tokenize(suggestion);

        int prefix = 0;
        while (prefix < before.Count && prefix < after.Count && before[prefix] == after[prefix])
        {
            prefix++;
        }

        int suffix = 0;
        while (suffix < before.Count - prefix && suffix < after.Count - prefix && before[^(suffix + 1)] == after[^(suffix + 1)])
        {
            suffix++;
        }

        var operations = new List<(TextDiffKind Kind, string Token)>();
        operations.AddRange(before.Take(prefix).Select(token => (TextDiffKind.Unchanged, token)));
        Align(before.GetRange(prefix, before.Count - prefix - suffix), after.GetRange(prefix, after.Count - prefix - suffix), operations);
        operations.AddRange(before.Skip(before.Count - suffix).Select(token => (TextDiffKind.Unchanged, token)));
        return Segments(operations);
    }

    /// <summary>
    /// 把文字切成比較的單位：中日韓的字（含全形標點）各自一個；其他文字與數字連續的部分是一個詞（詞中間的撇號屬於詞）；
    /// 換行各自一個；其他空白連續的部分是一個；其餘的符號各自一個。
    /// </summary>
    public static List<string> Tokenize(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var tokens = new List<string>();
        var word = new StringBuilder();
        var space = new StringBuilder();
        Rune? pendingApostrophe = null;

        void FlushWord()
        {
            if (word.Length > 0)
            {
                tokens.Add(word.ToString());
                word.Clear();
            }

            if (pendingApostrophe is { } apostrophe)
            {
                tokens.Add(apostrophe.ToString());
                pendingApostrophe = null;
            }
        }

        void FlushSpace()
        {
            if (space.Length > 0)
            {
                tokens.Add(space.ToString());
                space.Clear();
            }
        }

        foreach (Rune rune in text.EnumerateRunes())
        {
            if (IsCjk(rune))
            {
                FlushWord();
                FlushSpace();
                tokens.Add(rune.ToString());
            }
            else if (Rune.IsLetterOrDigit(rune) || Rune.GetUnicodeCategory(rune) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark)
            {
                FlushSpace();
                if (pendingApostrophe is { } apostrophe && word.Length > 0)
                {
                    word.Append(apostrophe);
                    pendingApostrophe = null;
                }

                word.Append(rune);
            }
            else if (rune.Value is '\'' or 0x2019 && word.Length > 0 && pendingApostrophe is null)
            {
                // 詞中間的撇號（don't、it’s）屬於詞；後面不是文字時再當成符號
                pendingApostrophe = rune;
            }
            else if (rune.Value == '\n')
            {
                FlushWord();
                FlushSpace();
                tokens.Add("\n");
            }
            else if (Rune.IsWhiteSpace(rune))
            {
                FlushWord();
                space.Append(rune);
            }
            else
            {
                FlushWord();
                FlushSpace();
                tokens.Add(rune.ToString());
            }
        }

        FlushWord();
        FlushSpace();
        return tokens;
    }

    /// <summary>中日韓的文字與標點：注音、假名、韓文、中日韓統一表意文字（含擴充與相容）、中日韓的標點與全形字。</summary>
    private static bool IsCjk(Rune rune) => rune.Value switch
    {
        >= 0x1100 and <= 0x11FF => true,
        >= 0x2E80 and <= 0x2FDF => true,
        >= 0x3000 and <= 0x303F => true,
        >= 0x3040 and <= 0x31FF => true,
        >= 0x3400 and <= 0x4DBF => true,
        >= 0x4E00 and <= 0x9FFF => true,
        >= 0xA960 and <= 0xA97F => true,
        >= 0xAC00 and <= 0xD7AF => true,
        >= 0xF900 and <= 0xFAFF => true,
        >= 0xFE30 and <= 0xFE4F => true,
        >= 0xFF00 and <= 0xFFEF => true,
        >= 0x20000 and <= 0x3FFFF => true,
        _ => false,
    };

    /// <summary>以最長共同子序列對齊中間不同的部分；太大時整段列為刪除與加入。</summary>
    private static void Align(List<string> before, List<string> after, List<(TextDiffKind Kind, string Token)> operations)
    {
        int n = before.Count;
        int m = after.Count;
        if (n == 0 || m == 0 || (long)n * m > MaxCells)
        {
            operations.AddRange(before.Select(token => (TextDiffKind.Deleted, token)));
            operations.AddRange(after.Select(token => (TextDiffKind.Inserted, token)));
            return;
        }

        // 兩邊各自的單位轉成整數，比較時不必再比字串
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int[] a = [.. before.Select(Id)];
        int[] b = [.. after.Select(Id)];

        // lengths[i, j]：a 從 i 開始與 b 從 j 開始的最長共同子序列長度；長度不超過較短的一邊（不超過 2,000），以 ushort 保存
        int width = m + 1;
        ushort[] lengths = new ushort[(n + 1) * width];
        for (int i = n - 1; i >= 0; i--)
        {
            for (int j = m - 1; j >= 0; j--)
            {
                lengths[(i * width) + j] = a[i] == b[j]
                    ? (ushort)(lengths[((i + 1) * width) + j + 1] + 1)
                    : Math.Max(lengths[((i + 1) * width) + j], lengths[(i * width) + j + 1]);
            }
        }

        int x = 0;
        int y = 0;
        while (x < n && y < m)
        {
            if (a[x] == b[y])
            {
                operations.Add((TextDiffKind.Unchanged, before[x]));
                x++;
                y++;
            }
            else if (lengths[((x + 1) * width) + y] >= lengths[(x * width) + y + 1])
            {
                operations.Add((TextDiffKind.Deleted, before[x++]));
            }
            else
            {
                operations.Add((TextDiffKind.Inserted, after[y++]));
            }
        }

        operations.AddRange(before.Skip(x).Select(token => (TextDiffKind.Deleted, token)));
        operations.AddRange(after.Skip(y).Select(token => (TextDiffKind.Inserted, token)));

        int Id(string token)
        {
            if (!ids.TryGetValue(token, out int id))
            {
                id = ids.Count;
                ids[token] = id;
            }

            return id;
        }
    }

    /// <summary>把單位的操作合併成段落：同一處的修改先刪除後加入；夾在兩段修改之間、只有空白的相同部分併入修改。</summary>
    private static List<TextDiffSegment> Segments(List<(TextDiffKind Kind, string Token)> operations)
    {
        var segments = new List<TextDiffSegment>();
        var deleted = new StringBuilder();
        var inserted = new StringBuilder();
        var unchanged = new StringBuilder();
        int index = 0;
        while (index < operations.Count)
        {
            (TextDiffKind kind, string token) = operations[index];
            if (kind == TextDiffKind.Deleted)
            {
                deleted.Append(token);
                index++;
                continue;
            }

            if (kind == TextDiffKind.Inserted)
            {
                inserted.Append(token);
                index++;
                continue;
            }

            int end = index;
            while (end < operations.Count && operations[end].Kind == TextDiffKind.Unchanged)
            {
                end++;
            }

            string run = string.Concat(operations.Skip(index).Take(end - index).Select(operation => operation.Token));
            bool betweenChanges = (deleted.Length > 0 || inserted.Length > 0) && end < operations.Count;
            if (betweenChanges && string.IsNullOrWhiteSpace(run) && !run.Contains('\n', StringComparison.Ordinal))
            {
                deleted.Append(run);
                inserted.Append(run);
            }
            else
            {
                Flush();
                unchanged.Append(run);
                segments.Add(new TextDiffSegment(TextDiffKind.Unchanged, unchanged.ToString()));
                unchanged.Clear();
            }

            index = end;
        }

        Flush();
        return segments;

        void Flush()
        {
            if (deleted.Length > 0)
            {
                segments.Add(new TextDiffSegment(TextDiffKind.Deleted, deleted.ToString()));
                deleted.Clear();
            }

            if (inserted.Length > 0)
            {
                segments.Add(new TextDiffSegment(TextDiffKind.Inserted, inserted.ToString()));
                inserted.Clear();
            }
        }
    }
}
