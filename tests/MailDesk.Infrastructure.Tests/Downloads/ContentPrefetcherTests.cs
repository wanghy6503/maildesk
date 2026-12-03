using MailDesk.Core.Accounts;
using MailDesk.Core.Content;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Sync;
using MailDesk.Infrastructure.Downloads;
using MailDesk.Infrastructure.Storage;
using MailDesk.Infrastructure.Storage.Mail;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace MailDesk.Infrastructure.Tests.Downloads;

/// <summary>
/// 背景預抓：選取的郵件（90 天、草稿、垃圾郵件與垃圾桶、2 MB 與 512 KB 的上限）、由新到舊每步 30 封、
/// 失敗的退避與按需不受退避、需要連線或帳號沒有在同步時停止而不退避，以及由同步狀態與寫入的郵件觸發。
/// </summary>
public sealed class ContentPrefetcherTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Recent_mail_and_drafts_outside_junk_and_trash_get_their_small_bodies_and_inline_parts()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        DateTimeOffset now = DownloadFixture.Now;
        DateTimeOffset tooOld = now - ContentPrefetcher.ReceivedWindow - TimeSpan.FromMinutes(1);
        const long BodyLimit = MessageContentDownloader.PrefetchBodyLimit;
        const long InlineLimit = MessageContentDownloader.PrefetchInlineLimit;

        MessageId recent = await fixture.AddAsync([Body("1"), Attachment("2")], now - TimeSpan.FromDays(89));
        MessageId old = await fixture.AddAsync([Body("1")], tooOld);
        MessageId oldDraft = await fixture.AddAsync([Body("1")], tooOld, PlacementFlagSet.Draft, [("Drafts", 1)]);
        MessageId trashOnly = await fixture.AddAsync([Body("1")], now, copies: [("Trash", 1)]);
        MessageId junkOnly = await fixture.AddAsync([Body("1")], now, copies: [("Junk", 1)]);
        MessageId junkAndArchive = await fixture.AddAsync([Body("1")], now, copies: [("Junk", 2), ("Archive", 2)]);
        MessageId atLimits = await fixture.AddAsync([Body("1") with { Size = BodyLimit }, Inline("2") with { Size = InlineLimit }], now);
        MessageId overLimits = await fixture.AddAsync([Body("1") with { Size = BodyLimit + 1 }, Inline("2") with { Size = InlineLimit + 1 }], now);
        MessageId largeBodySmallInline = await fixture.AddAsync([Body("1") with { Size = BodyLimit + 1 }, Inline("2")], now);
        await using ContentPrefetcher prefetcher = Prefetcher(fixture);

        await prefetcher.PrefetchAsync(fixture.Account);

        Assert.Equal(["1"], await fixture.DownloadedSectionsAsync(recent));
        Assert.Empty(await fixture.DownloadedSectionsAsync(old));
        Assert.Equal(["1"], await fixture.DownloadedSectionsAsync(oldDraft));
        Assert.Empty(await fixture.DownloadedSectionsAsync(trashOnly));
        Assert.Empty(await fixture.DownloadedSectionsAsync(junkOnly));
        Assert.Equal(["1"], await fixture.DownloadedSectionsAsync(junkAndArchive));
        Assert.Equal(["1", "2"], await fixture.DownloadedSectionsAsync(atLimits));
        Assert.Empty(await fixture.DownloadedSectionsAsync(overLimits));
        Assert.Equal(["2"], await fixture.DownloadedSectionsAsync(largeBodySmallInline));
        Assert.Contains("EXAMINE Archive", fixture.Server.Transcript);
        Assert.DoesNotContain("EXAMINE Junk", fixture.Server.Transcript);

        // 再檢查一次沒有新的下載：只剩過大的部分的郵件不會一再被選到
        int fetches = fixture.Server.Fetches.Count;
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(fetches, fixture.Server.Fetches.Count);
    }

    [Fact]
    public async Task Mail_is_prefetched_newest_first_thirty_messages_per_step()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        for (int i = 1; i <= 65; i++)
        {
            // UID 越小越新
            await fixture.AddAsync([Body("1")], DownloadFixture.Now - TimeSpan.FromMinutes(i));
        }

        var steps = new StepRecordingReader(fixture.Reader);
        await using ContentPrefetcher prefetcher = new(fixture.Downloader, steps, SyncedService(fixture), fixture.Writer, fixture.Time, NullLogger<ContentPrefetcher>.Instance);

        await prefetcher.PrefetchAsync(fixture.Account);

        Assert.Equal([30, 30, 5, 0], steps.Batches);
        Assert.Equal([.. Enumerable.Range(1, 65).Select(uid => $"FETCH {uid} BODY.PEEK[1]")], fixture.Server.Fetches);
    }

    [Theory]
    [InlineData(MailErrorReason.CredentialRejected)]
    [InlineData(MailErrorReason.AccessBlocked)]
    [InlineData(MailErrorReason.ServerUnavailable)]
    [InlineData(MailErrorReason.Unreachable)]
    public async Task An_account_level_error_stops_the_round_after_one_connection_attempt_without_backing_off_any_message(MailErrorReason reason)
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        for (int i = 1; i <= 40; i++)
        {
            await fixture.AddAsync([Body("1")], DownloadFixture.Now - TimeSpan.FromMinutes(i));
        }

        var sync = SyncedService(fixture);
        await using ContentPrefetcher prefetcher = Prefetcher(fixture, sync);
        await prefetcher.StartAsync(Token);
        fixture.Gateway.ConnectionFailure = reason;

        // 例如使用者在網頁上改了密碼：下載連線的登入被拒，同步執行者的連線仍然有效、帳號仍是已同步
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(1, fixture.Gateway.ConnectionAttempts);

        // 暫停期間，同步寫入的新郵件不再觸發登入
        await fixture.AddAsync([Body("1")]);
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(2, fixture.Gateway.ConnectionAttempts);
        MessageId arrived = await fixture.AddAsync([Body("1")]);
        Assert.Equal(2, fixture.Gateway.ConnectionAttempts);
        Assert.Equal(0, await fixture.DownloadStateAsync(arrived));

        // 使用者處理之後帳號再成為已同步：不必等任何退避，全部照常預抓
        fixture.Gateway.ConnectionFailure = null;
        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Synced });
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Empty(await fixture.QueryAsync<long>("SELECT id FROM message WHERE download_state = 0"));
        Assert.Equal(42, fixture.Server.Fetches.Count);
    }

    [Fact]
    public async Task Nothing_is_prefetched_while_the_account_is_not_syncing()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId message = await fixture.AddAsync([Body("1")]);
        var sync = new FakeSyncService();
        await using ContentPrefetcher prefetcher = Prefetcher(fixture, sync);

        foreach (AccountSyncState state in new[] { AccountSyncState.Disabled, AccountSyncState.Offline, AccountSyncState.NeedsReauthorization })
        {
            sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = state });
            await prefetcher.PrefetchAsync(fixture.Account);
            Assert.Empty(fixture.Gateway.Executed);
        }

        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Syncing });
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(1, await fixture.DownloadStateAsync(message));
    }

    [Fact]
    public async Task A_failed_prefetch_is_retried_after_one_minute_ten_minutes_and_an_hour_and_then_not_again_but_a_request_still_downloads()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart body = Body("1");
        MessageId message = await fixture.AddAsync([body]);
        fixture.Server.Remove("INBOX", 1);
        await using ContentPrefetcher prefetcher = Prefetcher(fixture);

        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(1, Attempts(fixture));

        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(1, Attempts(fixture));

        int expected = 1;
        foreach (TimeSpan delay in PrefetchBackoff.Delays)
        {
            await AdvanceAsync(fixture, prefetcher, delay - TimeSpan.FromSeconds(1));
            Assert.Equal(expected, Attempts(fixture));
            await AdvanceAsync(fixture, prefetcher, TimeSpan.FromSeconds(1));
            Assert.Equal(++expected, Attempts(fixture));
        }

        await AdvanceAsync(fixture, prefetcher, TimeSpan.FromDays(1));
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(4, Attempts(fixture));

        // 按需請求不受退避限制
        fixture.PutOnServer("INBOX", 1, 1, [body]);
        IReadOnlyList<MessageContentResult> results = await fixture.Downloader.RequestBodiesAsync(new BodyRequest([message]), Token);
        Assert.Equal(ContentOutcome.Completed, Assert.Single(results).Outcome);
        Assert.Equal(5, Attempts(fixture));
    }

    [Fact]
    public async Task A_success_clears_the_backoff()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        FakePart body = Body("1");
        MessageId message = await fixture.AddAsync([body]);
        fixture.Server.Remove("INBOX", 1);
        await using ContentPrefetcher prefetcher = Prefetcher(fixture);
        await prefetcher.PrefetchAsync(fixture.Account);

        fixture.PutOnServer("INBOX", 1, 1, [body]);
        await AdvanceAsync(fixture, prefetcher, PrefetchBackoff.Delays[0]);

        Assert.Equal(["1"], await fixture.DownloadedSectionsAsync(message));
        Assert.Equal(2, Attempts(fixture));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_a_connection_or_a_running_sync_actor_prefetching_stops_and_resumes_at_the_next_trigger_without_backoff(bool offline)
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId first = await fixture.AddAsync([Body("1")], DownloadFixture.Now);
        MessageId second = await fixture.AddAsync([Body("1")], DownloadFixture.Now - TimeSpan.FromMinutes(1));
        await using ContentPrefetcher prefetcher = Prefetcher(fixture);
        fixture.Gateway.Mode = offline ? GatewayMode.Offline : GatewayMode.Unavailable;

        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Empty(fixture.Server.Transcript);
        Assert.Equal(0, await fixture.DownloadStateAsync(first));

        fixture.Gateway.Mode = GatewayMode.Online;
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(1, await fixture.DownloadStateAsync(first));
        Assert.Equal(1, await fixture.DownloadStateAsync(second));
    }

    [Fact]
    public async Task Prefetching_starts_when_the_account_becomes_synced_and_when_sync_writes_new_mail()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId existing = await fixture.AddAsync([Body("1")]);
        var sync = new FakeSyncService();
        await using ContentPrefetcher prefetcher = Prefetcher(fixture, sync);
        await prefetcher.StartAsync(Token);

        // 同步中的狀態不觸發（寫入的郵件才觸發）；處理常式同步執行，所以不需要等待
        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Syncing });
        Assert.Empty(fixture.Gateway.Executed);
        Assert.Equal(0, await fixture.DownloadStateAsync(existing));

        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Synced });
        await WaitUntilAsync(async () => await fixture.DownloadStateAsync(existing) == 1);

        MessageId arrived = await fixture.AddAsync([Body("1")]);
        await WaitUntilAsync(async () => await fixture.DownloadStateAsync(arrived) == 1);

        // 內容的寫入也是同步來源，會再觸發一次檢查：先等預抓閒置，下面的結果才不依賴時序
        await prefetcher.PrefetchAsync(fixture.Account);

        // 帳號沒有在同步（例如已停用）時，寫入的郵件不觸發預抓；明確的檢查也在第一個步驟之前就停止
        int executed = fixture.Gateway.Executed.Count;
        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Disabled });
        MessageId whileDisabled = await fixture.AddAsync([Body("1")]);
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(executed, fixture.Gateway.Executed.Count);
        Assert.Equal(0, await fixture.DownloadStateAsync(whileDisabled));

        // 停止之後不再觸發
        await prefetcher.StopAsync(Token);
        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Synced });
        await prefetcher.PrefetchAsync(fixture.Account);
        Assert.Equal(executed, fixture.Gateway.Executed.Count);
        Assert.Equal(0, await fixture.DownloadStateAsync(whileDisabled));
    }

    [Fact]
    public async Task An_account_already_synced_when_prefetching_starts_is_checked_at_once()
    {
        await using DownloadFixture fixture = await DownloadFixture.CreateAsync();
        MessageId existing = await fixture.AddAsync([Body("1")]);
        var sync = new FakeSyncService();
        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Synced });
        await using ContentPrefetcher prefetcher = Prefetcher(fixture, sync);

        await prefetcher.StartAsync(Token);

        await WaitUntilAsync(async () => await fixture.DownloadStateAsync(existing) == 1);
    }

    private static FakePart Body(string section) => FakePart.Text(section, "body text");

    private static FakePart Inline(string section) => FakePart.Bytes(section, PartRole.Inline, 1000, seed: 9, "image/png");

    private static FakePart Attachment(string section) => FakePart.Bytes(section, PartRole.Attachment, 1000, seed: 10);

    /// <summary>預設的同步服務回報帳號已同步，預抓才會進行。</summary>
    private static ContentPrefetcher Prefetcher(DownloadFixture fixture, FakeSyncService? sync = null) =>
        new(fixture.Downloader, fixture.Reader, sync ?? SyncedService(fixture), fixture.Writer, fixture.Time, NullLogger<ContentPrefetcher>.Instance);

    private static FakeSyncService SyncedService(DownloadFixture fixture)
    {
        var sync = new FakeSyncService();
        sync.Publish(new AccountSyncStatus { Account = fixture.Account, State = AccountSyncState.Synced });
        return sync;
    }

    private static int Attempts(DownloadFixture fixture) => fixture.Server.Fetches.Count;

    /// <summary>推進時間（到期的重試在推進中觸發），再等待帳號的預抓結束。</summary>
    private static async Task AdvanceAsync(DownloadFixture fixture, ContentPrefetcher prefetcher, TimeSpan delta)
    {
        fixture.Time.Advance(delta);
        await prefetcher.PrefetchAsync(fixture.Account);
    }

    private static Task WaitUntilAsync(Func<bool> condition) => WaitUntilAsync(() => Task.FromResult(condition()));

    private static async Task WaitUntilAsync(Func<Task<bool>> condition)
    {
        DateTime deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!await condition())
        {
            Assert.True(DateTime.UtcNow < deadline, "Timed out waiting for the condition.");
            await Task.Delay(10, Token);
        }
    }
}

/// <summary>記錄預抓每個步驟查詢到的郵件數（預抓器只以讀取者查詢待預抓的郵件）。</summary>
internal sealed class StepRecordingReader(IStorageReader inner) : IStorageReader
{
    private readonly List<int> _batches = [];

    public IReadOnlyList<int> Batches
    {
        get
        {
            lock (_batches)
            {
                return [.. _batches];
            }
        }
    }

    public async Task<T> ReadAsync<T>(Func<SqliteConnection, SqliteTransaction, T> query, CancellationToken cancellationToken = default)
    {
        T result = await inner.ReadAsync(query, cancellationToken);
        if (result is List<MessageId> batch)
        {
            lock (_batches)
            {
                _batches.Add(batch.Count);
            }
        }

        return result;
    }
}

/// <summary>只發布測試指定的帳號狀態的同步服務。</summary>
internal sealed class FakeSyncService : IMailSyncService
{
    private readonly Lock _gate = new();
    private readonly Dictionary<AccountId, AccountSyncStatus> _statuses = [];
    private readonly List<Action<AccountSyncStatus>> _handlers = [];

    public IReadOnlyList<AccountSyncStatus> Statuses
    {
        get
        {
            lock (_gate)
            {
                return [.. _statuses.Values];
            }
        }
    }

    public void Publish(AccountSyncStatus status)
    {
        Action<AccountSyncStatus>[] handlers;
        lock (_gate)
        {
            _statuses[status.Account] = status;
            handlers = [.. _handlers];
        }

        foreach (Action<AccountSyncStatus> handler in handlers)
        {
            handler(status);
        }
    }

    public AccountSyncStatus? StatusOf(AccountId account)
    {
        lock (_gate)
        {
            return _statuses.GetValueOrDefault(account);
        }
    }

    public IDisposable Subscribe(Action<AccountSyncStatus> handler)
    {
        lock (_gate)
        {
            _handlers.Add(handler);
        }

        return new Subscription(() =>
        {
            lock (_gate)
            {
                _handlers.Remove(handler);
            }
        });
    }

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

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}
