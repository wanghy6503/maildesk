using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Protocols.Imap;

namespace MailDesk.Infrastructure.Sync;

/// <summary>X-GM-LABELS 的一組值對應到的標籤集合。</summary>
/// <param name="Labels">對應到的標籤集合，不重複，依值出現的順序。</param>
/// <param name="UnknownPaths">
/// 不認得的使用者標籤的路徑（例如上次列出資料夾之後才建立的標籤），不重複；要以該名稱新增標籤集合並排定列出資料夾。
/// </param>
public sealed record LabelResolution(IReadOnlyList<FolderId> Labels, IReadOnlyList<string> UnknownPaths);

/// <summary>
/// 使用標籤的帳號中，X-GM-LABELS 的值到標籤集合的對應：<c>\Inbox</c>、<c>\Sent</c>、<c>\Draft</c> 對應同角色的標籤，
/// <c>\Important</c> 對應帶 <c>\Important</c> 屬性的標籤，<c>\Starred</c>、<c>\Trash</c>、<c>\Spam</c> 略過，
/// 其他值是標籤的路徑，對應路徑相同的標籤。不是執行緒安全的：同步執行者在一個交易中使用自己的複本，提交之後才取代原本的。
/// </summary>
public sealed class LabelDirectory
{
    private readonly Dictionary<string, FolderId> _byPath;
    private readonly Dictionary<GmailSystemLabel, FolderId> _system;

    /// <param name="byPath">每個標籤集合的路徑（伺服器上的完整名稱）。</param>
    /// <param name="system">列出資料夾時以名稱或屬性辨識出的系統標籤。</param>
    /// <param name="delimiter">帳號的標籤使用的分隔字元；新增不認得的標籤時沿用；沒有時為 <see langword="null"/>。</param>
    public LabelDirectory(IReadOnlyDictionary<string, FolderId> byPath, IReadOnlyDictionary<GmailSystemLabel, FolderId> system, string? delimiter)
    {
        ArgumentNullException.ThrowIfNull(byPath);
        ArgumentNullException.ThrowIfNull(system);
        _byPath = new Dictionary<string, FolderId>(byPath, StringComparer.Ordinal);
        _system = new Dictionary<GmailSystemLabel, FolderId>(system);
        Delimiter = delimiter;
    }

    /// <summary>沒有任何標籤的對應（不使用標籤的帳號）。</summary>
    public static LabelDirectory Empty { get; } = new(new Dictionary<string, FolderId>(), new Dictionary<GmailSystemLabel, FolderId>(), null);

    /// <summary>新增不認得的標籤時使用的分隔字元。</summary>
    public string? Delimiter { get; }

    /// <summary>對應一組 X-GM-LABELS 的值。對應不到的系統標籤（例如伺服器沒有列出重要）略過。</summary>
    public LabelResolution Resolve(IEnumerable<GmailLabel> labels)
    {
        ArgumentNullException.ThrowIfNull(labels);
        var found = new List<FolderId>();
        var unknown = new List<string>();
        foreach (GmailLabel label in labels)
        {
            switch (label.Kind)
            {
                case GmailLabelKind.System when label.SystemLabel is { } system && _system.TryGetValue(system, out FolderId systemId):
                    AddDistinct(found, systemId);
                    break;
                case GmailLabelKind.Named when label.Path is { Length: > 0 } path:
                    if (_byPath.TryGetValue(path, out FolderId id))
                    {
                        AddDistinct(found, id);
                    }
                    else if (!unknown.Contains(path, StringComparer.Ordinal))
                    {
                        unknown.Add(path);
                    }

                    break;
            }
        }

        return new LabelResolution(found, unknown);
    }

    /// <summary>記下一個新增的標籤。</summary>
    public void Add(string path, FolderId label)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        _byPath[path] = label;
    }

    /// <summary>可以獨立修改的複本。</summary>
    public LabelDirectory Clone() => new(_byPath, _system, Delimiter);

    private static void AddDistinct(List<FolderId> list, FolderId id)
    {
        if (!list.Contains(id))
        {
            list.Add(id);
        }
    }
}
