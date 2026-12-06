using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;
using MailDesk.Core.Reading;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Reading.Links;
using MailDesk.Presentation.Reading.Safety;
using MailDesk.Presentation.Tests.Feedback;
using MailDesk.Presentation.Tests.Shell;

namespace MailDesk.Presentation.Tests.Reading.Safety;

/// <summary>記下每次送出的一鍵退訂；結果由測試指定，或等測試完成 <see cref="Pending"/>。</summary>
internal sealed class FakeOneClickUnsubscriber : IOneClickUnsubscriber
{
    public List<Uri> Sent { get; } = [];

    public OneClickUnsubscribeResult Result { get; set; } = new(OneClickUnsubscribeOutcome.Succeeded, 200);

    /// <summary>設定時，送出之後等它完成才回傳。</summary>
    public TaskCompletionSource<OneClickUnsubscribeResult>? Pending { get; set; }

    public async Task<OneClickUnsubscribeResult> UnsubscribeAsync(Uri target, CancellationToken cancellationToken = default)
    {
        Sent.Add(target);
        return Pending is { } pending ? await pending.Task.WaitAsync(cancellationToken) : Result;
    }
}

/// <summary>記下每次以 <c>mailto:</c> 開啟的新信與它的帳號；其他入口不使用。</summary>
internal sealed class RecordingNewMessageLauncher : IComposeLauncher
{
    public List<(AccountId? Account, MailtoMessage? Mailto)> NewMessages { get; } = [];

    public bool Succeeds { get; set; } = true;

    public Task<bool> OpenDraftAsync(DraftId draft, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> StartFromMessageAsync(MessageId source, DraftKind kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();

    public Task<bool> NewMessageAsync(AccountId? viewAccount, MailtoMessage? mailto = null, CancellationToken cancellationToken = default)
    {
        NewMessages.Add((viewAccount, mailto));
        return Task.FromResult(Succeeds);
    }
}

internal sealed class RecordingLinkOpener : IExternalLinkOpener
{
    public List<Uri> Opened { get; } = [];

    public bool TryOpen(Uri address)
    {
        Opened.Add(address);
        return true;
    }
}

internal sealed class RecordingTextClipboard : ITextClipboard
{
    public List<string> Texts { get; } = [];

    public bool TrySetText(string text)
    {
        Texts.Add(text);
        return true;
    }
}

/// <summary>退訂的執行者與它所有的替身：確認對話框、短暫通知、連結確認、一鍵退訂與開啟新信。</summary>
internal sealed class UnsubscribeHarness
{
    public UnsubscribeHarness(bool oneClick = true, bool composer = true)
    {
        Toasts = FeedbackTest.Create(() => new ToastService(new FakeTime(), new RecordingAnnouncer()));
        var confirmations = new ConfirmationService(Presenter);
        Links = new LinkConfirmation(confirmations, Opener, Clipboard, new TrustedLinkDomains(new InMemorySettingsStore()));
        Actions = new UnsubscribeActions(confirmations, Toasts, Links, oneClick ? OneClick : null, composer ? () => Launcher : null);
    }

    public RecordingConfirmationPresenter Presenter { get; } = new();

    public RecordingLinkOpener Opener { get; } = new();

    public RecordingTextClipboard Clipboard { get; } = new();

    public FakeOneClickUnsubscriber OneClick { get; } = new();

    public RecordingNewMessageLauncher Launcher { get; } = new();

    public ToastService Toasts { get; }

    public LinkConfirmation Links { get; }

    public UnsubscribeActions Actions { get; }

    /// <summary>回答最後一個顯示的確認對話框。</summary>
    public void Answer(ConfirmationChoice choice, bool dontAskAgain = false) =>
        Presenter.Shown.Last().Result.SetResult(new ConfirmationResult(choice, dontAskAgain));
}
