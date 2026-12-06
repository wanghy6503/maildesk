using MailDesk.Core.Search;
using static MailDesk.Core.Tests.Search.SearchTreeText;

namespace MailDesk.Core.Tests.Search;

/// <summary>條件 token 的列舉與移除：搜尋欄把條件顯示為 token，移除 token 是從語法樹去掉那個節點後重新搜尋。</summary>
public sealed class SearchConditionTests
{
    [Fact]
    public void Every_non_text_term_is_a_condition_and_a_negated_one_is_removed_with_its_negation()
    {
        SearchNode query = SearchQueryParser.Parse("from:alice hello -in:trash (is:unread OR larger:1m) after:today account:me@example.com has:attachment subject:報價").Query!;

        IReadOnlyList<SearchConditionToken> tokens = query.Conditions();

        Assert.Equal(
            ["from:alice", "in:trash", "is:unread", "larger:1m", "after:today", "account:me@example.com", "has:attachment", "subject:報價"],
            tokens.Select(t => t.Term.ToQueryText()));
        Assert.Equal([false, true, false, false, false, false, false, false], tokens.Select(t => t.IsNegated));
        Assert.IsType<SearchNot>(tokens[1].Node);
        Assert.Same(tokens[0].Term, tokens[0].Node);
    }

    [Fact]
    public void Text_terms_are_not_conditions_even_when_negated() =>
        Assert.Empty(SearchQueryParser.Parse("hello -world \"a phrase\"").Query!.Conditions());

    [Theory]
    [InlineData("from:alice hello -in:trash is:unread", 1, "from:alice hello is:unread")]
    [InlineData("from:alice hello -in:trash is:unread", 0, "hello -in:trash is:unread")]
    [InlineData("(from:a OR from:b) hello", 0, "from:b hello")]
    [InlineData("(from:a OR from:b OR from:c) hello", 1, "(from:a OR from:c) hello")]
    [InlineData("-(from:a hello)", 0, "-hello")]
    [InlineData("-(from:a OR to:b)", 1, "-from:a")]
    [InlineData("a (b OR is:unread) c", 0, "a b c")]
    [InlineData("-from:a", 0, "")]
    [InlineData("is:unread", 0, "")]
    public void Removing_a_token_drops_its_node_and_collapses_the_tree(string query, int token, string expected)
    {
        SearchNode tree = SearchQueryParser.Parse(query).Query!;
        string before = tree.ToQueryText();

        SearchNode? removed = tree.Remove(tree.Conditions()[token].Node);

        Assert.Equal(expected, removed?.ToQueryText() ?? string.Empty);
        Assert.Equal(before, tree.ToQueryText());
        if (removed is not null)
        {
            Assert.Equal(removed, SearchQueryParser.Parse(removed.ToQueryText()).Query);
        }
    }

    [Fact]
    public void Removal_targets_the_node_instance_not_an_equal_value()
    {
        SearchNode tree = SearchQueryParser.Parse("from:a hello from:a").Query!;
        IReadOnlyList<SearchConditionToken> tokens = tree.Conditions();
        Assert.Equal(tokens[0].Node, tokens[1].Node);

        SearchNode removed = tree.Remove(tokens[1].Node)!;

        Assert.Equal("and(from=a, text=hello)", Show(removed));
        Assert.Same(tokens[0].Node, ((SearchAnd)removed).Operands[0]);
    }

    [Fact]
    public void Removing_a_node_from_another_tree_is_an_error()
    {
        SearchNode tree = SearchQueryParser.Parse("from:a hello").Query!;
        SearchNode other = SearchQueryParser.Parse("from:a").Query!;

        Assert.Throws<ArgumentException>(() => tree.Remove(other));
    }
}
