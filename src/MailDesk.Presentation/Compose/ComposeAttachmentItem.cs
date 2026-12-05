using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Compose;
using MailDesk.Core.Compose.Drafts;

namespace MailDesk.Presentation.Compose;

/// <summary>
/// 附件清單的一個項目（內嵌圖片不在清單中）：名稱、大小、狀態；加入中顯示進行中，失敗時顯示原因與重試，任何時候都可以移除。
/// </summary>
public sealed class ComposeAttachmentItem
{
    private static readonly string[] SizeKeys = ["Size.Bytes", "Size.KB", "Size.MB", "Size.GB"];

    internal ComposeAttachmentItem(DraftAttachment attachment, Func<long, Task> remove, Func<long, Task> retry)
    {
        Attachment = attachment;
        RemoveCommand = new AsyncRelayCommand(() => remove(attachment.Id));
        RetryCommand = new AsyncRelayCommand(() => retry(attachment.Id), () => attachment.CanRetry);
    }

    /// <summary>附件的狀態（加入、完成、失敗時整個項目換成新的）。</summary>
    public DraftAttachment Attachment { get; }

    public long Id => Attachment.Id;

    public string FileName => Attachment.FileName;

    /// <summary>已格式化的大小；失敗而且不知道大小時是空字串。</summary>
    public string SizeText => Attachment.Size <= 0 && IsFailed ? string.Empty : FormatSize(Attachment.Size);

    public bool IsAdding => Attachment.State == DraftAttachmentState.Adding;

    public bool IsReady => Attachment.State == DraftAttachmentState.Ready;

    public bool IsFailed => Attachment.State == DraftAttachmentState.Failed;

    /// <summary>失敗時可以重新嘗試。</summary>
    public bool CanRetry => IsFailed && Attachment.CanRetry;

    /// <summary>狀態的說明：加入中、失敗的原因；就緒時是空字串。</summary>
    public string StatusText => Attachment.State switch
    {
        DraftAttachmentState.Adding => ComposeStrings.Table["Attachment.Adding"],
        DraftAttachmentState.Failed => ComposeStrings.Table["Attachment.Failed." + (Attachment.Failure ?? DraftAttachmentFailure.ReadFailed)],
        _ => string.Empty,
    };

    /// <summary>移除這個附件。</summary>
    public IAsyncRelayCommand RemoveCommand { get; }

    /// <summary>重新嘗試失敗的附件。</summary>
    public IAsyncRelayCommand RetryCommand { get; }

    /// <summary>以 1024 為單位格式化位元組數。</summary>
    public static string FormatSize(long bytes)
    {
        double value = Math.Max(bytes, 0);
        int unit = 0;
        while (value >= 1024 && unit < SizeKeys.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        object shown = unit == 0 ? Math.Max(bytes, 0) : Math.Round(value, value < 10 ? 1 : 0).ToString(CultureInfo.CurrentCulture);
        return ComposeStrings.Table.Format(SizeKeys[unit], shown);
    }
}
