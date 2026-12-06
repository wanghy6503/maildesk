using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Core.Ai.Access;
using MailDesk.Core.Ai.Proposals;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Storage.Mail;

namespace MailDesk.Infrastructure.Ai.Access;

// 整理、草稿與寄送等級的工具：只檢查並建立提案，本身不執行任何動作。等級已由呼叫的入口檢查（工具不在等級之內時是找不到或未授權）；
// 這裡再以存取規則檢查每個作用對象，任何一項不成立就整批拒絕，不建立提案
public sealed partial class MailboxTools
{
    private ValueTask<ToolRun> ArchiveThreadsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out ThreadsArguments? arguments, out string? error))
        {
            return ValueTask.FromResult(Invalid(error));
        }

        return OrganizeAsync(call, arguments, AiProposalKind.Archive, NoProposalParameters.Instance, [], string.Empty, cancellationToken);
    }

    private ValueTask<ToolRun> MoveThreadsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out MoveArguments? arguments, out string? error))
        {
            return ValueTask.FromResult(Invalid(error));
        }

        if (!MailboxToolIds.TryParseFolder(arguments.Destination, out FolderId destination))
        {
            return ValueTask.FromResult(Denied("destination=<malformed>"));
        }

        return OrganizeAsync(
            call,
            arguments,
            AiProposalKind.Move,
            new MoveParameters(destination),
            [new CollectionCheck([destination], [MailSql.FolderKind, MailSql.LabelKind])],
            " destination=" + MailboxToolIds.Format(destination),
            cancellationToken);
    }

    private ValueTask<ToolRun> LabelThreadsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out LabelArguments? arguments, out string? error))
        {
            return ValueTask.FromResult(Invalid(error));
        }

        List<string?> add = arguments.Add ?? [];
        List<string?> remove = arguments.Remove ?? [];
        if (add.Count + remove.Count == 0)
        {
            return ValueTask.FromResult(Invalid("give at least one label to add or remove"));
        }

        if (add.Count > MailboxToolCatalog.MaxLabelChanges || remove.Count > MailboxToolCatalog.MaxLabelChanges)
        {
            return ValueTask.FromResult(Invalid(string.Create(CultureInfo.InvariantCulture, $"add and remove may each contain at most {MailboxToolCatalog.MaxLabelChanges} labels")));
        }

        if (add.Contains(null) || remove.Contains(null))
        {
            return ValueTask.FromResult(Invalid("labels must be strings"));
        }

        if (ParseFolders(add) is not { } added || ParseFolders(remove) is not { } removed)
        {
            return ValueTask.FromResult(Denied("labels=<malformed>"));
        }

        if (added.Intersect(removed).Any())
        {
            return ValueTask.FromResult(Invalid("a label cannot be both added and removed"));
        }

        string detail = $" add=[{string.Join(',', added.Select(MailboxToolIds.Format))}] remove=[{string.Join(',', removed.Select(MailboxToolIds.Format))}]";
        return OrganizeAsync(
            call,
            arguments,
            AiProposalKind.Label,
            new LabelParameters(added, removed),
            [new CollectionCheck([.. added, .. removed], [MailSql.LabelKind])],
            detail,
            cancellationToken);
    }

    private ValueTask<ToolRun> MarkThreadsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out MarkArguments? arguments, out string? error))
        {
            return ValueTask.FromResult(Invalid(error));
        }

        AiProposalKind? kind = arguments.Mark switch
        {
            "read" => AiProposalKind.MarkRead,
            "unread" => AiProposalKind.MarkUnread,
            "starred" => AiProposalKind.Star,
            "unstarred" => AiProposalKind.Unstar,
            _ => null,
        };
        if (kind is not { } mark)
        {
            return ValueTask.FromResult(Invalid("mark must be read, unread, starred or unstarred"));
        }

        return OrganizeAsync(call, arguments, mark, NoProposalParameters.Instance, [], " mark=" + arguments.Mark, cancellationToken);
    }

    private ValueTask<ToolRun> SnoozeThreadsAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out SnoozeArguments? arguments, out string? error))
        {
            return ValueTask.FromResult(Invalid(error));
        }

        if (!IsoDateTime().IsMatch(arguments.Until)
            || !DateTimeOffset.TryParse(arguments.Until, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset until))
        {
            return ValueTask.FromResult(Invalid("until must be an ISO 8601 date and time with a UTC offset, for example 2026-12-10T09:00:00+08:00"));
        }

        if (until <= _time.GetUtcNow())
        {
            return ValueTask.FromResult(Invalid("until must be in the future"));
        }

        return OrganizeAsync(
            call,
            arguments,
            AiProposalKind.Snooze,
            new SnoozeParameters(until),
            [],
            " until=" + until.ToString("yyyy-MM-dd'T'HH:mm:sszzz", CultureInfo.InvariantCulture),
            cancellationToken);
    }

    private async ValueTask<ToolRun> CreateDraftAsync(Call call, AiProposalKind kind, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out DraftArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        if ((CheckRecipients(arguments.To, "to") ?? CheckRecipients(arguments.Cc, "cc") ?? CheckRecipients(arguments.Bcc, "bcc")) is { } recipientsError)
        {
            return Invalid(recipientsError);
        }

        List<string> to = Recipients(arguments.To);
        List<string> cc = Recipients(arguments.Cc);
        List<string> bcc = Recipients(arguments.Bcc);
        if (kind == AiProposalKind.RequestSend && to.Count == 0)
        {
            return Invalid("to must contain at least one address");
        }

        if ((CheckSubject(arguments.Subject) ?? CheckBody(arguments.Body) ?? CheckExplanation(arguments.Explanation)) is { } fieldError)
        {
            return Invalid(fieldError);
        }

        if (!MailboxToolIds.TryParseAccount(arguments.Account, out AccountId account))
        {
            return Denied("account=<malformed>");
        }

        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"account={MailboxToolIds.Format(account)} to={to.Count} cc={cc.Count} bcc={bcc.Count} subject_chars={arguments.Subject.Length} body_chars={arguments.Body.Length}");
        bool allowed = await _reader.ReadAsync(
            (connection, transaction) => MailboxAccessRules.AccountAllowed(connection, transaction, call.Grant, account),
            cancellationToken).ConfigureAwait(false);
        if (!allowed)
        {
            return Denied(summary);
        }

        var request = new AiProposalRequest(
            call.Origin,
            kind,
            [],
            new DraftParameters(account, to, cc, bcc, arguments.Subject, arguments.Body),
            arguments.Explanation);
        return await SubmitAsync(request, 1, summary, cancellationToken).ConfigureAwait(false);
    }

    private async ValueTask<ToolRun> CreateReplyDraftAsync(Call call, CancellationToken cancellationToken)
    {
        if (!MailboxToolArguments.TryParse(call.Arguments, out ReplyArguments? arguments, out string? error))
        {
            return Invalid(error);
        }

        if ((CheckBody(arguments.Body) ?? CheckExplanation(arguments.Explanation)) is { } fieldError)
        {
            return Invalid(fieldError);
        }

        if (!MailboxToolIds.TryParseMessage(arguments.Message, out MessageId message))
        {
            return Denied("message=<malformed>");
        }

        bool replyAll = arguments.ReplyAll ?? false;
        string summary = string.Create(
            CultureInfo.InvariantCulture,
            $"message={MailboxToolIds.Format(message)} reply_all={(replyAll ? "true" : "false")} body_chars={arguments.Body.Length}");
        bool allowed = await _reader.ReadAsync(
            (connection, transaction) => MailboxAccessRules.ThreadOf(connection, transaction, message) is { } thread
                && MailboxAccessRules.AllThreadsAllowed(connection, transaction, call.Grant, [thread.Value]),
            cancellationToken).ConfigureAwait(false);
        if (!allowed)
        {
            return Denied(summary);
        }

        var request = new AiProposalRequest(call.Origin, AiProposalKind.CreateReplyDraft, [], new ReplyDraftParameters(message, replyAll, arguments.Body), arguments.Explanation);
        return await SubmitAsync(request, 1, summary, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 整理類的提案：討論串 1 到 100 個（重複的只算一次），全部可以存取而且屬於同一個帳號；
    /// 參數中的資料夾或標籤（<paramref name="collections"/>）存在、屬於那個帳號、種類正確而且沒有被排除。任何一項不成立就整批拒絕。
    /// </summary>
    private async ValueTask<ToolRun> OrganizeAsync(
        Call call,
        ThreadsArguments arguments,
        AiProposalKind kind,
        AiProposalParameters parameters,
        IReadOnlyList<CollectionCheck> collections,
        string detail,
        CancellationToken cancellationToken)
    {
        if (arguments.Threads.Count is 0 or > MailboxToolCatalog.MaxProposalThreads)
        {
            return Invalid(string.Create(CultureInfo.InvariantCulture, $"threads must contain 1 to {MailboxToolCatalog.MaxProposalThreads} thread identifiers"));
        }

        if (arguments.Threads.Contains(null))
        {
            return Invalid("thread identifiers must be strings");
        }

        if (CheckExplanation(arguments.Explanation) is { } explanationError)
        {
            return Invalid(explanationError);
        }

        var threads = new List<ThreadId>();
        foreach (string? text in arguments.Threads)
        {
            if (!MailboxToolIds.TryParseThread(text, out ThreadId thread))
            {
                return Denied("threads=<malformed>" + detail);
            }

            if (!threads.Contains(thread))
            {
                threads.Add(thread);
            }
        }

        string summary = ThreadList(threads) + detail;
        bool allowed = await _reader.ReadAsync(
            (connection, transaction) =>
            {
                long[] ids = [.. threads.Select(t => t.Value)];
                if (!MailboxAccessRules.AllThreadsAllowed(connection, transaction, call.Grant, ids))
                {
                    return false;
                }

                // 一個提案只作用在一個帳號：搬移的目的地與標籤屬於帳號，跨帳號的整理也沒有對應的使用者動作
                List<long> accounts = [.. MailboxAccessRules.AccountsOf(connection, transaction, ids).Values.Distinct()];
                return accounts.Count == 1
                    && collections.All(check => MailboxAccessRules.CollectionsAllowed(
                        connection, transaction, call.Grant, new AccountId(accounts[0]), check.Collections, check.Kinds));
            },
            cancellationToken).ConfigureAwait(false);
        if (!allowed)
        {
            return Denied(summary);
        }

        var request = new AiProposalRequest(call.Origin, kind, threads, parameters, arguments.Explanation);
        return await SubmitAsync(request, threads.Count, summary, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>以提案的唯一入口記錄提案；不執行任何動作。</summary>
    private async ValueTask<ToolRun> SubmitAsync(AiProposalRequest request, int itemCount, string summary, CancellationToken cancellationToken)
    {
        AiProposalId proposal = await _proposals.SubmitAsync(request, cancellationToken).ConfigureAwait(false);
        string id = MailboxToolIds.Format(proposal);
        return new ToolRun(
            MailboxToolOutcome.ProposalCreated,
            $"Created proposal {id} for the user to confirm in MailDesk. Nothing changes until the user confirms it; use get_proposal_status to follow it.",
            itemCount,
            [],
            [],
            proposal,
            summary + " proposal=" + id);
    }

    private static List<FolderId>? ParseFolders(List<string?> texts)
    {
        var folders = new List<FolderId>();
        foreach (string? text in texts)
        {
            if (!MailboxToolIds.TryParseFolder(text, out FolderId folder))
            {
                return null;
            }

            if (!folders.Contains(folder))
            {
                folders.Add(folder);
            }
        }

        return folders;
    }

    private static string? CheckRecipients(List<string?>? addresses, string field)
    {
        if (addresses is null)
        {
            return null;
        }

        if (addresses.Count > MailboxToolCatalog.MaxRecipients)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{field} may contain at most {MailboxToolCatalog.MaxRecipients} addresses");
        }

        return addresses.All(address => address is { Length: <= MailboxToolCatalog.MaxAddressLength } && AddressValidation.IsValid(address.Trim()))
            ? null
            : $"every {field} entry must be a plain email address such as name@example.com";
    }

    private static List<string> Recipients(List<string?>? addresses) =>
        addresses is null ? [] : [.. addresses.Select(address => address!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)];

    private static string? CheckSubject(string subject) =>
        subject.Length > MailboxToolCatalog.MaxSubjectLength || subject.Any(char.IsControl)
            ? string.Create(CultureInfo.InvariantCulture, $"subject must be a single line of at most {MailboxToolCatalog.MaxSubjectLength} characters")
            : null;

    private static string? CheckBody(string body) =>
        body.Length > MailboxToolCatalog.MaxDraftBodyLength
            ? string.Create(CultureInfo.InvariantCulture, $"body may contain at most {MailboxToolCatalog.MaxDraftBodyLength} characters")
            : null;

    private static string? CheckExplanation(string? explanation) =>
        explanation is { Length: > MailboxToolCatalog.MaxExplanationLength }
            ? string.Create(CultureInfo.InvariantCulture, $"explanation may contain at most {MailboxToolCatalog.MaxExplanationLength} characters")
            : null;

    /// <summary>稽核摘要中的討論串：數量與識別碼（識別碼過多時只列前段）。</summary>
    private static string ThreadList(List<ThreadId> threads)
    {
        var text = new StringBuilder(string.Create(CultureInfo.InvariantCulture, $"threads={threads.Count} ["));
        for (int index = 0; index < threads.Count; index++)
        {
            string id = MailboxToolIds.Format(threads[index]);
            if (text.Length + id.Length > 1500)
            {
                text.Append("...");
                break;
            }

            text.Append(index == 0 ? string.Empty : ",").Append(id);
        }

        return text.Append(']').ToString();
    }

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}T[0-9]{2}:[0-9]{2}(:[0-9]{2}(\.[0-9]{1,7})?)?(Z|[+-][0-9]{2}:[0-9]{2})$", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDateTime();

    /// <summary>提案參數中的資料夾或標籤，以及它們允許的種類。</summary>
    private sealed record CollectionCheck(IReadOnlyCollection<FolderId> Collections, string[] Kinds);
}
