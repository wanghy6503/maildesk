using MailDesk.DesignSystem.Feedback;
using MailDesk.Presentation.Feedback;

namespace MailDesk.Desktop.Shell;

/// <summary>以視窗自己的對話框容器顯示確認對話框；主視窗與獨立閱讀視窗共用同一套對應。</summary>
internal static class DialogConfirmations
{
    public static async Task<ConfirmationResult> ShowAsync(DialogHost host, ConfirmationDialog dialog)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(dialog);
        DialogOutcome outcome = await host.ShowAsync(new ConfirmationContent(
            dialog.Title,
            dialog.Message,
            dialog.PrimaryText,
            dialog.CancelText)
        {
            IsDestructive = dialog.IsDestructive,
            SecondaryText = dialog.SecondaryText,
            CheckBoxText = dialog.DontAskAgainText,
            DefaultButton = dialog.DefaultChoice switch
            {
                ConfirmationChoice.Primary => DialogButton.Primary,
                ConfirmationChoice.Secondary => DialogButton.Secondary,
                _ => DialogButton.Cancel,
            },
        });

        return new ConfirmationResult(
            outcome.Button switch
            {
                DialogButton.Primary => ConfirmationChoice.Primary,
                DialogButton.Secondary => ConfirmationChoice.Secondary,
                _ => ConfirmationChoice.Cancel,
            },
            outcome.IsChecked);
    }
}
