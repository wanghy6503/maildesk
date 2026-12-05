using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Mailbox;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Storage.Recipients;

/// <summary>以收件者歷史實作的自動完成來源：逐一讀取每個帳號的歷史，比對分詞開頭後跨帳號合併。</summary>
/// <remarks>
/// 歷史的讀取只比對名稱與位址的開頭，分詞開頭（例如輸入 <c>wang</c> 找到 <c>ming.wang@example.com</c>）要在這裡判斷，
/// 所以每個帳號讀出依排名排列的全部紀錄再篩選。讀取本來就要排序帳號的全部紀錄，多出來的只是建立物件的成本，
/// 數千筆是毫秒等級。
/// </remarks>
public sealed class HistoryRecipientSuggestions : IRecipientSuggestions
{
    private readonly IRecipientHistoryReader _history;

    /// <param name="history">收件者歷史的讀取。</param>
    public HistoryRecipientSuggestions(IRecipientHistoryReader history)
    {
        ArgumentNullException.ThrowIfNull(history);
        _history = history;
    }

    public async Task<IReadOnlyList<RecipientSuggestion>> FindAsync(
        IReadOnlyList<AccountId> accounts,
        string query,
        int limit,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        string trimmed = query.Trim();
        if (trimmed.Length == 0 || accounts.Count == 0)
        {
            return [];
        }

        List<RecipientSuggestion> candidates = [];
        foreach (AccountId account in accounts.Distinct())
        {
            IReadOnlyList<RankedRecipient> ranked = await _history.FindAsync(account, string.Empty, int.MaxValue, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(ranked
                .Where(recipient => RecipientMatching.Matches(recipient.DisplayName, recipient.Address, trimmed))
                .Take(limit)
                .Select(recipient => new RecipientSuggestion(recipient.Address, recipient.DisplayName, recipient.Score, recipient.LastSeenAt)));
        }

        return RecipientMatching.Merge(candidates, limit);
    }
}

/// <summary>收件者自動完成來源的相依注入註冊。</summary>
public static class RecipientSuggestionServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IRecipientSuggestions"/>（單一實例）。需要容器中已有 <see cref="IRecipientHistoryReader"/>，
    /// 它由郵件儲存的註冊提供。已註冊過自動完成來源時不覆寫。
    /// </summary>
    public static IServiceCollection AddRecipientSuggestions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRecipientSuggestions>(provider => new HistoryRecipientSuggestions(provider.GetRequiredService<IRecipientHistoryReader>()));
        return services;
    }
}
