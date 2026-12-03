using MailDesk.Core.Mail;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Mime;

/// <summary>
/// 依 BODYSTRUCTURE 判定每個部分的角色，產生 MIME 部分的清單。只列出有內容可下載的部分（多部分本身不列出），
/// 依結構中的順序；<c>message/rfc822</c> 整個是一個附件，不展開。
/// </summary>
/// <remarks>
/// 角色的規則：
/// <list type="bullet">
/// <item><c>multipart/alternative</c> 選能顯示的版本中最偏好的一個：HTML 優於純文字，同樣偏好時取後面的（寄件者最偏好的放在最後）；
/// 版本本身是多部分時，以它會顯示的內容判斷。沒有選中的版本中所有部分都是其他。</item>
/// <item><c>multipart/related</c> 的根部分是 <c>start</c> 參數指定的部分，沒有時是第一個；根以外的部分是內嵌。</item>
/// <item><c>multipart/signed</c> 的第一個部分照常判定，簽章（之後的部分）是其他，即使它帶有檔名。</item>
/// <item>單一的部分依序：<c>message/rfc822</c> 是附件；Content-Disposition 為 attachment 是附件；
/// related 中根以外的部分是內嵌；被選為顯示版本或 related 根部分的純文字與 HTML 是內文；
/// Content-Disposition 為 inline 的圖片是內嵌；有檔名是附件；其餘的純文字與 HTML 是內文；其他都是其他。</item>
/// </list>
/// 結構異常（部分編號無效或重複、巢狀過深、空的多部分、找不到 start）不擲出例外，記錄在問題清單並略過有問題的部分。
/// </remarks>
internal sealed class PartRoles
{
    /// <summary>巢狀的上限；正常郵件遠低於此，更深的結構只可能是損壞或惡意的。</summary>
    private const int MaxDepth = 64;

    private readonly List<MessagePart> _parts = [];
    private readonly HashSet<string> _sections = new(StringComparer.Ordinal);
    private readonly List<MessageDataProblem> _problems;
    private bool _tooDeepReported;

    private PartRoles(List<MessageDataProblem> problems) => _problems = problems;

    /// <summary>部分所在的位置對角色的影響。</summary>
    private enum Placement
    {
        /// <summary>一般位置，例如 multipart/mixed 中。</summary>
        Normal,

        /// <summary>被選為 alternative 的顯示版本，或是 related 的根部分：純文字與 HTML 一定是內文。</summary>
        Display,

        /// <summary>related 中根以外的部分。</summary>
        Inline,

        /// <summary>alternative 中沒有被選中的版本，或是簽章。</summary>
        Discarded,
    }

    public static IReadOnlyList<MessagePart> Classify(BodyStructurePart body, List<MessageDataProblem> problems)
    {
        var roles = new PartRoles(problems);
        roles.Walk(body, Placement.Normal, depth: 0);
        return roles._parts;
    }

    private void Walk(BodyStructurePart part, Placement placement, int depth)
    {
        if (depth > MaxDepth)
        {
            if (!_tooDeepReported)
            {
                _tooDeepReported = true;
                _problems.Add(new MessageDataProblem(MessageDataIssue.StructureTooDeep, DiagnosticText.Of(part.PartSpecifier)));
            }

            return;
        }

        if (!part.IsMultipart)
        {
            Add(part, RoleOf(part, placement));
            return;
        }

        IReadOnlyList<BodyStructurePart> children = part.Children;
        if (children.Count == 0)
        {
            _problems.Add(new MessageDataProblem(MessageDataIssue.EmptyMultipart, Section(part)));
            return;
        }

        // 內嵌與捨棄的位置往下傳遞：相關部分整組是內嵌，未選中的版本整組是其他
        if (placement is Placement.Inline or Placement.Discarded)
        {
            foreach (BodyStructurePart child in children)
            {
                Walk(child, placement, depth + 1);
            }

            return;
        }

        if (IsSubtype(part, "alternative"))
        {
            int chosen = ChooseAlternative(children, depth);
            for (int i = 0; i < children.Count; i++)
            {
                Walk(children[i], i == chosen ? Placement.Display : Placement.Discarded, depth + 1);
            }
        }
        else if (IsSubtype(part, "related"))
        {
            int root = RelatedRoot(part, children, _problems);
            for (int i = 0; i < children.Count; i++)
            {
                Walk(children[i], i == root ? Placement.Display : Placement.Inline, depth + 1);
            }
        }
        else if (IsSubtype(part, "signed"))
        {
            Walk(children[0], placement, depth + 1);
            for (int i = 1; i < children.Count; i++)
            {
                Walk(children[i], Placement.Discarded, depth + 1);
            }
        }
        else
        {
            foreach (BodyStructurePart child in children)
            {
                Walk(child, Placement.Normal, depth + 1);
            }
        }
    }

    private static PartRole RoleOf(BodyStructurePart part, Placement placement)
    {
        if (placement == Placement.Discarded)
        {
            return PartRole.Other;
        }

        if (IsMessage(part) || IsDisposition(part, "attachment"))
        {
            return PartRole.Attachment;
        }

        if (placement == Placement.Inline)
        {
            return PartRole.Inline;
        }

        bool displayableText = IsType(part, "text", "plain") || IsType(part, "text", "html");
        if (placement == Placement.Display && displayableText)
        {
            return PartRole.Body;
        }

        if (string.Equals(part.MediaType, "image", StringComparison.OrdinalIgnoreCase) && IsDisposition(part, "inline"))
        {
            return PartRole.Inline;
        }

        if (!string.IsNullOrWhiteSpace(part.FileName))
        {
            return PartRole.Attachment;
        }

        return displayableText ? PartRole.Body : PartRole.Other;
    }

    /// <summary>alternative 中要顯示的版本：偏好程度最高的，相同時取後面的；都不能顯示時為 -1。</summary>
    private static int ChooseAlternative(IReadOnlyList<BodyStructurePart> versions, int depth)
    {
        int chosen = -1;
        int best = 0;
        for (int i = 0; i < versions.Count; i++)
        {
            int rank = DisplayRank(versions[i], depth + 1);
            if (rank > 0 && rank >= best)
            {
                best = rank;
                chosen = i;
            }
        }

        return chosen;
    }

    /// <summary>一個版本能顯示的程度：HTML 是 2、純文字是 1、不能顯示是 0。</summary>
    private static int DisplayRank(BodyStructurePart part, int depth)
    {
        if (depth > MaxDepth)
        {
            return 0;
        }

        if (!part.IsMultipart)
        {
            if (IsDisposition(part, "attachment"))
            {
                return 0;
            }

            return IsType(part, "text", "html") ? 2 : IsType(part, "text", "plain") ? 1 : 0;
        }

        IReadOnlyList<BodyStructurePart> children = part.Children;
        if (children.Count == 0)
        {
            return 0;
        }

        if (IsSubtype(part, "related"))
        {
            return DisplayRank(children[RelatedRoot(part, children, problems: null)], depth + 1);
        }

        if (IsSubtype(part, "signed"))
        {
            return DisplayRank(children[0], depth + 1);
        }

        return children.Max(child => DisplayRank(child, depth + 1));
    }

    /// <summary>related 的根部分：<c>start</c> 參數的 Content-ID 對應的部分，沒有參數時是第一個；找不到時是第一個並記錄問題。</summary>
    private static int RelatedRoot(BodyStructurePart related, IReadOnlyList<BodyStructurePart> children, List<MessageDataProblem>? problems)
    {
        string? start = related.Parameters
            .FirstOrDefault(p => string.Equals(p.Name, "start", StringComparison.OrdinalIgnoreCase))?.Value;
        if (string.IsNullOrWhiteSpace(start))
        {
            return 0;
        }

        string wanted = MessageIdentity.NormalizeMessageId(start);
        for (int i = 0; i < children.Count; i++)
        {
            if (string.Equals(MessageIdentity.NormalizeMessageId(children[i].ContentId), wanted, StringComparison.Ordinal))
            {
                return i;
            }
        }

        problems?.Add(new MessageDataProblem(MessageDataIssue.RelatedStartNotFound, Section(related)));
        return 0;
    }

    private void Add(BodyStructurePart part, PartRole role)
    {
        string section = part.PartSpecifier;
        if (!IsValidSection(section))
        {
            _problems.Add(new MessageDataProblem(MessageDataIssue.InvalidPartSpecifier, DiagnosticText.Of(section)));
            return;
        }

        if (!_sections.Add(section))
        {
            _problems.Add(new MessageDataProblem(MessageDataIssue.DuplicatePartSpecifier, section));
            return;
        }

        string? charset = null;
        if (part.Charset is { } declared)
        {
            charset = MailCharsets.Normalize(declared, out bool recognized);
            if (!recognized && role == PartRole.Body)
            {
                _problems.Add(new MessageDataProblem(MessageDataIssue.UnrecognizedCharset, section, DiagnosticText.Of(declared)));
            }
        }

        if (!TransferDecoding.IsKnown(part.ContentTransferEncoding, out _))
        {
            _problems.Add(new MessageDataProblem(MessageDataIssue.UnrecognizedTransferEncoding, section, DiagnosticText.Of(part.ContentTransferEncoding)));
        }

        string? fileName = FileNames.Clean(part.FileName, out bool undecoded);
        if (undecoded)
        {
            _problems.Add(new MessageDataProblem(MessageDataIssue.UndecodedFileName, section));
        }

        string contentId = MessageIdentity.NormalizeMessageId(part.ContentId);
        _parts.Add(new MessagePart(section, ContentType(part), role)
        {
            Charset = charset,
            FileName = fileName,
            ContentId = contentId.Length == 0 ? null : contentId,
            Size = TransferDecoding.EstimateDecodedSize(part.Octets, part.ContentTransferEncoding),
            TransferEncoding = string.IsNullOrWhiteSpace(part.ContentTransferEncoding) ? null : part.ContentTransferEncoding.Trim().ToLowerInvariant(),
        });
    }

    private static string ContentType(BodyStructurePart part)
    {
        string type = part.MediaType.Trim();
        string subtype = part.MediaSubtype.Trim();
        return type.Length == 0 || subtype.Length == 0
            ? "application/octet-stream"
            : $"{type}/{subtype}".ToLowerInvariant();
    }

    /// <summary>
    /// 以點分隔的正整數，例如 <c>1</c>、<c>2.1.3</c>；下載時直接用在 <c>BODY.PEEK[…]</c> 中。
    /// 每一段最多 9 位數，段數受巢狀的上限約束，所以長度有界。
    /// </summary>
    private static bool IsValidSection(string section) =>
        section.Length > 0
        && section.Split('.').All(number => number.Length is > 0 and <= 9 && number.All(char.IsAsciiDigit) && number[0] != '0');

    private static string? Section(BodyStructurePart part) => part.PartSpecifier.Length == 0 ? null : DiagnosticText.Of(part.PartSpecifier);

    private static bool IsSubtype(BodyStructurePart part, string subtype) =>
        string.Equals(part.MediaSubtype, subtype, StringComparison.OrdinalIgnoreCase);

    private static bool IsType(BodyStructurePart part, string type, string subtype) =>
        string.Equals(part.MediaType, type, StringComparison.OrdinalIgnoreCase) && IsSubtype(part, subtype);

    private static bool IsMessage(BodyStructurePart part) =>
        IsType(part, "message", "rfc822") || IsType(part, "message", "global");

    private static bool IsDisposition(BodyStructurePart part, string disposition) =>
        string.Equals(part.Disposition?.Type, disposition, StringComparison.OrdinalIgnoreCase);
}
