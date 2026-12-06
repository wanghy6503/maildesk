using System.Text.RegularExpressions;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Rules;
using MailDesk.Presentation.Localization;
using MailDesk.Presentation.Mailbox;
using MailDesk.Presentation.Operations;

namespace MailDesk.Presentation.Rules;

/// <summary>下拉選單的一個選項：值與顯示的文字。同一份清單中的選項以值相等判斷是否同一個。</summary>
/// <typeparam name="T">值的型別。</typeparam>
/// <param name="Value">值。</param>
/// <param name="Text">顯示（與輔助技術朗讀）的文字。</param>
public sealed record RuleChoice<T>(T Value, string Text)
{
    public override string ToString() => Text;
}

/// <summary>帳號中的一個資料夾或標籤：模擬執行與重跑的範圍、搬移與標籤動作的目的地。</summary>
/// <param name="Id">資料夾或標籤。</param>
/// <param name="Path">顯示的完整路徑（有角色的資料夾用角色的在地化名稱）。</param>
/// <param name="Role">用途。</param>
/// <param name="IsLabel">是標籤。</param>
public sealed record RuleFolderOption(FolderId Id, string Path, FolderRole Role, bool IsLabel)
{
    /// <summary>規則中儲存的目的地已不在帳號的資料夾中；只為了顯示它而存在，不能作為新的選擇。</summary>
    public bool IsMissing { get; init; }

    public override string ToString() => Path;
}

/// <summary>規則管理中的一個帳號：名稱、使用資料夾或標籤，以及它的資料夾。</summary>
public sealed record RuleAccountOption
{
    /// <param name="id">帳號。</param>
    /// <param name="text">顯示的文字（名稱與位址）。</param>
    /// <param name="usesLabels">帳號使用標籤：動作提供加上標籤而不是搬移到資料夾。</param>
    /// <param name="folders">模擬執行與重跑可以選擇的資料夾（不含寄件備份與草稿），依資料夾樹的順序。</param>
    /// <param name="destinations">搬移或標籤動作可以選擇的目的地，依資料夾樹的順序。</param>
    public RuleAccountOption(AccountId id, string text, bool usesLabels, IReadOnlyList<RuleFolderOption> folders, IReadOnlyList<RuleFolderOption> destinations)
    {
        Id = id;
        Text = text;
        UsesLabels = usesLabels;
        Folders = folders;
        Destinations = destinations;
    }

    public AccountId Id { get; }

    public string Text { get; }

    public bool UsesLabels { get; }

    public IReadOnlyList<RuleFolderOption> Folders { get; }

    public IReadOnlyList<RuleFolderOption> Destinations { get; }

    /// <summary>帳號可用的動作：使用標籤的帳號是加上標籤，使用資料夾的帳號是搬移到資料夾。</summary>
    public IReadOnlyList<RuleActionKind> ActionKinds => UsesLabels
        ? [RuleActionKind.MarkRead, RuleActionKind.Star, RuleActionKind.AddLabel, RuleActionKind.Archive, RuleActionKind.MoveToTrash]
        : [RuleActionKind.MarkRead, RuleActionKind.Star, RuleActionKind.MoveToFolder, RuleActionKind.Archive, RuleActionKind.MoveToTrash];

    public override string ToString() => Text;

    /// <summary>
    /// 從導覽的目錄建立：帳號使用標籤的判斷與郵件操作相同（有任何標籤）。模擬執行與重跑的範圍不含寄件備份與草稿
    /// （其中的郵件不是寄件者是帳號本身就是草稿，規則不會比對）；目的地是同種類（資料夾或標籤）的集合，
    /// 不含寄件備份與草稿，使用標籤的帳號只列使用者的標籤（收件匣、垃圾桶等有對應的動作）。
    /// </summary>
    public static RuleAccountOption From(AccountFolders entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var all = new List<RuleFolderOption>();
        Collect(entry.Folders, string.Empty, all);
        bool usesLabels = all.Exists(folder => folder.IsLabel);
        Account account = entry.Account;
        string text = string.IsNullOrWhiteSpace(account.Name) || string.Equals(account.Name, account.Address, StringComparison.OrdinalIgnoreCase)
            ? account.Address
            : RuleStrings.Format("Account.Text", account.Name, account.Address);
        return new RuleAccountOption(
            account.Id,
            text,
            usesLabels,
            [.. all.Where(folder => folder.Role is not (FolderRole.Sent or FolderRole.Drafts))],
            [.. all.Where(folder => folder.Role is not (FolderRole.Sent or FolderRole.Drafts)
                && (usesLabels ? folder.IsLabel && folder.Role == FolderRole.General : !folder.IsLabel))]);
    }

    private static void Collect(IReadOnlyList<MailFolder> folders, string prefix, List<RuleFolderOption> into)
    {
        foreach (MailFolder folder in folders)
        {
            string name = FolderNodeViewModel.DisplayName(folder);
            string path = prefix.Length == 0 ? name : prefix + StringTable.For<MailOperationStrings>()["PathSeparator"] + name;
            into.Add(new RuleFolderOption(folder.Id, path, folder.Role, folder.IsLabel));
            Collect(folder.Children, path, into);
        }
    }
}

/// <summary>規則的欄位、比較方式、動作與問題的在地化文字。</summary>
public static class RuleText
{
    /// <summary>條件可以選擇的欄位，依顯示的順序。</summary>
    public static IReadOnlyList<RuleField> Fields { get; } =
    [
        RuleField.From, RuleField.Recipients, RuleField.Cc, RuleField.ReplyTo, RuleField.Subject, RuleField.Body,
        RuleField.AttachmentName, RuleField.HasAttachment,
    ];

    /// <summary>文字欄位可以選擇的比較方式，依顯示的順序。</summary>
    public static IReadOnlyList<RuleComparison> Comparisons { get; } =
    [
        RuleComparison.Contains, RuleComparison.DoesNotContain, RuleComparison.BeginsWith, RuleComparison.EndsWith,
        RuleComparison.EqualTo, RuleComparison.MatchesRegex,
    ];

    public static string Field(RuleField field) => RuleStrings.Get("Field." + field);

    public static string Comparison(RuleComparison comparison) => RuleStrings.Get("Comparison." + comparison);

    public static string Kind(RuleActionKind kind) => RuleStrings.Get("Kind." + kind);

    public static string MatchMode(RuleMatchMode mode) => RuleStrings.Get("MatchMode." + mode);

    /// <summary>停用原因的完整說明（通知與編輯器）。</summary>
    public static string Reason(RuleDisabledReason reason) => RuleStrings.Get("Reason." + reason);

    /// <summary>停用原因的簡短說明（規則清單的列）。</summary>
    public static string ShortReason(RuleDisabledReason reason) => RuleStrings.Get("ShortReason." + reason);

    /// <summary>一個問題本身的說明，不含它所在的條件或動作。</summary>
    public static string Problem(RuleValidationError error) => RuleStrings.Get("Problem." + error);

    /// <summary>一個問題的完整說明：在條件或動作中時加上它的位置（從 1 開始）。</summary>
    public static string Problem(RuleValidationProblem problem)
    {
        ArgumentNullException.ThrowIfNull(problem);
        string text = Problem(problem.Error);
        return problem switch
        {
            { Condition: int condition } => RuleStrings.Format("Problem.InCondition", condition + 1, text),
            { Action: int action } => RuleStrings.Format("Problem.InAction", action + 1, text),
            _ => text,
        };
    }

    /// <summary>
    /// 正規表示式的即時檢查：以儲存與執行時相同的選項建立，沒有問題時為 <see langword="null"/>；
    /// 有問題時說明是語法錯誤（常見的錯誤以具體的說明與位置）還是不回溯的引擎不支援的構造。
    /// </summary>
    public static string? RegexProblem(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        try
        {
            RuleValidator.CreateRegex(pattern, RuleValidator.RegexTimeout);
            return null;
        }
        catch (RegexParseException exception)
        {
            string detail = exception.Error switch
            {
                RegexParseError.InsufficientClosingParentheses
                    or RegexParseError.InsufficientOpeningParentheses
                    or RegexParseError.UnterminatedBracket
                    or RegexParseError.QuantifierAfterNothing
                    or RegexParseError.NestedQuantifiersNotParenthesized
                    or RegexParseError.UnescapedEndingBackslash
                    or RegexParseError.UnrecognizedEscape
                    or RegexParseError.ReversedCharacterRange
                    or RegexParseError.ReversedQuantifierRange => RuleStrings.Get("Regex.Error." + exception.Error),
                _ => RuleStrings.Get("Regex.Error.Other"),
            };
            return RuleStrings.Format("Regex.Syntax", detail, Math.Max(1, exception.Offset));
        }
        catch (ArgumentException)
        {
            return RuleStrings.Format("Regex.Syntax", RuleStrings.Get("Regex.Error.Other"), 1);
        }
        catch (NotSupportedException)
        {
            return RuleStrings.Get("Regex.Unsupported");
        }
    }
}
