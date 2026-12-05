using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Compose.Recipients;

namespace MailDesk.Presentation.Tests.Compose.Recipients;

/// <summary>可以控制何時回覆的自動完成來源：每次查詢記錄下來，由測試決定以什麼結果完成。</summary>
internal sealed class FakeSuggestions : IRecipientSuggestions
{
    private readonly List<Query> _queries = [];

    /// <summary>設定後每次查詢立即以它完成；為 <see langword="null"/> 時查詢等待 <see cref="Complete"/>。</summary>
    public Func<string, IReadOnlyList<RecipientSuggestion>>? Immediate { get; set; }

    public IReadOnlyList<Query> Queries => _queries;

    public Task<IReadOnlyList<RecipientSuggestion>> FindAsync(IReadOnlyList<AccountId> accounts, string query, int limit, CancellationToken cancellationToken = default)
    {
        var pending = new Query(accounts, query, limit);
        _queries.Add(pending);
        if (Immediate is { } immediate)
        {
            pending.Result.SetResult(immediate(query));
        }

        return pending.Result.Task;
    }

    public void Complete(int index, params RecipientSuggestion[] suggestions) => _queries[index].Result.SetResult(suggestions);

    internal sealed record Query(IReadOnlyList<AccountId> Accounts, string Text, int Limit)
    {
        public TaskCompletionSource<IReadOnlyList<RecipientSuggestion>> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

internal static class Recipients
{
    public static readonly AccountId Work = new(1);
    public static readonly AccountId Personal = new(2);

    public static RecipientFieldsViewModel Fields(FakeSuggestions? suggestions = null)
    {
        var fields = new RecipientFieldsViewModel(suggestions ?? new FakeSuggestions()) { SuggestionAccounts = [Work] };
        return fields;
    }

    public static RecipientSuggestion Suggestion(string address, string? name = null, long score = 1) =>
        new(address, name, score, DateTimeOffset.UnixEpoch);

    public static EmailAddress Address(string address, string? name = null) => new(name, address);

    public static string[] Shown(RecipientFieldViewModel field) => [.. field.Tokens.Select(token => token.ShownText)];

    public static string[] Addresses(RecipientFieldViewModel field) => [.. field.Tokens.Select(token => token.Address)];

    /// <summary>逐字輸入，模擬文字框每次改變時寫入的內容。</summary>
    public static void Type(RecipientFieldViewModel field, string text)
    {
        foreach (char c in text)
        {
            field.InputText += c;
        }
    }
}
