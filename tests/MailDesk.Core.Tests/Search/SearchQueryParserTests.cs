using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using static MailDesk.Core.Tests.Search.SearchTreeText;

namespace MailDesk.Core.Tests.Search;

public sealed class SearchQueryParserTests
{
    [Theory]
    [InlineData("報價單", "text=報價單")]
    [InlineData("\"季度 報告\"", "text=\"季度 報告\"")]
    [InlineData("\"say \\\"hi\\\"\"", "text=\"say \"hi\"\"")]
    [InlineData("\"C:\\\\temp\\\\a\"", "text=\"C:\\temp\\a\"")]
    [InlineData("\"C:\\temp\"", "text=\"C:\\temp\"")]
    [InlineData("from:alice@example.com", "from=alice@example.com")]
    [InlineData("from:\"王 小明\"", "from=\"王 小明\"")]
    [InlineData("FROM:alice", "from=alice")]
    [InlineData("to:bob", "to=bob")]
    [InlineData("cc:carol@example.org", "cc=carol@example.org")]
    [InlineData("subject:報價", "subject=報價")]
    [InlineData("body:invoice", "body=invoice")]
    [InlineData("filename:report.pdf", "filename=report.pdf")]
    [InlineData("in:inbox", "in=inbox")]
    [InlineData("label:Work", "in=Work")]
    [InlineData("in:\"Projects/Alpha 2026\"", "in=\"Projects/Alpha 2026\"")]
    [InlineData("is:unread", "is=unread")]
    [InlineData("is:read", "is=read")]
    [InlineData("is:starred", "is=starred")]
    [InlineData("is:unstarred", "is=unstarred")]
    [InlineData("is:draft", "is=draft")]
    [InlineData("IS:UNREAD", "is=unread")]
    [InlineData("has:attachment", "has=attachment")]
    [InlineData("has:attachments", "has=attachment")]
    [InlineData("after:2026-01-02", "after=2026-01-02")]
    [InlineData("since:2026/01/02", "after=2026/01/02")]
    [InlineData("before:today", "before=today")]
    [InlineData("newer_than:3d", "newer_than=3d")]
    [InlineData("older_than:2w", "older_than=2w")]
    [InlineData("larger:10k", "larger=10k")]
    [InlineData("smaller:2M", "smaller=2M")]
    [InlineData("account:me@example.com", "account=me@example.com")]
    [InlineData("subject:re:hello", "subject=re:hello")]
    [InlineData("subject://intranet", "subject=//intranet")]
    [InlineData("from:-x", "from=-x")]
    [InlineData("from:AND", "from=AND")]
    public void Every_term_is_parsed_into_its_field_and_value(string query, string expected)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Equal(expected, Show(result.Query));
        Assert.Empty(result.Corrections);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("a b", "and(text=a, text=b)")]
    [InlineData("a AND b", "and(text=a, text=b)")]
    [InlineData("a OR b", "or(text=a, text=b)")]
    [InlineData("a b OR c", "or(and(text=a, text=b), text=c)")]
    [InlineData("a OR b c", "or(text=a, and(text=b, text=c))")]
    [InlineData("a OR b OR c", "or(text=a, text=b, text=c)")]
    [InlineData("a AND b AND c", "and(text=a, text=b, text=c)")]
    [InlineData("(a OR b) c", "and(or(text=a, text=b), text=c)")]
    [InlineData("a (b c)", "and(text=a, text=b, text=c)")]
    [InlineData("((a OR (b OR c)))", "or(text=a, text=b, text=c)")]
    [InlineData("a OR(b c)", "or(text=a, and(text=b, text=c))")]
    // 把 NOT 當成二元運算、優先序又錯誤時，這兩個查詢會被解析成 is:unread (NOT hello AND in:inbox)
    [InlineData("is:unread NOT hello in:inbox", "and(is=unread, not(text=hello), in=inbox)")]
    [InlineData("is:unread NOT hello AND in:inbox", "and(is=unread, not(text=hello), in=inbox)")]
    [InlineData("a NOT b OR c", "or(and(text=a, not(text=b)), text=c)")]
    [InlineData("NOT a OR b", "or(not(text=a), text=b)")]
    [InlineData("NOT (a b)", "not(and(text=a, text=b))")]
    [InlineData("NOT(a OR b)", "not(or(text=a, text=b))")]
    // 只有全大寫的 AND、OR、NOT 是運算子
    [InlineData("and or not", "and(text=and, text=or, text=not)")]
    [InlineData("a Or b", "and(text=a, text=Or, text=b)")]
    [InlineData("NOTE ORDER ANDROID", "and(text=NOTE, text=ORDER, text=ANDROID)")]
    public void Operators_follow_parentheses_negation_and_or_precedence(string query, string expected)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Equal(expected, Show(result.Query));
        Assert.Empty(result.Corrections);
    }

    [Theory]
    [InlineData("-a", "not(text=a)")]
    [InlineData("-\"a b\"", "not(text=\"a b\")")]
    [InlineData("-(a OR b)", "not(or(text=a, text=b))")]
    [InlineData("-from:x", "not(from=x)")]
    [InlineData("hello -in:trash", "and(text=hello, not(in=trash))")]
    [InlineData("--a", "not(not(text=a))")]
    [InlineData("-NOT", "not(text=\"NOT\")")]
    [InlineData("-OR a", "and(not(text=\"OR\"), text=a)")]
    // 單獨的減號與字中的減號都是文字
    [InlineData("a - b", "and(text=a, text=-, text=b)")]
    [InlineData("a -", "and(text=a, text=-)")]
    [InlineData("(a -)", "and(text=a, text=-)")]
    [InlineData("e-mail", "text=e-mail")]
    [InlineData("PO-2026", "text=PO-2026")]
    public void A_leading_minus_negates_the_next_term_or_group(string query, string expected)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Equal(expected, Show(result.Query));
        Assert.Empty(result.Corrections);
    }

    [Theory]
    [InlineData("from:(alice OR bob)", "or(from=alice, from=bob)")]
    [InlineData("subject:(報價 -草稿)", "and(subject=報價, not(subject=草稿))")]
    [InlineData("subject:(報價 NOT 草稿)", "and(subject=報價, not(subject=草稿))")]
    [InlineData("to:(a (b OR c))", "and(to=a, or(to=b, to=c))")]
    [InlineData("-from:(a b)", "not(and(from=a, from=b))")]
    [InlineData("from:(\"John Smith\" OR bob)", "or(from=\"John Smith\", from=bob)")]
    [InlineData("in:(inbox OR sent) hello", "and(or(in=inbox, in=sent), text=hello)")]
    [InlineData("is:(unread OR starred)", "or(is=unread, is=starred)")]
    // 群組中明寫的其他欄位以它自己的欄位為準
    [InlineData("from:(alice to:bob)", "and(from=alice, to=bob)")]
    [InlineData("from:(alice) bob", "and(from=alice, text=bob)")]
    public void A_field_group_distributes_the_field_over_its_terms(string query, string expected)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Equal(expected, Show(result.Query));
        Assert.Empty(result.Corrections);
    }

    [Theory]
    [InlineData("https://example.com/a", "text=https://example.com/a")]
    [InlineData("10:30", "text=10:30")]
    [InlineData("a:", "text=\"a:\"")]
    public void Urls_and_times_are_text_without_corrections(string query, string expected)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Equal(expected, Show(result.Query));
        if (query == "a:")
        {
            // 「名稱:」的形式是欄位，未知的名稱整個當作文字
            Assert.Equal(SearchCorrectionKind.UnknownField, Assert.Single(result.Corrections).Kind);
        }
        else
        {
            Assert.Empty(result.Corrections);
        }
    }

    [Theory]
    [InlineData("\"unclosed phrase", "text=\"unclosed phrase\"", SearchCorrectionKind.UnclosedQuote, 0, "\"")]
    [InlineData("a \"b c", "and(text=a, text=\"b c\")", SearchCorrectionKind.UnclosedQuote, 2, "\"")]
    [InlineData("from:\"王", "from=\"王\"", SearchCorrectionKind.UnclosedQuote, 5, "\"")]
    [InlineData("a ) b", "and(text=a, text=b)", SearchCorrectionKind.UnmatchedClosingParenthesis, 2, ")")]
    [InlineData("(a OR b", "or(text=a, text=b)", SearchCorrectionKind.UnclosedParenthesis, 0, "(")]
    [InlineData("x (a", "and(text=x, text=a)", SearchCorrectionKind.UnclosedParenthesis, 2, "(")]
    [InlineData("foo:bar", "text=\"foo:bar\"", SearchCorrectionKind.UnknownField, 0, "foo")]
    [InlineData("x foo:\"a b\"", "and(text=x, text=\"foo:a b\")", SearchCorrectionKind.UnknownField, 2, "foo")]
    [InlineData("from:", "(empty)", SearchCorrectionKind.MissingValue, 0, "from:")]
    [InlineData("from: alice", "text=alice", SearchCorrectionKind.MissingValue, 0, "from:")]
    [InlineData("a from:\"\"", "text=a", SearchCorrectionKind.MissingValue, 2, "from:\"\"")]
    [InlineData("a \"\" b", "and(text=a, text=b)", SearchCorrectionKind.EmptyPhrase, 2, "\"\"")]
    [InlineData("a () b", "and(text=a, text=b)", SearchCorrectionKind.EmptyGroup, 2, "()")]
    [InlineData("a OR", "text=a", SearchCorrectionKind.DanglingOperator, 2, "OR")]
    [InlineData("OR a", "text=a", SearchCorrectionKind.DanglingOperator, 0, "OR")]
    [InlineData("a AND", "text=a", SearchCorrectionKind.DanglingOperator, 2, "AND")]
    [InlineData("AND a", "text=a", SearchCorrectionKind.DanglingOperator, 0, "AND")]
    [InlineData("a NOT", "text=a", SearchCorrectionKind.DanglingOperator, 2, "NOT")]
    [InlineData("a OR OR b", "or(text=a, text=b)", SearchCorrectionKind.DanglingOperator, 5, "OR")]
    [InlineData("(a OR) b", "and(text=a, text=b)", SearchCorrectionKind.DanglingOperator, 3, "OR")]
    public void Recoverable_errors_are_corrected_and_reported(string query, string expected, SearchCorrectionKind kind, int position, string text)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Equal(expected, Show(result.Query));
        SearchCorrection correction = Assert.Single(result.Corrections);
        Assert.Equal(kind, correction.Kind);
        Assert.Equal(position, correction.Position);
        Assert.Equal(text, correction.Text);
        Assert.Equal(text.Length, correction.Length);
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Several_corrections_are_reported_in_order_of_position()
    {
        SearchParseResult result = SearchQueryParser.Parse("foo:x ) (a OR \"b");

        Assert.Equal("and(text=\"foo:x\", or(text=a, text=\"b\"))", Show(result.Query));
        Assert.Equal(
            [SearchCorrectionKind.UnknownField, SearchCorrectionKind.UnmatchedClosingParenthesis, SearchCorrectionKind.UnclosedParenthesis, SearchCorrectionKind.UnclosedQuote],
            result.Corrections.Select(c => c.Kind));
        Assert.Equal([0, 6, 8, 14], result.Corrections.Select(c => c.Position));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("()")]
    [InlineData("\"\"")]
    public void A_query_without_terms_has_no_tree(string query)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Null(result.Query);
        Assert.Equal(string.Empty, result.Text);
        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("after:2026-02-30", SearchErrorReason.InvalidDate)]
    [InlineData("before:2026-13-01", SearchErrorReason.InvalidDate)]
    [InlineData("after:tomorrow", SearchErrorReason.InvalidDate)]
    [InlineData("after:2026-01/05", SearchErrorReason.InvalidDate)]
    [InlineData("before:26-01-05", SearchErrorReason.InvalidDate)]
    [InlineData("after:2026-001-05", SearchErrorReason.InvalidDate)]
    [InlineData("newer_than:3x", SearchErrorReason.InvalidRelativeTime)]
    [InlineData("older_than:-3d", SearchErrorReason.InvalidRelativeTime)]
    [InlineData("newer_than:d", SearchErrorReason.InvalidRelativeTime)]
    [InlineData("newer_than:1.5d", SearchErrorReason.InvalidRelativeTime)]
    [InlineData("larger:10g", SearchErrorReason.InvalidSize)]
    [InlineData("smaller:1.5m", SearchErrorReason.InvalidSize)]
    [InlineData("larger:k", SearchErrorReason.InvalidSize)]
    [InlineData("larger:99999999999999999999", SearchErrorReason.InvalidSize)]
    [InlineData("larger:9007199254740993m", SearchErrorReason.InvalidSize)]
    [InlineData("is:important", SearchErrorReason.UnsupportedValue)]
    [InlineData("has:pdf", SearchErrorReason.UnsupportedValue)]
    public void Invalid_values_make_the_term_invalid_with_a_reason(string query, SearchErrorReason reason)
    {
        SearchParseResult result = SearchQueryParser.Parse("hello " + query);

        Assert.False(result.IsValid);
        SearchTermError error = Assert.Single(result.Errors);
        Assert.Equal(reason, error.Reason);
        Assert.Equal(6, error.Position);
        Assert.Equal(query.Length, error.Length);

        // 無效的查詢仍有完整的語法樹，介面可以標出是哪一個詞項
        SearchAnd and = Assert.IsType<SearchAnd>(result.Query);
        Assert.Same(and.Operands[1], error.Term);
    }

    [Theory]
    [InlineData("after:2026-1-5")]
    [InlineData("before:2026/12/31")]
    [InlineData("after:TODAY")]
    [InlineData("before:yesterday")]
    [InlineData("newer_than:0d")]
    [InlineData("older_than:12M")]
    [InlineData("newer_than:1Y")]
    [InlineData("larger:0")]
    [InlineData("larger:1024")]
    [InlineData("smaller:5K")]
    [InlineData("after:\" 2026-01-05 \"")]
    public void Valid_structured_values_are_accepted(string query) =>
        Assert.True(SearchQueryParser.Parse(query).IsValid);

    [Fact]
    public void Every_invalid_term_in_a_field_group_is_reported_with_its_own_position()
    {
        SearchParseResult result = SearchQueryParser.Parse("after:(2026-01-01 OR 2026-02-30) larger:big");

        Assert.Equal(2, result.Errors.Count);
        Assert.Equal(SearchErrorReason.InvalidDate, result.Errors[0].Reason);
        Assert.Equal("2026-02-30", result.Errors[0].Term.Value);
        Assert.Equal(21, result.Errors[0].Position);
        Assert.Equal(10, result.Errors[0].Length);
        Assert.Equal(SearchErrorReason.InvalidSize, result.Errors[1].Reason);
    }

    [Fact]
    public void Locations_are_checked_only_when_a_resolver_is_given()
    {
        var catalog = new SearchLocationCatalog(
            [new SearchLocation(new FolderId(1), new AccountId(1), SearchLocationKind.Folder, SearchLocationRole.Inbox, "INBOX", "Inbox")],
            [new KeyValuePair<string, SearchLocationRole>("收件匣", SearchLocationRole.Inbox)]);

        Assert.True(SearchQueryParser.Parse("in:nowhere").IsValid);
        Assert.True(SearchQueryParser.Parse("in:inbox in:收件匣", catalog).IsValid);
        SearchTermError error = Assert.Single(SearchQueryParser.Parse("in:inbox label:nowhere", catalog).Errors);
        Assert.Equal(SearchErrorReason.UnknownLocation, error.Reason);
        Assert.Equal("nowhere", error.Term.Value);
        Assert.Equal(9, error.Position);
    }

    [Theory]
    [InlineData("from:alice hello -in:trash is:unread", "from:alice hello -in:trash is:unread")]
    [InlineData("label:Work since:2026/01/02 has:attachments IS:Read", "in:Work after:2026/01/02 has:attachment is:read")]
    [InlineData("from:(alice OR bob)", "from:alice OR from:bob")]
    [InlineData("NOT a AND b", "-a b")]
    [InlineData("(a OR b) (c OR d)", "(a OR b) (c OR d)")]
    [InlineData("a b OR c d", "a b OR c d")]
    [InlineData("-(a b)", "-(a b)")]
    [InlineData("-(a OR b)", "-(a OR b)")]
    [InlineData("\"季度 報告\" \"say \\\"hi\\\"\"", "\"季度 報告\" \"say \\\"hi\\\"\"")]
    [InlineData("\"C:\\temp\"", "\"C:\\\\temp\"")]
    [InlineData("foo:bar", "\"foo:bar\"")]
    [InlineData("-OR", "-\"OR\"")]
    [InlineData("a - b", "a - b")]
    [InlineData("in:\"My Folder\"", "in:\"My Folder\"")]
    public void The_canonical_text_is_written_from_the_tree(string query, string canonical)
    {
        SearchParseResult result = SearchQueryParser.Parse(query);

        Assert.Equal(canonical, result.Text);
        SearchParseResult again = SearchQueryParser.Parse(result.Text);
        Assert.Equal(result.Query, again.Query);
        Assert.Empty(again.Corrections);
    }

    [Fact]
    public void Trees_with_the_same_structure_and_values_are_equal_and_hash_alike()
    {
        SearchNode a = SearchQueryParser.Parse("from:alice (x OR -y) is:unread").Query!;
        SearchNode b = SearchQueryParser.Parse("FROM:alice ( x  OR  NOT y ) AND IS:UNREAD").Query!;
        SearchNode c = SearchQueryParser.Parse("from:alice (x OR -y) is:read").Query!;

        Assert.Equal(a, b);
        Assert.Equal(a.GetHashCode(), b.GetHashCode());
        Assert.NotEqual(a, c);
        Assert.NotEqual<SearchNode>(new SearchAnd([new SearchTerm(SearchField.Text, "a"), new SearchTerm(SearchField.Text, "b")]), new SearchOr([new SearchTerm(SearchField.Text, "a"), new SearchTerm(SearchField.Text, "b")]));
    }

    [Fact]
    public void Operators_must_be_flattened_and_terms_must_be_writable()
    {
        SearchTerm a = new(SearchField.Text, "a");
        SearchTerm b = new(SearchField.Text, "b");

        Assert.Throws<ArgumentException>(() => new SearchAnd([a]));
        Assert.Throws<ArgumentException>(() => new SearchAnd([a, new SearchAnd([a, b])]));
        Assert.Throws<ArgumentException>(() => new SearchOr([new SearchOr([a, b]), b]));
        Assert.Throws<ArgumentException>(() => new SearchTerm(SearchField.Text, " "));
        Assert.Throws<ArgumentException>(() => new SearchTerm(SearchField.Text, "a b"));
        Assert.Throws<ArgumentException>(() => new SearchTerm(SearchField.Text, "OR"));
        Assert.Throws<ArgumentException>(() => new SearchTerm(SearchField.Text, "-x"));
        Assert.Throws<ArgumentException>(() => new SearchTerm(SearchField.Text, "from:x"));
        Assert.Throws<ArgumentException>(() => new SearchTerm(SearchField.From, "(x)"));
        Assert.Equal("and(text=a, text=b, text=a)", Show(SearchAnd.Combine([a, SearchAnd.Combine([b, a])!])));
        Assert.Same(a, SearchOr.Combine([a]));
        Assert.Null(SearchOr.Combine([]));
        Assert.Equal("is=unread", Show(new SearchTerm(SearchField.Is, " UNREAD ")));
        Assert.Equal("has=attachment", Show(new SearchTerm(SearchField.Has, "Attachments")));
    }
}
