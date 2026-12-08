using MailDesk.Core.Compose.Recipients;
using MailDesk.Core.Contacts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Contacts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace MailDesk.Infrastructure.Storage.Recipients;

/// <summary>
/// 以收件者歷史實作的自動完成來源：逐一讀取每個帳號的歷史，比對分詞開頭後跨帳號合併；有聯絡人時另外加入所有通訊錄中聯絡人的位址
/// （「這台電腦」與同步的通訊錄），並排除被隱藏的往來擷取位址。
/// </summary>
/// <remarks>
/// <para>
/// 歷史的讀取只比對名稱與位址的開頭，分詞開頭（例如輸入 <c>wang</c> 找到 <c>ming.wang@example.com</c>）要在這裡判斷，
/// 所以每個帳號讀出依排名排列的全部紀錄再篩選。讀取本來就要排序帳號的全部紀錄，多出來的只是建立物件的成本，
/// 數千筆是毫秒等級。
/// </para>
/// <para>
/// 聯絡人的位址以聯絡人的名稱比對，分數取那個位址在收件者歷史中的分數（合併時取最大值，沒有往來時是 0），
/// 所以往來頻率相同時聯絡人排在前面；同一個位址只有一位聯絡人的名稱（依「這台電腦」、再依通訊錄的排列）。
/// 隱藏的位址在每個帳號取前幾筆之前就去掉，不會佔用名額；屬於任何聯絡人的位址不受隱藏影響。
/// </para>
/// </remarks>
public sealed class HistoryRecipientSuggestions : IRecipientSuggestions
{
    private readonly IRecipientHistoryReader _history;
    private readonly IRecipientContactSource? _contacts;

    /// <param name="history">收件者歷史的讀取。</param>
    /// <param name="contacts">本機聯絡人；沒有時只有收件者歷史。</param>
    public HistoryRecipientSuggestions(IRecipientHistoryReader history, IRecipientContactSource? contacts = null)
    {
        ArgumentNullException.ThrowIfNull(history);
        _history = history;
        _contacts = contacts;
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

        RecipientContactSnapshot? contacts = _contacts is null ? null : await _contacts.GetAsync(cancellationToken).ConfigureAwait(false);
        HashSet<string> owned = contacts is null ? [] : [.. contacts.Addresses.Select(contact => ContactAddresses.Normalize(contact.Address))];
        List<RecipientSuggestion> candidates = [];
        foreach (AccountId account in accounts.Distinct())
        {
            IReadOnlyList<RankedRecipient> ranked = await _history.FindAsync(account, string.Empty, int.MaxValue, cancellationToken).ConfigureAwait(false);
            candidates.AddRange(ranked
                .Where(recipient => contacts is null || !contacts.Hidden.Contains(recipient.Address) || owned.Contains(recipient.Address))
                .Where(recipient => RecipientMatching.Matches(recipient.DisplayName, recipient.Address, trimmed))
                .Take(limit)
                .Select(recipient => new RecipientSuggestion(recipient.Address, recipient.DisplayName, recipient.Score, recipient.LastSeenAt)));
        }

        if (contacts is not null)
        {
            candidates.AddRange(contacts.Addresses
                .Where(contact => RecipientMatching.Matches(contact.DisplayName, contact.Address, trimmed))
                .Select(contact => new RecipientSuggestion(contact.Address, contact.DisplayName, 0, DateTimeOffset.MinValue) { IsContact = true }));
        }

        return RecipientMatching.Merge(candidates, limit);
    }
}

/// <summary>收件者自動完成來源的相依注入註冊。</summary>
public static class RecipientSuggestionServiceCollectionExtensions
{
    /// <summary>
    /// 註冊 <see cref="IRecipientSuggestions"/>（單一實例）。需要容器中已有 <see cref="IRecipientHistoryReader"/>，
    /// 它由郵件儲存的註冊提供；容器中有 <see cref="IRecipientContactSource"/>（本機聯絡人，<c>AddContacts</c>）時一併合併手動聯絡人並排除隱藏的位址。
    /// 已註冊過自動完成來源時不覆寫。
    /// </summary>
    public static IServiceCollection AddRecipientSuggestions(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IRecipientSuggestions>(provider => new HistoryRecipientSuggestions(
            provider.GetRequiredService<IRecipientHistoryReader>(),
            provider.GetService<IRecipientContactSource>()));
        return services;
    }
}
