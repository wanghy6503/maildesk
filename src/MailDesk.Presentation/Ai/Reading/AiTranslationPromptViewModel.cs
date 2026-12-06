using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Reading;
using MailDesk.Core.Compose;
using MailDesk.Core.Mailbox;

namespace MailDesk.Presentation.Ai.Reading;

/// <summary>使用者按下翻譯的提示：要翻譯的郵件。</summary>
public sealed class AiTranslateRequestedEventArgs(MessageId message) : EventArgs
{
    public MessageId Message { get; } = message;
}

/// <summary>
/// 翻譯的提示：「這封郵件看起來是英文，要翻譯嗎？」與「不再提示這種語言」。面板與閱讀區的精簡卡片共用同一個。
/// 按下才執行（<see cref="TranslateRequested"/>），不會自動送出任何內容。
/// </summary>
/// <remarks>
/// <para>
/// 對象是目前的討論串中最後一封不是自己寄出的郵件（草稿不算）。語言以本機的文字偵測判斷（<see cref="AiLanguageDetector"/>），
/// 依據是郵件的摘要（內文開頭的文字，新內容在引文之前），不外傳。
/// </para>
/// <para>只能在介面執行緒上使用；設定的改變通知轉到介面執行緒。</para>
/// </remarks>
public sealed partial class AiTranslationPromptViewModel : ObservableObject, IDisposable
{
    private readonly AiReadingServices _services;
    private readonly IAiReadingSource _source;
    private CancellationTokenSource _refresh = new();
    private bool _isVisible;
    private string? _text;
    private MessageId? _message;
    private DetectedLanguage? _language;
    private bool _disposed;

    public AiTranslationPromptViewModel(AiReadingServices services, IAiReadingSource source)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(source);
        _services = services;
        _source = source;
        TranslateCommand = new RelayCommand(Translate, () => IsVisible);
        SuppressCommand = new RelayCommand(Suppress, () => IsVisible);
        _source.Changed += OnSourceChanged;
        _services.Settings.Changed += OnSettingsChanged;
        _services.Availability.Changed += OnAvailabilityChanged;
        Refresh();
    }

    /// <summary>使用者按下「翻譯」；在介面執行緒上引發。</summary>
    public event EventHandler<AiTranslateRequestedEventArgs>? TranslateRequested;

    public bool IsVisible
    {
        get => _isVisible;
        private set
        {
            if (SetProperty(ref _isVisible, value))
            {
                TranslateCommand.NotifyCanExecuteChanged();
                SuppressCommand.NotifyCanExecuteChanged();
            }
        }
    }

    /// <summary>「這封郵件看起來是英文，要翻譯嗎？」；不提示時為 <see langword="null"/>。</summary>
    public string? Text
    {
        get => _text;
        private set => SetProperty(ref _text, value);
    }

    /// <summary>提示的對象；不提示時為 <see langword="null"/>。</summary>
    public MessageId? Message => _message;

    /// <summary>偵測到的語言；不提示時為 <see langword="null"/>。</summary>
    public DetectedLanguage? Language => _language;

    public string TranslateText { get; } = AiReadingStrings.Get("Prompt.Translate");

    public string SuppressText { get; } = AiReadingStrings.Get("Prompt.Suppress");

    public IRelayCommand TranslateCommand { get; }

    public IRelayCommand SuppressCommand { get; }

    /// <summary>最近一次重新判斷；供呼叫端等待。</summary>
    public Task CurrentRefresh { get; private set; } = Task.CompletedTask;

    /// <summary>
    /// 是否提示：AI 已設定、翻譯的提示開啟、偵測得到語言、語言不是介面語言（中文的介面包含簡體中文）、不是自己寄出的郵件，
    /// 而且這種語言不在「不再提示」的清單中。
    /// </summary>
    public static bool ShouldPrompt(DetectedLanguage? detected, bool sentByMe, bool configured, AiFeatureSettings features, AiOutputLanguage interfaceLanguage)
    {
        ArgumentNullException.ThrowIfNull(features);
        ArgumentNullException.ThrowIfNull(interfaceLanguage);
        return configured
            && features.TranslationPrompt
            && !sentByMe
            && detected is { } language
            && !AiReadingText.IsInterfaceLanguage(language, interfaceLanguage)
            && !features.SuppressedTranslationLanguages.Contains(AiLanguageDetector.Code(language), StringComparer.OrdinalIgnoreCase);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _source.Changed -= OnSourceChanged;
        _services.Settings.Changed -= OnSettingsChanged;
        _services.Availability.Changed -= OnAvailabilityChanged;
        _refresh.Cancel();
        _refresh.Dispose();
    }

    private void OnSourceChanged(object? sender, EventArgs e) => Refresh();

    private void OnAvailabilityChanged(object? sender, EventArgs e) => Refresh();

    private void OnSettingsChanged(object? sender, AiSettingsChangedEventArgs e) => _services.Ui.Post(
        _ =>
        {
            if (!_disposed)
            {
                Refresh();
            }
        },
        null);

    private void Refresh()
    {
        _refresh.Cancel();
        _refresh.Dispose();
        _refresh = new CancellationTokenSource();
        CurrentRefresh = RefreshAsync(_source.Thread, _refresh.Token);
    }

    private async Task RefreshAsync(ThreadId? thread, CancellationToken cancellationToken)
    {
        AiFeatureSettings features = _services.Settings.Current.Features;
        if (thread is not { } id || !_services.Availability.IsConfigured || !features.TranslationPrompt)
        {
            Hide();
            return;
        }

        try
        {
            ThreadContent? content = await _services.Threads.GetThreadAsync(id, cancellationToken).ConfigureAwait(true);
            MyAddresses me = MyAddresses.From(await _services.Identities.ListAsync(cancellationToken).ConfigureAwait(true));
            cancellationToken.ThrowIfCancellationRequested();
            ThreadMessage? latest = content?.Messages.LastOrDefault(message => !message.IsDraft && !me.IsMe(message.From));
            DetectedLanguage? detected = latest is null ? null : AiLanguageDetector.Detect(latest.Snippet);
            if (latest is null || !ShouldPrompt(detected, sentByMe: false, _services.Availability.IsConfigured, _services.Settings.Current.Features, AiReadingText.InterfaceLanguage()))
            {
                Hide();
                return;
            }

            _message = latest.Id;
            _language = detected;
            Text = AiReadingStrings.Format("Prompt.Text", AiReadingText.DetectedName(detected!.Value));
            IsVisible = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 來源或設定又改變了：由下一次重新判斷決定
        }
#pragma warning disable CA1031 // 提示只是輔助，讀取失敗時不提示，不影響閱讀
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
            Hide();
        }
    }

    private void Hide()
    {
        _message = null;
        _language = null;
        Text = null;
        IsVisible = false;
    }

    private void Translate()
    {
        if (_message is { } message)
        {
            TranslateRequested?.Invoke(this, new AiTranslateRequestedEventArgs(message));
        }
    }

    private void Suppress()
    {
        if (_language is not { } language)
        {
            return;
        }

        string code = AiLanguageDetector.Code(language);
        AiFeatureSettings features = _services.Settings.Current.Features;
        Hide();
        if (features.SuppressedTranslationLanguages.Contains(code, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        try
        {
            _services.Settings.SetFeatures(features with { SuppressedTranslationLanguages = [.. features.SuppressedTranslationLanguages, code] });
        }
#pragma warning disable CA1031 // 設定寫不進去時記錄；提示已經收起，下次開啟郵件時再提示
        catch (Exception exception)
#pragma warning restore CA1031
        {
            _services.ReportFailure?.Invoke(exception);
        }
    }
}
