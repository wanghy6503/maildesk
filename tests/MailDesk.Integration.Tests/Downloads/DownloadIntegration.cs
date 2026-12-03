using System.Security.Cryptography;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Mime;
using MailDesk.Infrastructure.Sync;
using MailDesk.Integration.Tests.Sync;
using MailDesk.ProtocolTesting.Imap;
using MailKit;
using MailKit.Net.Imap;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Integration.Tests.Downloads;

/// <summary>以 <see cref="SyncHarness"/> 的同步執行者與郵件資料庫組成下載的元件（不修改同步的測試輔助類別）。</summary>
internal static class DownloadIntegration
{
    public static MessageContentDownloader Downloader(SyncHarness harness) =>
        new(
            new ActorDownloadGateway(() => harness.Actor),
            harness.Reader,
            harness.Writer,
            harness.Store,
            harness.Content,
            new BodyTextDecoder(NullLogger<BodyTextDecoder>.Instance),
            NullLogger<MessageContentDownloader>.Instance);

    /// <summary>不訂閱同步狀態的預抓；測試直接呼叫 <see cref="ContentPrefetcher.PrefetchAsync"/>。</summary>
    public static ContentPrefetcher Prefetcher(SyncHarness harness, MessageContentDownloader downloader) =>
        new(downloader, harness.Reader, new SilentSyncService(), harness.Writer, harness.Time, NullLogger<ContentPrefetcher>.Instance);

    public static async Task<MessageId> MessageAsync(SyncHarness harness, string headerMessageId) =>
        new(await harness.MessageIdOfAsync(headerMessageId) ?? throw new InvalidOperationException($"Message {headerMessageId} was not synced."));

    public static async Task<long> DownloadStateAsync(SyncHarness harness, MessageId message) =>
        (await harness.QueryAsync<long>("SELECT download_state FROM message WHERE id = @Id", new { Id = message.Value })).Single();

    /// <summary>部分的內容檔案的位元組；尚未下載時為 <see langword="null"/>。</summary>
    public static async Task<byte[]?> PartContentAsync(SyncHarness harness, MessageId message, string section)
    {
        string? hash = (await harness.QueryAsync<string?>(
            "SELECT content_hash FROM message_part WHERE message_id = @Id AND section = @Section",
            new { Id = message.Value, Section = section })).Single();
        return hash is null ? null : await File.ReadAllBytesAsync(Path.Combine(harness.Root, "content", hash[..2], hash), TestContext.Current.CancellationToken);
    }

    /// <summary>內容檔案區中所有的檔案（含暫存檔），相對路徑。</summary>
    public static IReadOnlyList<string> ContentFiles(SyncHarness harness)
    {
        string root = Path.Combine(harness.Root, "content");
        return Directory.Exists(root) ? [.. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(root, f))] : [];
    }

    /// <summary>直接連到伺服器（不經過代理）取得郵件完整原始內容的 SHA-256。</summary>
    public static async Task<byte[]> ServerRawHashAsync(ImapTestAccount account, string folderPath, UniqueId uid, CancellationToken cancellationToken)
    {
        using ImapClient client = await account.ConnectAsync(cancellationToken);
        IMailFolder folder = await client.GetFolderAsync(folderPath, cancellationToken);
        await folder.OpenAsync(FolderAccess.ReadOnly, cancellationToken);
        await using Stream raw = await folder.GetStreamAsync(uid, cancellationToken);
        byte[] hash = await SHA256.HashDataAsync(raw, cancellationToken);
        await client.DisconnectAsync(true, cancellationToken);
        return hash;
    }

    /// <summary>下載連線上送出的 EXAMINE 與 UID FETCH，依順序；下載連線是送出過 <paramref name="marker"/> 的連線。</summary>
    public static IReadOnlyList<string> DownloadCommands(SyncHarness harness, string marker)
    {
        int connection = Assert.Single(harness.ConnectionsWith(command => command.Contains(marker, StringComparison.Ordinal)));
        return [.. harness.Proxy.Transcript.ClientCommands(connection)
            .Where(c => c.StartsWith("EXAMINE ", StringComparison.Ordinal) || c.StartsWith("UID FETCH", StringComparison.Ordinal))];
    }
}

/// <summary>以測試環境的同步執行者實作的下載入口，例外的對應與經由監督者時相同。</summary>
internal sealed class ActorDownloadGateway(Func<IAccountSyncActor?> actor) : IDownloadGateway
{
    public async Task<T> RunAsync<T>(AccountId account, DownloadPriority priority, Func<IDownloadSession, CancellationToken, Task<T>> work, CancellationToken cancellationToken)
    {
        IAccountSyncActor running = actor() ?? throw new DownloadUnavailableException();
        try
        {
            return await running.RunDownloadAsync(priority, (session, token) => work(new ImapDownloadSession(session), token), cancellationToken);
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new DownloadUnavailableException("The sync actor stopped before the download finished.", exception);
        }
    }
}

/// <summary>每個帳號都回報已同步、但不發布任何變化的同步服務：預抓只由測試直接觸發。</summary>
internal sealed class SilentSyncService : IMailSyncService
{
    public IReadOnlyList<AccountSyncStatus> Statuses => [];

    public AccountSyncStatus? StatusOf(AccountId account) => new() { Account = account, State = AccountSyncState.Synced };

    public IDisposable Subscribe(Action<AccountSyncStatus> handler) => new Nothing();

    public Task StartAccountAsync(AccountId account, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task StopAccountAsync(AccountId account, AccountStopReason reason, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public void SyncNow(AccountId account)
    {
    }

    public void Retry(AccountId account)
    {
    }

    public void SettingsChanged(AccountId account)
    {
    }

    public void SystemResumed()
    {
    }

    private sealed class Nothing : IDisposable
    {
        public void Dispose()
        {
        }
    }
}

/// <summary>同步記錄進度。</summary>
internal sealed class ProgressRecorder(Action<ContentDownloadProgress>? onReport = null) : IProgress<ContentDownloadProgress>
{
    private readonly List<ContentDownloadProgress> _reports = [];

    public IReadOnlyList<ContentDownloadProgress> Reports
    {
        get
        {
            lock (_reports)
            {
                return [.. _reports];
            }
        }
    }

    public void Report(ContentDownloadProgress value)
    {
        lock (_reports)
        {
            _reports.Add(value);
        }

        onReport?.Invoke(value);
    }
}
