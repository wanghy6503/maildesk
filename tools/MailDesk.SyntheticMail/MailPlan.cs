using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.SyntheticMail;

/// <summary>伺服器上的一個資料夾或標籤；<c>Ordinal</c> 是在整個資料集中的序號，決定它的 UIDVALIDITY。</summary>
internal sealed record PlannedCollection(int Ordinal, CollectionKind Kind, string Path, CollectionRole Role)
{
    /// <summary>資料夾的世代；每個資料夾不同，讓副本的識別不會跨資料夾重複。</summary>
    public long UidValidity => 1_700_000_000L + Ordinal;

    /// <summary>下一個 UID 減一；UID 依收信時間由舊到新指派。</summary>
    public long LastUid { get; set; }
}

/// <summary>一個帳號與它在伺服器上的資料夾或標籤。</summary>
internal sealed class PlannedAccount(int index, EmailAddress self, bool usesLabels, string delimiter)
{
    public int Index { get; } = index;

    public EmailAddress Self { get; } = self;

    public bool UsesLabels { get; } = usesLabels;

    public string Delimiter { get; } = delimiter;

    public List<PlannedCollection> Collections { get; } = [];

    /// <summary>收件匣：一般帳號是資料夾，使用標籤的帳號是標籤。</summary>
    public PlannedCollection Inbox => Role(CollectionRole.Inbox);

    public PlannedCollection Sent => Role(CollectionRole.Sent);

    public PlannedCollection Drafts => Role(CollectionRole.Drafts);

    public PlannedCollection Junk => Role(CollectionRole.Junk);

    public PlannedCollection Trash => Role(CollectionRole.Trash);

    /// <summary>一般帳號的封存資料夾，或使用標籤的帳號的所有郵件資料夾（郵件唯一的副本所在）。</summary>
    public PlannedCollection Archive => Role(UsesLabels ? CollectionRole.All : CollectionRole.Archive);

    /// <summary>訂閱電子報放在這個一般資料夾或標籤。</summary>
    public PlannedCollection? Newsletters { get; set; }

    /// <summary>討論串可以歸放的一般資料夾或標籤（不含電子報）。</summary>
    public List<PlannedCollection> Topics { get; } = [];

    public PlannedCollection Add(CollectionKind kind, string path, CollectionRole role, int ordinal)
    {
        var collection = new PlannedCollection(ordinal, kind, path, role);
        Collections.Add(collection);
        return collection;
    }

    private PlannedCollection Role(CollectionRole role) => Collections.First(c => c.Role == role);
}

/// <summary>郵件內文的形式。</summary>
internal enum BodyShape
{
    /// <summary>只有純文字部分。</summary>
    Plain,

    /// <summary>純文字與 HTML 兩個內文部分。</summary>
    Alternative,

    /// <summary>簡短的純文字加上數十 KB 的 HTML 電子報。</summary>
    Newsletter,
}

/// <summary>郵件在討論串中的角色，決定內文的寫法。</summary>
internal enum MessageKind
{
    New,
    Reply,
    ReplyAll,
    Forward,
    Newsletter,
    Notification,
}

/// <summary>一份副本：所在的資料夾、旗標與 UID。</summary>
internal sealed class PlannedPlacement(PlannedCollection folder, PlacementFlagSet flags)
{
    public PlannedCollection Folder { get; } = folder;

    public PlacementFlagSet Flags { get; set; } = flags;

    public long Uid { get; set; }
}

/// <summary>一封郵件的全部資料；內文在寫入時才由 <see cref="Index"/> 決定的亂數產生，不常駐記憶體。</summary>
internal sealed class PlannedMessage
{
    /// <summary>產生的順序，決定內文的亂數種子。</summary>
    public required int Index { get; init; }

    public required PlannedAccount Account { get; init; }

    public required int Thread { get; init; }

    public required MessageKind Kind { get; init; }

    /// <summary>回覆或轉寄的對象；內文引用它的文字。</summary>
    public PlannedMessage? Parent { get; init; }

    public required bool English { get; init; }

    public required IncomingMessage Header { get; init; }

    public DateTimeOffset ReceivedAt => Header.ReceivedAt!.Value;

    public EmailAddress From => Header.Addresses.From[0];

    public List<PlannedPlacement> Placements { get; } = [];

    /// <summary>使用標籤的帳號中郵件帶有的標籤。</summary>
    public List<PlannedCollection> Labels { get; } = [];

    public required BodyShape Body { get; init; }

    /// <summary>自己寫的文字（不含引用）的目標字數。</summary>
    public required int TextLength { get; init; }

    /// <summary>電子報 HTML 的目標位元組數；其他郵件為 0。</summary>
    public int HtmlLength { get; init; }

    /// <summary>內文尚未下載：不寫入內容與摘要。</summary>
    public bool HeadersOnly { get; init; }

    /// <summary>內文中以 Content-ID 參照的內嵌圖片；沒有時為 <see langword="null"/>。</summary>
    public string? InlineImage { get; init; }

    /// <summary>內文部分的編號：純文字與（若有）HTML。</summary>
    public (string Plain, string? Html) BodySections { get; init; }
}

/// <summary>整個資料集的計畫：帳號、資料夾與標籤、依寫入順序排列的郵件。</summary>
internal sealed record MailPlan(IReadOnlyList<PlannedAccount> Accounts, IReadOnlyList<PlannedMessage> Messages, int ThreadCount);
