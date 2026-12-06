using MailDesk.Core.Mailbox;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Reading;

/// <summary>
/// 討論串標頭的命令：全部展開、全部摺疊、以原色顯示、在新視窗中開啟，以及在討論串中尋找。
/// </summary>
/// <remarks>
/// 在新視窗中開啟的執行交給獨立閱讀視窗：設定 <see cref="OpenInNewWindow"/> 之前，這個命令不做任何事。
/// </remarks>
public sealed class ReadingCommandBindings
{
    private readonly ReadingViewModel _reading;
    private readonly Action<Exception> _onFailure;

    /// <param name="reading">閱讀區的 ViewModel。</param>
    /// <param name="onFailure">命令中的非同步工作失敗時呼叫（例如下載內文時出錯）。</param>
    public ReadingCommandBindings(ReadingViewModel reading, Action<Exception> onFailure)
    {
        ArgumentNullException.ThrowIfNull(reading);
        ArgumentNullException.ThrowIfNull(onFailure);
        _reading = reading;
        _onFailure = onFailure;
    }

    /// <summary>開啟獨立閱讀視窗；還沒有接上時為 <see langword="null"/>，命令不做任何事。</summary>
    public Action<ThreadId>? OpenInNewWindow { get; set; }

    /// <summary>把這些命令綁到登錄表。</summary>
    public void Bind(CommandRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        registry.Bind(CommandIds.ReadingExpandAll, _ => Run(_reading.ExpandAllAsync(CancellationToken.None)));
        registry.Bind(CommandIds.ReadingCollapseAll, _ => _reading.CollapseAll());
        registry.Bind(CommandIds.ReadingOriginalColors, _ => _reading.ToggleOriginalColors());
        registry.Bind(CommandIds.ReadingFind, _ =>
        {
            if (_reading.FindInThread is { } find)
            {
                Run(find.OpenAsync());
            }
        });
        registry.Bind(CommandIds.ReadingOpenInNewWindow, target =>
        {
            if (OpenInNewWindow is { } open && target?.Items is [ThreadId thread, ..])
            {
                open(thread);
            }
        });
    }

    private void Run(Task work) => _ = Observe(work);

    private async Task Observe(Task work)
    {
        try
        {
            await work;
        }
        catch (OperationCanceledException)
        {
            // 討論串已經換掉
        }
#pragma warning disable CA1031 // 命令不得因為背景工作失敗而讓應用程式結束；失敗交給呼叫端回報
        catch (Exception exception)
        {
            _onFailure(exception);
        }
#pragma warning restore CA1031
    }
}
