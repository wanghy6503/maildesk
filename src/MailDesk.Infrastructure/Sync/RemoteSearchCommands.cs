using Dapper;
using MailDesk.Core.Accounts;
using MailDesk.Core.Mailbox;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Protocols.Imap;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using MailKit.Search;

namespace MailDesk.Infrastructure.Sync;

/// <summary>在一個資料夾搜尋的結果。</summary>
/// <param name="UidValidity">搜尋時資料夾的世代。</param>
/// <param name="Uids">
/// 符合的 UID，由大到小。資料夾的世代與同步檢查點不同（或還沒有檢查點）時是空的：這時的 UID 不能寫成副本，
/// 下一輪同步重設世代之後再搜尋。
/// </param>
public sealed record RemoteFolderHits(uint UidValidity, IReadOnlyList<uint> Uids);

/// <summary>把命中帶進本機的結果。</summary>
/// <param name="Messages">要求的 UID 中，現在本機有副本的郵件（原本就有的與這次寫入的），依要求的順序。</param>
/// <param name="Written">這次以完整摘要抓取並寫入的郵件。</param>
public sealed record RemoteBringInResult(IReadOnlyList<MessageId> Messages, IReadOnlyList<MessageId> Written)
{
    public static readonly RemoteBringInResult Empty = new([], []);
}

/// <summary><see cref="RemoteSearchCommands.BringInAsync"/> 的結果與寫入時的附帶資訊。</summary>
/// <param name="Result">結果。</param>
/// <param name="LabelsCreated">寫入時新增了不認得的標籤；呼叫端要排定列出資料夾。</param>
/// <param name="Problems">新郵件的 MIME 對應發現的資料問題（UID、郵件與問題），供日誌記錄。</param>
public sealed record RemoteBringInOutcome(RemoteBringInResult Result, bool LabelsCreated, IReadOnlyList<(uint Uid, MessageId Message, MessageDataProblem Problem)> Problems);

/// <summary>
/// 遠端搜尋在命令連線上的兩個命令與它們的寫入：在開啟的資料夾搜尋，以及把命中的 UID 帶進本機。
/// 同步執行者以它執行遠端搜尋的工作；它不開啟資料夾、不重試，也不處理連線的失敗。
/// </summary>
/// <remarks>
/// 帶進本機的郵件經同步的寫入路徑寫入（與新郵件相同的 <see cref="FolderSyncWriter"/>），副本的世代是檢查點的世代，
/// 但不改變檢查點：回補之後看到同一個 UID 時以識別鍵找回同一封郵件，不會重複。只在資料夾的世代與檢查點相同時寫入。
/// </remarks>
public sealed class RemoteSearchCommands
{
    /// <summary>一個寫入交易最多的郵件數；一次最多帶回 200 封，所以最多四個交易。</summary>
    private const int WriteBatch = 50;

    private readonly IStorageReader _reader;
    private readonly IStorageWriter _writer;
    private readonly MailStore _store;
    private readonly AccountId _account;

    /// <param name="reader">讀取檢查點與本機的副本。</param>
    /// <param name="writer">寫入帶回的郵件。</param>
    /// <param name="store">郵件儲存。</param>
    /// <param name="account">帳號。</param>
    public RemoteSearchCommands(IStorageReader reader, IStorageWriter writer, MailStore store, AccountId account)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(store);
        _reader = reader;
        _writer = writer;
        _store = store;
        _account = account;
    }

    /// <summary>在已開啟的資料夾搜尋；資料夾的世代與檢查點不同時不送出命令，傳回空的結果。</summary>
    /// <param name="session">命令連線，<paramref name="folder"/> 已經開啟。</param>
    /// <param name="folder">資料夾。</param>
    /// <param name="openedValidity">開啟時伺服器回報的 UIDVALIDITY。</param>
    /// <param name="query">搜尋條件。</param>
    /// <param name="cancellationToken">取消；命令進行中取消會中斷連線。</param>
    /// <exception cref="MailErrorException">搜尋失敗（例如伺服器不支援 UTF-8 字元集）；見 <see cref="ImapSession.SearchAsync(SearchQuery, CancellationToken)"/>。</exception>
    public async Task<RemoteFolderHits> SearchAsync(ImapSession session, FolderId folder, uint openedValidity, SearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(query);
        if (await CheckpointValidityAsync(folder, cancellationToken) != openedValidity)
        {
            return new RemoteFolderHits(openedValidity, []);
        }

        return new RemoteFolderHits(openedValidity, await session.SearchAsync(query, cancellationToken));
    }

    /// <summary>
    /// 把 <paramref name="uids"/> 帶進本機：本機已有副本的不動，其餘以完整摘要抓取後寫入。資料夾現在的世代、搜尋時的世代
    /// 與檢查點有任何不同時不做任何事（UID 已經不指向同一封郵件）。
    /// </summary>
    /// <param name="session">命令連線，<paramref name="folder"/> 已經開啟。</param>
    /// <param name="folder">資料夾。</param>
    /// <param name="openedValidity">開啟時伺服器回報的 UIDVALIDITY。</param>
    /// <param name="searchedValidity">搜尋時的 UIDVALIDITY（<see cref="RemoteFolderHits.UidValidity"/>）。</param>
    /// <param name="uids">命中的 UID。</param>
    /// <param name="labels">使用標籤的帳號的標籤目錄複本（寫入時可能加入新的標籤）；不使用標籤的帳號為 <see langword="null"/>。</param>
    /// <param name="cancellationToken">取消；命令進行中取消會中斷連線。寫入一旦開始就完成。</param>
    /// <exception cref="MailErrorException">抓取失敗；中斷前收到的摘要已經寫入。</exception>
    public async Task<RemoteBringInOutcome> BringInAsync(
        ImapSession session,
        FolderId folder,
        uint openedValidity,
        uint searchedValidity,
        IReadOnlyList<uint> uids,
        LabelDirectory? labels,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(uids);
        uint[] requested = [.. uids.Distinct()];
        if (requested.Length == 0 || openedValidity != searchedValidity || await CheckpointValidityAsync(folder, cancellationToken) != openedValidity)
        {
            return new RemoteBringInOutcome(RemoteBringInResult.Empty, false, []);
        }

        Dictionary<uint, MessageId> local = await LocalCopiesAsync(folder, openedValidity, requested, cancellationToken);
        uint[] missing = [.. requested.Where(uid => !local.ContainsKey(uid))];
        var written = new List<MessageId>();
        var problems = new List<(uint, MessageId, MessageDataProblem)>();
        bool labelsCreated = false;
        if (missing.Length > 0)
        {
            FetchResult<FullMessageSummary> fetched = await session.FetchSummariesAsync(missing, cancellationToken);
            HashSet<uint> wanted = [.. missing];

            // MIME 的對應是純計算，在交易之外完成
            (FullMessageSummary Summary, MessageMapping Mapping)[] units =
                [.. fetched.Items.Where(item => wanted.Contains(item.Uid)).Select(item => (item, IncomingMessageMapper.Map(item)))];
            foreach ((FullMessageSummary Summary, MessageMapping Mapping)[] batch in units.Chunk(WriteBatch))
            {
                var batchWriter = new FolderSyncWriter(_store, _account, folder, openedValidity, labels);
                List<(uint Uid, MessageId Message, MessageDataProblem Problem)> batchProblems = [];
                List<(uint Uid, MessageId Message)> stored = await _writer.ExecuteAsync(
                    WritePriority.Interactive,
                    ChangeOrigin.Sync,
                    transaction =>
                    {
                        var rows = new List<(uint, MessageId)>();
                        foreach ((FullMessageSummary summary, MessageMapping mapping) in batch)
                        {
                            StoredMessage message = batchWriter.WriteMessage(transaction, summary, mapping);
                            rows.Add((summary.Uid, message.Id));
                            batchProblems.AddRange(mapping.Problems.Select(problem => (summary.Uid, message.Id, problem)));
                        }

                        return rows;
                    },
                    CancellationToken.None);
                labelsCreated |= batchWriter.LabelsCreated;
                problems.AddRange(batchProblems);
                foreach ((uint uid, MessageId message) in stored)
                {
                    local[uid] = message;
                    written.Add(message);
                }
            }

            if (fetched.Error is { } error)
            {
                throw new MailErrorException(error);
            }
        }

        MessageId[] messages = [.. requested.Where(local.ContainsKey).Select(uid => local[uid])];
        return new RemoteBringInOutcome(new RemoteBringInResult(messages, written), labelsCreated, problems);
    }

    private Task<uint?> CheckpointValidityAsync(FolderId folder, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.ExecuteScalar<long?>(
                "SELECT uid_validity FROM folder_sync WHERE folder_id = @Folder",
                new { Folder = folder.Value },
                transaction) is { } validity ? (uint?)validity : null,
            cancellationToken);

    private Task<Dictionary<uint, MessageId>> LocalCopiesAsync(FolderId folder, uint validity, uint[] uids, CancellationToken cancellationToken) =>
        _reader.ReadAsync(
            (connection, transaction) => connection.Query<(long Uid, long Message)>(
                "SELECT uid, message_id FROM placement WHERE folder_id = @Folder AND uid_validity = @Validity AND uid IN (SELECT value FROM json_each(@Uids))",
                new { Folder = folder.Value, Validity = (long)validity, Uids = MailSql.JsonArray(uids.Select(uid => (long)uid)) },
                transaction).ToDictionary(row => (uint)row.Uid, row => new MessageId(row.Message)),
            cancellationToken);
}
