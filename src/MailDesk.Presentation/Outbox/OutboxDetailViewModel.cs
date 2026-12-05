using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Sending;

namespace MailDesk.Presentation.Outbox;

/// <summary>待寄匣詳細區的一個動作按鈕。</summary>
public sealed class OutboxActionViewModel
{
    internal OutboxActionViewModel(SubmissionAction action, Func<SubmissionAction, Task> execute)
    {
        Action = action;
        Label = OutboxText.ActionLabel(action);
        AutomationId = "MailDesk.Outbox.Action." + action;
        Command = new AsyncRelayCommand(() => execute(action));
    }

    public SubmissionAction Action { get; }

    public string Label { get; }

    /// <summary>介面自動化的識別碼，例如 <c>MailDesk.Outbox.Action.Resend</c>。</summary>
    public string AutomationId { get; }

    /// <summary>執行動作；需要確認的動作先顯示對話框，結果以短暫通知說明。</summary>
    public IAsyncRelayCommand Command { get; }

    public override string ToString() => Label;
}

/// <summary>
/// 待寄匣選取一列時的詳細區：主旨、收件者、帳號，提交與寄件副本各一行（狀態與說明），以及讀取模型列出的合法動作。
/// 同一筆寄送的詳細區在重新讀取之間沿用，動作相同時按鈕也沿用，鍵盤焦點不會因為其他寄送的改變而遺失。
/// </summary>
public sealed class OutboxDetailViewModel : ObservableObject
{
    private readonly Func<SubmissionAction, Task> _execute;
    private string _subject = string.Empty;
    private string _recipients = string.Empty;
    private string _account = string.Empty;
    private string _submissionState = string.Empty;
    private IReadOnlyList<string> _submissionLines = [];
    private string _copyState = string.Empty;
    private IReadOnlyList<string> _copyLines = [];

    internal OutboxDetailViewModel(SubmissionId id, Func<SubmissionId, SubmissionAction, Task> execute)
    {
        Id = id;
        _execute = action => execute(id, action);
    }

    public SubmissionId Id { get; }

    public string Subject
    {
        get => _subject;
        private set => SetProperty(ref _subject, value);
    }

    /// <summary>所有收件者（含副本與密件副本）。</summary>
    public string Recipients
    {
        get => _recipients;
        private set => SetProperty(ref _recipients, value);
    }

    public string Account
    {
        get => _account;
        private set => SetProperty(ref _account, value);
    }

    public string SubmissionTitle { get; } = OutboxStrings.Get("Detail.Submission");

    /// <summary>提交的狀態文字（與清單的狀態文字相同）。</summary>
    public string SubmissionState
    {
        get => _submissionState;
        private set => SetProperty(ref _submissionState, value);
    }

    /// <summary>提交的說明：結果不明與核對的進度、原因的說明、重試、最後的錯誤、被拒的收件者、伺服器的回應。</summary>
    public IReadOnlyList<string> SubmissionLines
    {
        get => _submissionLines;
        private set
        {
            if (SetProperty(ref _submissionLines, value))
            {
                OnPropertyChanged(nameof(SubmissionDetails));
            }
        }
    }

    /// <summary>提交的說明，每一項一行；介面以一段文字顯示，輔助技術一次讀出。</summary>
    public string SubmissionDetails => string.Join(Environment.NewLine, _submissionLines);

    public string CopyTitle { get; } = OutboxStrings.Get("Detail.Copy");

    /// <summary>寄件副本的狀態文字。</summary>
    public string CopyState
    {
        get => _copyState;
        private set => SetProperty(ref _copyState, value);
    }

    /// <summary>寄件副本的說明：最後的錯誤與重試副本的說明。</summary>
    public IReadOnlyList<string> CopyLines
    {
        get => _copyLines;
        private set
        {
            if (SetProperty(ref _copyLines, value))
            {
                OnPropertyChanged(nameof(CopyDetails));
            }
        }
    }

    /// <summary>寄件副本的說明，每一項一行。</summary>
    public string CopyDetails => string.Join(Environment.NewLine, _copyLines);

    /// <summary>現在合法的動作，依讀取模型列出的順序；不合法的動作不在其中。</summary>
    public ObservableCollection<OutboxActionViewModel> Actions { get; } = [];

    /// <summary>輔助技術的群組名稱。</summary>
    public string ActionsName { get; } = OutboxStrings.Get("Actions.Name");

    internal void Update(OutboxEntry entry, string account, string status, IReadOnlyList<string> submissionLines, IReadOnlyList<SubmissionAction> actions)
    {
        Subject = OutboxText.Subject(entry);
        Recipients = OutboxStrings.Format("Detail.Recipients", OutboxText.AllRecipients(entry));
        Account = OutboxStrings.Format("Detail.Account", account);
        SubmissionState = status;
        if (!SubmissionLines.SequenceEqual(submissionLines))
        {
            SubmissionLines = submissionLines;
        }

        CopyState = OutboxText.CopyState(entry.Copy.State);
        IReadOnlyList<string> copyLines = OutboxText.CopyLines(entry.Copy);
        if (!CopyLines.SequenceEqual(copyLines))
        {
            CopyLines = copyLines;
        }

        if (!Actions.Select(item => item.Action).SequenceEqual(actions))
        {
            Actions.Clear();
            foreach (SubmissionAction action in actions)
            {
                Actions.Add(new OutboxActionViewModel(action, _execute));
            }
        }
    }

    internal void SetStatus(string status) => SubmissionState = status;
}
