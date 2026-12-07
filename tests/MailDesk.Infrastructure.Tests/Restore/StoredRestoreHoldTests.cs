using Dapper;
using MailDesk.Core.Restore;
using MailDesk.Infrastructure.Restore;
using Microsoft.Data.Sqlite;

namespace MailDesk.Infrastructure.Tests.Restore;

/// <summary>
/// 保存在郵件資料庫的暫停：不是由還原建立的設定檔沒有暫停；重新啟動（重新讀出）後暫停仍然存在；
/// 解除經寫入者保存之後才通知訂閱者，之後不能再回到暫停；保存失敗時仍在暫停。
/// </summary>
public sealed class StoredRestoreHoldTests : IDisposable
{
    private readonly RestoreFixture _fixture = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    public void Dispose() => _fixture.Dispose();

    [Fact]
    public async Task A_profile_that_was_not_restored_is_not_held_and_releasing_it_does_nothing()
    {
        StoredRestoreHold hold = _fixture.LoadHold();
        var notified = new List<RestoreHoldState>();
        using IDisposable subscription = hold.Subscribe(notified.Add);

        await hold.ReleaseAsync(Token);

        Assert.Same(RestoreHoldState.NotRestored, hold.State);
        Assert.False(hold.IsHeld);
        Assert.Empty(notified);
        Assert.Null(await _fixture.HoldRowAsync());
    }

    [Fact]
    public void A_restored_profile_is_held_from_its_first_start_and_after_every_restart()
    {
        _fixture.Apply(RestoreFixture.Origin, _fixture.Time.Now);

        StoredRestoreHold first = _fixture.LoadHold();
        StoredRestoreHold restarted = _fixture.LoadHold();

        Assert.True(first.IsHeld);
        Assert.Equal(first.State, restarted.State);
        Assert.Equal(RestoreFixture.Origin, restarted.State.Origin);
        Assert.Equal(_fixture.Time.Now, restarted.State.RestoredAt);
        Assert.Null(restarted.State.ReleasedAt);
    }

    [Fact]
    public async Task Releasing_saves_the_time_before_notifying_and_the_release_survives_a_restart()
    {
        _fixture.Apply(RestoreFixture.Origin, _fixture.Time.Now);
        StoredRestoreHold hold = _fixture.LoadHold();
        _fixture.Time.Advance(TimeSpan.FromMinutes(42));
        var notified = new List<(RestoreHoldState State, long? Stored)>();
        using IDisposable subscription = hold.Subscribe(state =>
        {
            // 通知時解除的時間必須已經保存：以另一條唯讀連線讀到的是已提交的資料
            using SqliteConnection connection = _fixture.Connections.OpenReadConnection();
            notified.Add((state, connection.ExecuteScalar<long?>("SELECT released_at FROM restore_hold")));
        });

        await hold.ReleaseAsync(Token);

        DateTimeOffset releasedAt = _fixture.Time.Now;
        (RestoreHoldState state, long? stored) = Assert.Single(notified);
        Assert.Equal(new RestoreHoldState(false, RestoreFixture.Origin, releasedAt.AddMinutes(-42), releasedAt), state);
        Assert.Equal(releasedAt.ToUnixTimeMilliseconds(), stored);
        Assert.False(hold.IsHeld);
        Assert.Equal(state, _fixture.LoadHold().State);
    }

    [Fact]
    public async Task A_released_profile_cannot_be_held_again()
    {
        _fixture.Apply(RestoreFixture.Origin, _fixture.Time.Now);
        StoredRestoreHold hold = _fixture.LoadHold();
        await hold.ReleaseAsync(Token);
        RestoreHoldState released = hold.State;
        var notified = new List<RestoreHoldState>();
        using IDisposable subscription = hold.Subscribe(notified.Add);
        _fixture.Time.Advance(TimeSpan.FromHours(1));

        await hold.ReleaseAsync(Token);
        SqliteException rehold = await Assert.ThrowsAsync<SqliteException>(() => _fixture.ExecuteAsync("UPDATE restore_hold SET released_at = NULL"));
        SqliteException moved = await Assert.ThrowsAsync<SqliteException>(() =>
            _fixture.ExecuteAsync("UPDATE restore_hold SET released_at = released_at + 1"));

        Assert.Contains("cannot be held again", rehold.Message, StringComparison.Ordinal);
        Assert.Contains("cannot be held again", moved.Message, StringComparison.Ordinal);
        Assert.Empty(notified);
        Assert.Equal(released, hold.State);
        Assert.Equal(released, _fixture.LoadHold().State);
    }

    [Fact]
    public async Task A_release_that_cannot_be_saved_throws_and_stays_held_without_notifying()
    {
        _fixture.Apply(RestoreFixture.Origin, _fixture.Time.Now);
        StoredRestoreHold hold = _fixture.LoadHold();
        var notified = new List<RestoreHoldState>();
        using IDisposable subscription = hold.Subscribe(notified.Add);
        await _fixture.ExecuteAsync(
            "CREATE TRIGGER fail_release BEFORE UPDATE ON restore_hold BEGIN SELECT RAISE(ABORT, 'release fails on purpose'); END;");

        await Assert.ThrowsAsync<SqliteException>(() => hold.ReleaseAsync(Token));

        Assert.True(hold.IsHeld);
        Assert.Empty(notified);
        Assert.Null((await _fixture.HoldRowAsync())?.Released);
    }

    [Fact]
    public async Task A_throwing_subscriber_does_not_keep_the_others_from_the_release()
    {
        _fixture.Apply(RestoreFixture.Origin, _fixture.Time.Now);
        StoredRestoreHold hold = _fixture.LoadHold();
        var notified = new List<RestoreHoldState>();
        using IDisposable failing = hold.Subscribe(_ => throw new InvalidOperationException("subscriber failure"));
        using IDisposable recording = hold.Subscribe(notified.Add);
        IDisposable removed = hold.Subscribe(notified.Add);
        removed.Dispose();

        await hold.ReleaseAsync(Token);

        Assert.False(Assert.Single(notified).IsHeld);
    }

    [Fact]
    public async Task Concurrent_releases_save_and_notify_once()
    {
        _fixture.Apply(RestoreFixture.Origin, _fixture.Time.Now);
        StoredRestoreHold hold = _fixture.LoadHold();
        int notified = 0;
        using IDisposable subscription = hold.Subscribe(_ => Interlocked.Increment(ref notified));

        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() => hold.ReleaseAsync(Token), Token)));

        Assert.Equal(1, notified);
        Assert.False(hold.IsHeld);
    }
}
