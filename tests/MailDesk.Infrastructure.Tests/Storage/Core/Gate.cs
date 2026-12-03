using MailDesk.Infrastructure.Storage;

namespace MailDesk.Infrastructure.Tests.Storage.Core;

/// <summary>
/// 讓寫入者執行緒停在一個請求中、直到測試放行的閘門。測試因此能確定哪些請求在寫入者忙碌時排入，
/// 不必以睡眠的時間猜測。等待有上限，測試失敗而沒有放行時寫入者不會永遠卡住。
/// </summary>
internal sealed class Gate
{
    private readonly object _lock = new();
    private bool _open;

    public void Open()
    {
        lock (_lock)
        {
            _open = true;
            Monitor.PulseAll(_lock);
        }
    }

    public void Wait()
    {
        lock (_lock)
        {
            while (!_open)
            {
                if (!Monitor.Wait(_lock, StorageScratch.Timeout))
                {
                    throw new TimeoutException("The test never opened the gate.");
                }
            }
        }
    }

    /// <summary>排入一個停在閘門上的請求，等它真的開始執行後才返回。</summary>
    /// <returns>被擋住的請求；放行後完成。</returns>
    public async Task<Task> HoldAsync(IStorageWriter writer)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task held = writer.ExecuteAsync(
            WritePriority.Interactive,
            ChangeOrigin.LocalAction,
            _ =>
            {
                started.SetResult();
                Wait();
            },
            TestContext.Current.CancellationToken);
        await started.Task.WaitAsync(StorageScratch.Timeout, TestContext.Current.CancellationToken);
        return held;
    }
}
