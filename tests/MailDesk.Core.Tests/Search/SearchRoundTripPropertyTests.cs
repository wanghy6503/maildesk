using System.Text;
using MailDesk.Core.Search;
using static MailDesk.Core.Tests.Search.SearchTreeText;

namespace MailDesk.Core.Tests.Search;

/// <summary>
/// 語法樹與查詢文字的往返：任何語法樹轉回的正規文字再解析得到同一棵樹而且不需要修正；
/// 任何查詢文字（包括有錯誤的）解析後轉回的正規文字，再解析也得到同一棵樹。以固定的種子產生，失敗時可以重現。
/// </summary>
public sealed class SearchRoundTripPropertyTests
{
    private const int Cases = 3_000;

    private static readonly string[] Values =
    [
        "a", "hello", "報價單", "會", "Q3報價", "invoice-2026", "e-mail", "-", "a\"b", "\"quoted\"", "a b", " padded ", "(x)", "x)",
        "AND", "OR", "NOT", "and", "foo:bar", "https://example.com/q3", "10:30", "C:\\temp\\", "\\", "\\\"", "ｆｕｌｌ", "-x", "--",
        "from:", "a\tb", "unread", "attachment", "2026-01-02", "3d", "10k", "inbox", "Projects/Alpha 2026", "me@example.com",
    ];

    private static readonly SearchField[] Fields = Enum.GetValues<SearchField>();

    [Fact]
    public void A_tree_written_as_canonical_text_parses_back_to_the_same_tree_without_corrections()
    {
        var random = new Random(20261206);
        for (int i = 0; i < Cases; i++)
        {
            SearchNode tree = Tree(random, depth: 0);
            string text = tree.ToQueryText();

            SearchParseResult parsed = SearchQueryParser.Parse(text);

            Assert.True(tree.Equals(parsed.Query), $"case {i}: {Show(tree)} was written as «{text}» and parsed as {Show(parsed.Query)}");
            Assert.True(parsed.Corrections.Count == 0, $"case {i}: «{text}» needed corrections: {string.Join(", ", parsed.Corrections)}");
        }
    }

    [Fact]
    public void Any_query_text_parses_to_a_tree_whose_canonical_text_parses_to_the_same_tree()
    {
        string[] fragments =
        [
            "a", "b", "報價", " ", " ", "  ", "OR", "AND", "NOT", "-", "(", ")", "\"", "\\", "from:", "in:", "foo:", ":", "//",
            "is:", "unread", "x@example.com", "\u3000", "label:", "subject:(", "OR(", "-(", "\\\"", "10:30", "e-mail", "\t",
        ];
        var random = new Random(1206);
        for (int i = 0; i < Cases; i++)
        {
            var builder = new StringBuilder();
            int count = random.Next(1, 14);
            for (int j = 0; j < count; j++)
            {
                builder.Append(fragments[random.Next(fragments.Length)]);
            }

            string query = builder.ToString();
            SearchParseResult first = SearchQueryParser.Parse(query);
            SearchParseResult second = SearchQueryParser.Parse(first.Text);

            Assert.True(Equals(first.Query, second.Query), $"case {i}: «{query}» → {Show(first.Query)} → «{first.Text}» → {Show(second.Query)}");
            Assert.True(second.Corrections.Count == 0, $"case {i}: «{first.Text}» needed corrections: {string.Join(", ", second.Corrections)}");
            Assert.Equal(first.Text, second.Text);
        }
    }

    [Fact]
    public void Removing_any_condition_leaves_a_tree_that_round_trips()
    {
        var random = new Random(612);
        for (int i = 0; i < Cases / 3; i++)
        {
            SearchNode tree = Tree(random, depth: 0);
            foreach (SearchConditionToken token in tree.Conditions())
            {
                SearchNode? removed = tree.Remove(token.Node);
                if (removed is null)
                {
                    continue;
                }

                SearchParseResult parsed = SearchQueryParser.Parse(removed.ToQueryText());
                Assert.True(removed.Equals(parsed.Query), $"case {i}: removing {token.Term} from {Show(tree)} gave {Show(removed)}, parsed as {Show(parsed.Query)}");
                Assert.DoesNotContain(removed.Conditions(), t => ReferenceEquals(t.Node, token.Node));
            }
        }
    }

    /// <summary>隨機的語法樹：AND 與 OR 一律經由 Combine 建立，所以是攤平的；值不能不加引號寫回時是片語。</summary>
    private static SearchNode Tree(Random random, int depth)
    {
        int choice = depth >= 4 ? 0 : random.Next(10);
        if (choice < 5)
        {
            return Term(random);
        }

        if (choice < 7)
        {
            return new SearchNot(Tree(random, depth + 1));
        }

        List<SearchNode> operands = [.. Enumerable.Range(0, random.Next(2, 5)).Select(_ => Tree(random, depth + 1))];
        return (choice < 9 ? SearchAnd.Combine(operands) : SearchOr.Combine(operands))!;
    }

    private static SearchTerm Term(Random random)
    {
        SearchField field = Fields[random.Next(Fields.Length)];
        string value = Values[random.Next(Values.Length)];
        if (string.IsNullOrWhiteSpace(value))
        {
            value = "x";
        }

        bool phrase = random.Next(3) == 0;
        try
        {
            return new SearchTerm(field, value, phrase);
        }
        catch (ArgumentException)
        {
            return new SearchTerm(field, value, isPhrase: true);
        }
    }
}
