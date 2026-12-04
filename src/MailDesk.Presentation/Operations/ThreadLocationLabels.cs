using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Mailbox;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 以閱讀用的討論串內容回答作用對象帶有哪些標籤：每封郵件所在的位置（依投影）與帳號的一般標籤以顯示名稱對應。
/// </summary>
/// <remarks>
/// 位置只有顯示名稱，所以同一個帳號中兩個一般標籤的名稱相同時，帶有其中一個的討論串會被算成兩個都帶有；
/// 這時標籤選擇器的三態可能不準，點擊仍然送出明確的加上或去掉。
/// </remarks>
public sealed class ThreadLocationLabels : IThreadLabels
{
    private readonly IThreadReader _reader;
    private readonly IMailOperationFacts _facts;

    /// <param name="reader">討論串內容的讀取介面；位置依投影，剛送出的加上或去掉標籤立刻反映。</param>
    /// <param name="facts">帳號的集合；只有一般標籤列入。</param>
    public ThreadLocationLabels(IThreadReader reader, IMailOperationFacts facts)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(facts);
        _reader = reader;
        _facts = facts;
    }

    /// <inheritdoc/>
    public async ValueTask<IReadOnlyDictionary<FolderId, int>> CountAsync(IReadOnlyList<ThreadId> threads, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(threads);
        var counts = new Dictionary<FolderId, int>();
        foreach (ThreadId thread in threads)
        {
            if (await _reader.GetThreadAsync(thread, cancellationToken) is not { } content)
            {
                continue;
            }

            var places = new HashSet<string>(content.Messages.SelectMany(message => message.Locations), StringComparer.Ordinal);
            foreach (MailFolder label in GeneralLabels(_facts.Collections(content.Account)))
            {
                if (places.Contains(FolderNodeViewModel.DisplayName(label)))
                {
                    counts[label.Id] = counts.GetValueOrDefault(label.Id) + 1;
                }
            }
        }

        return counts;
    }

    private static IEnumerable<MailFolder> GeneralLabels(IEnumerable<MailFolder> folders) =>
        folders.SelectMany(folder => GeneralLabels(folder.Children).Prepend(folder))
            .Where(folder => folder is { IsLabel: true, Role: FolderRole.General });
}
