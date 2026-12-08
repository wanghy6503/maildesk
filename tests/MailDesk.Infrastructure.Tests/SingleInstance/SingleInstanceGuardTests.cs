using MailDesk.Infrastructure.SingleInstance;

namespace MailDesk.Infrastructure.Tests.SingleInstance;

public sealed class SingleInstanceGuardTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    // 每個測試用不同的範圍，彼此不會搶到同一把鎖
    private readonly string _scope = Path.Combine(Path.GetTempPath(), "maildesk-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void First_guard_for_a_scope_is_primary_and_a_second_one_is_not()
    {
        using SingleInstanceGuard first = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard second = SingleInstanceGuard.Acquire(_scope);

        Assert.True(first.IsPrimary);
        Assert.False(second.IsPrimary);
    }

    [Fact]
    public void Scope_comparison_ignores_letter_case()
    {
        using SingleInstanceGuard first = SingleInstanceGuard.Acquire(_scope.ToLowerInvariant());
        using SingleInstanceGuard second = SingleInstanceGuard.Acquire(_scope.ToUpperInvariant());

        Assert.False(second.IsPrimary);
    }

    [Fact]
    public void Different_scopes_do_not_block_each_other()
    {
        using SingleInstanceGuard first = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard other = SingleInstanceGuard.Acquire(_scope + "-other");

        Assert.True(first.IsPrimary);
        Assert.True(other.IsPrimary);
    }

    [Fact]
    public void Scope_becomes_available_again_after_the_primary_is_disposed()
    {
        SingleInstanceGuard.Acquire(_scope).Dispose();

        using SingleInstanceGuard next = SingleInstanceGuard.Acquire(_scope);

        Assert.True(next.IsPrimary);
    }

    [Fact]
    public async Task Primary_can_be_disposed_on_a_different_thread_than_the_one_that_acquired_it()
    {
        SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);

        await Task.Run(primary.Dispose, TestContext.Current.CancellationToken);

        using SingleInstanceGuard next = SingleInstanceGuard.Acquire(_scope);
        Assert.True(next.IsPrimary);
    }

    [Fact]
    public async Task Arguments_sent_by_later_instances_reach_the_primary_in_order()
    {
        using SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(_scope);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        List<IReadOnlyList<string>> received = [];
        using SemaphoreSlim arrived = new(0);
        Task listening = primary.ListenAsync(
            arguments =>
            {
                received.Add(arguments);
                arrived.Release();
                return Task.CompletedTask;
            },
            stop.Token);

        Assert.True(await secondary.NotifyPrimaryAsync(["--profile", @"C:\data\個人 設定檔"], Timeout));
        Assert.True(await arrived.WaitAsync(Timeout, TestContext.Current.CancellationToken));
        Assert.True(await secondary.NotifyPrimaryAsync([], Timeout));
        Assert.True(await arrived.WaitAsync(Timeout, TestContext.Current.CancellationToken));

        await stop.CancelAsync();
        await listening;

        Assert.Equal(2, received.Count);
        Assert.Equal(["--profile", @"C:\data\個人 設定檔"], received[0]);
        Assert.Empty(received[1]);
    }

    [Fact]
    public async Task Arguments_sent_before_the_primary_starts_listening_are_not_lost()
    {
        using SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(_scope);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // 第一個執行個體還在啟動、尚未開始等待時，後啟動的就把參數送出並等待確認
        Task<bool> notifying = secondary.NotifyPrimaryAsync(["early"], Timeout);
        await Task.Delay(300, TestContext.Current.CancellationToken);
        Assert.False(notifying.IsCompleted, "Delivery must not be reported before the primary has received the arguments.");

        TaskCompletionSource<IReadOnlyList<string>> received = new();
        Task listening = primary.ListenAsync(
            arguments =>
            {
                received.TrySetResult(arguments);
                return Task.CompletedTask;
            },
            stop.Token);

        Assert.Equal(["early"], await received.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken));
        Assert.True(await notifying.WaitAsync(Timeout, TestContext.Current.CancellationToken));

        await stop.CancelAsync();
        await listening;
    }

    [Theory]
    [InlineData("not json at all", null)]
    [InlineData("{\"an\":\"object\"}", null)]
    [InlineData("null", null)]
    [InlineData("[null]", null)]
    [InlineData("[\"mailto:a@example.com\",null]", null)]
    [InlineData("[]", int.MaxValue)]
    [InlineData("[]", -1)]
    [InlineData("", 1000)]
    public async Task Malformed_message_is_ignored_and_later_ones_still_arrive(string payload, int? declaredLength)
    {
        using SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(_scope);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        TaskCompletionSource<IReadOnlyList<string>> received = new();
        Task listening = primary.ListenAsync(
            arguments =>
            {
                received.TrySetResult(arguments);
                return Task.CompletedTask;
            },
            stop.Token);

        await SendRawAsync(payload, declaredLength);
        Assert.True(await secondary.NotifyPrimaryAsync(["valid"], Timeout));

        Assert.Equal(["valid"], await received.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken));

        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public async Task Notifying_after_the_primary_has_gone_gives_up_after_the_timeout()
    {
        SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(_scope);
        primary.Dispose();

        bool delivered = await secondary.NotifyPrimaryAsync(["anything"], TimeSpan.FromMilliseconds(300));

        Assert.False(delivered);
    }

    [Fact]
    public async Task Only_the_primary_may_listen()
    {
        using SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(_scope);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => secondary.ListenAsync(_ => Task.CompletedTask, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Client_that_connects_and_leaves_without_sending_does_not_block_later_notifications()
    {
        using SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(_scope);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        // 在第一個執行個體開始等待之前就連上又離開
        await SendRawAsync(payload: null, declaredLength: null);

        TaskCompletionSource<IReadOnlyList<string>> received = new();
        Task listening = primary.ListenAsync(
            arguments =>
            {
                received.TrySetResult(arguments);
                return Task.CompletedTask;
            },
            stop.Token);

        // 開始等待之後再來一次
        await SendRawAsync(payload: null, declaredLength: null);
        Assert.True(await secondary.NotifyPrimaryAsync(["valid"], Timeout));
        Assert.Equal(["valid"], await received.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken));

        await stop.CancelAsync();
        await listening;
    }

    [Fact]
    public async Task Scope_stays_taken_while_the_primary_is_handling_notifications()
    {
        using SingleInstanceGuard primary = SingleInstanceGuard.Acquire(_scope);
        using SingleInstanceGuard secondary = SingleInstanceGuard.Acquire(_scope);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task listening = primary.ListenAsync(_ => Task.CompletedTask, stop.Token);

        for (int i = 0; i < 20; i++)
        {
            Assert.True(await secondary.NotifyPrimaryAsync([i.ToString(System.Globalization.CultureInfo.InvariantCulture)], Timeout));
            using SingleInstanceGuard intruder = SingleInstanceGuard.Acquire(_scope);
            Assert.False(intruder.IsPrimary, $"A new instance became primary after notification {i}.");
        }

        await stop.CancelAsync();
        await listening;
    }

    /// <summary>
    /// 以與產品相同的方式算出管道名稱並直接寫入位元組，模擬同一位使用者的其他程式送來不合規格的資料。
    /// <paramref name="payload"/> 為 <see langword="null"/> 時連上後什麼都不送就離開；
    /// <paramref name="declaredLength"/> 為 <see langword="null"/> 時送出與內容相符的長度。
    /// </summary>
    private async Task SendRawAsync(string? payload, int? declaredLength)
    {
        byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(_scope.ToUpperInvariant()));
        string name = "MailDesk-" + Convert.ToHexString(hash, 0, 16);
        await using System.IO.Pipes.NamedPipeClientStream client = new(
            ".",
            name,
            System.IO.Pipes.PipeDirection.InOut,
            System.IO.Pipes.PipeOptions.Asynchronous | System.IO.Pipes.PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(Timeout, TestContext.Current.CancellationToken);
        if (payload is null)
        {
            return;
        }

        byte[] body = System.Text.Encoding.UTF8.GetBytes(payload);
        byte[] header = new byte[sizeof(int)];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(header, declaredLength ?? body.Length);
        try
        {
            await client.WriteAsync(header, TestContext.Current.CancellationToken);
            await client.WriteAsync(body, TestContext.Current.CancellationToken);
        }
        catch (IOException)
        {
            // 對方一看到不合規格的資料就可能關閉連線
        }
    }
}
