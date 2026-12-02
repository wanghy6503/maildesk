using System.Windows.Threading;

namespace MailDesk.Desktop.Shell;

/// <summary>
/// 觀察 ViewModel 最近一次的讀取工作。ViewModel 自己不等待這些工作，失敗會變成沒有人觀察的例外；
/// 這裡在工作失敗時通知外殼，同一個工作只通知一次。
/// </summary>
internal sealed class TaskWatcher(Dispatcher dispatcher, Action<Exception> onFailed)
{
    private Task? _observed;

    public void Watch(Task task)
    {
        if (ReferenceEquals(_observed, task) || task.IsCompletedSuccessfully)
        {
            return;
        }

        _observed = task;
        _ = task.ContinueWith(
            failed => dispatcher.BeginInvoke(() => onFailed(failed.Exception!.GetBaseException())),
            CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted,
            TaskScheduler.Default);
    }
}
