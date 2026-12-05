using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Operations;

/// <summary>
/// 以閱讀用的討論串內容回答作用對象帶有哪些標籤：每封郵件依投影所在的集合，以識別碼對應帳號的一般標籤。
/// </summary>
/// <remarks>
/// 以識別碼而不是顯示名稱對應：同名的標籤、上層被隱藏而以完整路徑顯示的標籤，名稱都可能與郵件位置的名稱不同或重複。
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

            var places = new HashSet<FolderId>(content.Messages.SelectMany(message => message.Collections));
            foreach (MailFolder label in GeneralLabels(_facts.Collections(content.Account)))
            {
                if (places.Contains(label.Id))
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
