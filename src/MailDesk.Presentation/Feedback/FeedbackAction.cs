namespace MailDesk.Presentation.Feedback;

/// <summary>
/// 通知上的一個動作，例如「復原」或「重新登入」。
/// </summary>
/// <remarks>
/// 動作失敗時例外交給 <c>onFailed</c>：發布通知的一方知道失敗代表什麼、該怎麼告訴使用者，
/// 通知本身不吞掉例外，也不自己顯示錯誤。
/// </remarks>
public sealed class FeedbackAction
{
    private readonly Func<Task> _run;
    private readonly Action<Exception> _onFailed;

    public FeedbackAction(string label, Func<Task> run, Action<Exception> onFailed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(onFailed);
        Label = label;
        _run = run;
        _onFailed = onFailed;
    }

    /// <summary>按鈕上的文字；以動詞說明結果。</summary>
    public string Label { get; }

    /// <summary>執行動作。不論成功或失敗都先執行 <paramref name="completed"/>，失敗時再把例外交給失敗的處理方式。</summary>
    internal async Task RunAsync(Action completed)
    {
        Exception? failure = null;
        try
        {
            await _run();
        }
        catch (Exception exception)
        {
            failure = exception;
        }

        completed();
        if (failure is not null)
        {
            _onFailed(failure);
        }
    }
}
