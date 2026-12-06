using System.Globalization;
using System.Text;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Search;
using MailDesk.Infrastructure.Storage.Lists;
using MailDesk.Infrastructure.Storage.Search;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Ai.Access;

// 搜尋與計數：以本機搜尋讀出符合的討論串，在同一個讀取交易中以存取規則過濾，過濾之後才計算上限與數量
public sealed partial class MailboxTools
{
    /// <summary>計數時一次讀取的討論串數。</summary>
    private const int CountPageSize = 500;

    private async ValueTask<ToolRun> SearchMailAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out SearchArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        string query = arguments.Query.Trim();
        int limit = arguments.Limit ?? MailboxToolCatalog.DefaultSearchLimit;
        if (query.Length is 0 or > MailboxToolCatalog.MaxQueryLength)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"query must contain 1 to {MailboxToolCatalog.MaxQueryLength} characters"));
        }

        if (limit is < 1 or > MailboxToolCatalog.MaxSearchLimit)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"limit must be between 1 and {MailboxToolCatalog.MaxSearchLimit}"));
        }

        ThreadSortKey after = ThreadSortKey.Top;
        if (arguments.Cursor is { } cursor && !TryParseCursor(cursor, out after))
        {
            return Invalid("cursor is not a cursor returned by search_mail");
        }

        AccountId? account = null;
        if (arguments.Account is { } accountText)
        {
            if (!MailboxToolIds.TryParseAccount(accountText, out AccountId parsed))
            {
                return Denied("account=<malformed> query=" + Clip(query, 200));
            }

            account = parsed;
        }

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"account={(account is { } a ? MailboxToolIds.Format(a) : "all")} limit={limit} cursor={(arguments.Cursor is null ? "no" : "yes")} query={Clip(query, 200)}");
        CultureInfo culture = CultureInfo.CurrentUICulture;
        SearchRun run = await _reader.ReadAsync(
            (connection, transaction) => Search(connection, transaction, call.Grant, account, query, culture, after, limit + 1, stopAt: null, cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (run.Denied)
        {
            return Denied(summary);
        }

        if (run.Errors is { } errors)
        {
            return InvalidQuery(query, errors, summary);
        }

        List<ThreadSummary> page = [.. run.Items.Take(limit)];
        bool more = run.Items.Count > limit;
        var output = new MailboxToolOutput();
        output.Line(page.Count == 0
            ? "No matching threads."
            : string.Create(CultureInfo.InvariantCulture, $"Matching threads, newest first ({page.Count}{(more ? ", more available" : string.Empty)}):"));
        foreach (ThreadSummary thread in page)
        {
            AppendSummary(output, thread);
        }

        if (more)
        {
            output.Line($"More results are available; call search_mail again with the same query and cursor \"{FormatCursor(ThreadSortKey.Of(page[^1]))}\".");
        }

        return Allowed(output, page.Count, summary);
    }

    private async ValueTask<ToolRun> CountMailAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out CountArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        string query = arguments.Query.Trim();
        if (query.Length is 0 or > MailboxToolCatalog.MaxQueryLength)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"query must contain 1 to {MailboxToolCatalog.MaxQueryLength} characters"));
        }

        AccountId? account = null;
        if (arguments.Account is { } accountText)
        {
            if (!MailboxToolIds.TryParseAccount(accountText, out AccountId parsed))
            {
                return Denied("account=<malformed> query=" + Clip(query, 200));
            }

            account = parsed;
        }

        string summary = $"account={(account is { } a ? MailboxToolIds.Format(a) : "all")} query={Clip(query, 200)}";
        CultureInfo culture = CultureInfo.CurrentUICulture;
        SearchRun run = await _reader.ReadAsync(
            (connection, transaction) => Search(
                connection,
                transaction,
                call.Grant,
                account,
                query,
                culture,
                ThreadSortKey.Top,
                MailboxToolCatalog.MaxCount + 1,
                stopAt: MailboxToolCatalog.MaxCount + 1,
                cancellationToken),
            cancellationToken).ConfigureAwait(false);
        if (run.Denied)
        {
            return Denied(summary);
        }

        if (run.Errors is { } errors)
        {
            return InvalidQuery(query, errors, summary);
        }

        int count = Math.Min(run.Items.Count, MailboxToolCatalog.MaxCount);
        var output = new MailboxToolOutput();
        output.Line(run.Items.Count > MailboxToolCatalog.MaxCount
            ? string.Create(CultureInfo.InvariantCulture, $"Matching threads: at least {MailboxToolCatalog.MaxCount} (counting stopped there).")
            : string.Create(CultureInfo.InvariantCulture, $"Matching threads: {count}."));
        return Allowed(output, count, summary);
    }

    /// <summary>
    /// 在一個讀取交易中搜尋：先以只含可以存取的位置的目錄檢查查詢（所以查詢的錯誤不會透露排除的或其他帳號的資料夾是否存在），
    /// 再對每個要搜尋的帳號以所有郵件為範圍分頁讀取，逐頁以存取規則過濾，每個帳號湊滿 <paramref name="wanted"/> 個可以存取的討論串就停止；
    /// 最後依清單順序合併。未授權的、排除的討論串因此不佔名額，也不計入數量。
    /// 計數時以 <c>stopAt</c> 限制所有帳號合計的數量（湊滿就停止）；搜尋時不限。
    /// </summary>
    private SearchRun Search(
        SqliteConnection connection,
        SqliteTransaction transaction,
        MailboxGrant grant,
        AccountId? account,
        string query,
        CultureInfo culture,
        ThreadSortKey after,
        int wanted,
        int? stopAt,
        CancellationToken cancellationToken)
    {
        HashSet<long> granted = MailboxAccessRules.Accounts(grant);
        if (account is { } only && !MailboxAccessRules.AccountAllowed(connection, transaction, grant, only))
        {
            return SearchRun.Refused;
        }

        List<long> accounts = account is { } single ? [single.Value] : [.. granted.Order()];
        HashSet<long> excluded = MailboxAccessRules.Excluded(grant);
        HashSet<long> scope = [.. accounts];
        SearchCatalog catalog = SearchCatalogReader.Read(connection, transaction, culture);
        var visible = new SearchLocationCatalog(catalog.Locations.Locations.Where(l => scope.Contains(l.Account.Value) && !excluded.Contains(l.Id.Value)));
        SearchParseResult parse = SearchQueryParser.Parse(query, visible);
        if (!parse.IsValid)
        {
            return new SearchRun(false, parse.Errors, []);
        }

        if (parse.Query is null || accounts.Count == 0)
        {
            return new SearchRun(false, null, []);
        }

        bool trashOrSpam = SearchPredicateBuilder.PointsToTrashOrSpam(parse.Query, visible);
        var search = new LocalSearch(_normalizer, _indexStatus, _coverage, _time, culture);
        int pageSize = Math.Clamp(wanted, 50, CountPageSize);
        var found = new List<ThreadSummary>();
        foreach (long id in accounts)
        {
            var view = new MailboxView(MailboxViewKind.AllMail, new AccountId(id)) { SearchText = query, SearchIncludesTrashAndSpam = trashOrSpam };
            ThreadSortKey cursor = after;
            int fromAccount = 0;
            while (fromAccount < wanted && (stopAt is not { } cap || found.Count < cap))
            {
                cancellationToken.ThrowIfCancellationRequested();
                LocalSearchRead read = search.ReadPage(connection, transaction, view, cursor, pageSize, coverageVersion: null, cancellationToken);
                if (read.State != SearchResultState.Completed)
                {
                    // 解析已在上面以較少的位置通過；完整的目錄只會解析到更多位置，所以這裡不會是無效
                    return read.State == SearchResultState.Invalid && read.Parse is { } invalid
                        ? new SearchRun(false, invalid.Errors, [])
                        : throw new InvalidOperationException("The local search did not complete.");
                }

                HashSet<long> allowed = MailboxAccessRules.AllowedThreads(connection, transaction, grant, read.Items.Select(item => item.Id.Value));
                foreach (ThreadSummary item in read.Items)
                {
                    if (allowed.Contains(item.Id.Value) && fromAccount < wanted)
                    {
                        found.Add(item);
                        fromAccount++;
                    }
                }

                if (!read.HasMore || read.Items.Count == 0)
                {
                    break;
                }

                cursor = ThreadSortKey.Of(read.Items[^1]);
            }
        }

        found.Sort(static (x, y) => ThreadSortKey.InListOrder(ThreadSortKey.Of(x), ThreadSortKey.Of(y)));
        return new SearchRun(false, null, found);
    }

    /// <summary>一筆討論串的摘要：識別碼與數字在圍欄之外，寄件者與主旨在圍欄中。</summary>
    private void AppendSummary(MailboxToolOutput output, ThreadSummary thread)
    {
        string id = MailboxToolIds.Format(thread.Id);
        output.Cite(thread.Id);
        output.Line(string.Create(
            CultureInfo.InvariantCulture,
            $"- {id} (account {MailboxToolIds.Format(thread.Account)}, {thread.MessageCount} {(thread.MessageCount == 1 ? "message" : "messages")}{(thread.IsUnread ? ", unread" : string.Empty)}, last {MailboxToolOutput.Date(thread.LastActivity, _time.LocalTimeZone)})"));
        var content = new StringBuilder();
        if (thread.Senders.Count > 0)
        {
            content.Append("From: ").Append(MailboxToolOutput.Addresses(thread.Senders)).Append('\n');
        }
        else
        {
            content.Append("From: (you)\n");
            if (thread.Recipients.Count > 0)
            {
                content.Append("To: ").Append(MailboxToolOutput.Addresses(thread.Recipients)).Append('\n');
            }
        }

        content.Append("Subject: ").Append(MailboxToolOutput.OneLine(thread.Subject));
        output.Fence(AiDataFence.Email, id, content.ToString());
    }

    /// <summary>查詢無效：每個無效的詞項與原因。詞項是模型自己寫的查詢文字，仍以圍欄的規則處理後才放回。</summary>
    private static ToolRun InvalidQuery(string query, IReadOnlyList<SearchTermError> errors, string summary)
    {
        var text = new StringBuilder("Invalid arguments: the query cannot run.");
        foreach (SearchTermError error in errors)
        {
            int start = Math.Clamp(error.Position, 0, query.Length);
            int length = Math.Clamp(error.Length, 0, query.Length - start);
            string term = Clip(AiDataFence.Sanitize(query.Substring(start, length)), 100);
            text.Append(" The term \"").Append(term).Append("\" ").Append(Reason(error.Reason)).Append('.');
        }

        string reasons = string.Join(',', errors.Select(e => e.Reason.ToString()));
        return new ToolRun(MailboxToolOutcome.InvalidArguments, text.ToString(), 0, [], [], null, $"invalid: query ({reasons}) {summary}");
    }

    private static string Reason(SearchErrorReason reason) => reason switch
    {
        SearchErrorReason.InvalidDate => "is not a valid date (use YYYY-MM-DD, YYYY/MM/DD, today or yesterday)",
        SearchErrorReason.InvalidRelativeTime => "is not a valid relative time (use a number followed by d, w, m or y)",
        SearchErrorReason.InvalidSize => "is not a valid size (use a number of bytes, optionally followed by k or m)",
        SearchErrorReason.UnknownLocation => "does not name a folder, label or role you may access (see list_folders)",
        SearchErrorReason.UnsupportedValue => "uses an unsupported is: or has: value",
        _ => "is not valid",
    };

    /// <summary>游標：最後一個結果的排序鍵（毫秒與討論串識別碼），以點相接。</summary>
    private static string FormatCursor(ThreadSortKey key) =>
        string.Create(CultureInfo.InvariantCulture, $"{key.LastMessageAt}.{key.Thread}");

    private static bool TryParseCursor(string text, out ThreadSortKey key)
    {
        key = ThreadSortKey.Top;
        int dot = text.IndexOf('.', StringComparison.Ordinal);
        if (text.Length > MailboxToolCatalog.MaxCursorLength
            || dot <= 0
            || !long.TryParse(text.AsSpan(0, dot), NumberStyles.None, CultureInfo.InvariantCulture, out long time)
            || !long.TryParse(text.AsSpan(dot + 1), NumberStyles.None, CultureInfo.InvariantCulture, out long thread)
            || thread <= 0)
        {
            return false;
        }

        key = new ThreadSortKey(time, thread);
        return true;
    }

    /// <summary>一次搜尋的結果：帳號被拒絕、查詢的錯誤，或依清單順序的可以存取的討論串。</summary>
    private sealed record SearchRun(bool Denied, IReadOnlyList<SearchTermError>? Errors, List<ThreadSummary> Items)
    {
        public static readonly SearchRun Refused = new(true, null, []);
    }
}
