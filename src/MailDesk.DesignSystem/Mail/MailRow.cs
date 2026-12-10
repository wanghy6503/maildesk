using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Media;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.DesignSystem.Mail;

public enum MailRowLayout
{
    /// <summary>複合版型，標準密度：頭像加三行。</summary>
    ThreeLine,

    /// <summary>複合版型，緊密密度：兩行，不顯示頭像。</summary>
    TwoLine,

    /// <summary>單行版型：清單夠寬時使用。</summary>
    SingleLine,
}

/// <summary>
/// 郵件清單的一列。純粹的介面元件：所有內容與狀態都由呼叫端以屬性提供，元件不保存選取狀態；
/// 勾選方塊的點擊以 <see cref="SelectionToggleRequestedEvent"/> 通知呼叫端，快速動作執行各自項目的命令。
/// </summary>
/// <remarks>
/// <para>版型由元件目前可用的寬度決定（門檻是版面 token <c>Md.Layout.MailRowWideLayoutMinWidth</c>）：
/// 達到門檻時是單行版型，否則是複合版型；複合版型在標準密度是三行、在緊密密度是兩行。</para>
/// <para>放在啟用虛擬化與容器回收的清單中時，外觀完全由屬性決定：元件不在自己身上保存任何由資料產生的狀態，
/// 容器換成另一筆資料後不會殘留前一筆的外觀。樣板不使用陰影、模糊、透明度遮罩與動畫。</para>
/// <para>只有前導項目是 Tab 鍵的停駐點，清單因此只佔一個停駐點；鍵盤焦點框在列取得鍵盤焦點時顯示。</para>
/// </remarks>
public sealed class MailRow : Control
{
    public static readonly DependencyProperty SenderProperty = Register<string?>(nameof(Sender), null);

    public static readonly DependencyProperty SubjectProperty = Register<string?>(nameof(Subject), null, OnSubjectChanged);

    /// <summary>摘要；內文尚未下載時為空白，不以其他文字代替。</summary>
    public static readonly DependencyProperty PreviewProperty = Register<string?>(nameof(Preview), null, OnPreviewChanged);

    /// <summary>顯示在列上的時間，例如「下午 2:32」。</summary>
    public static readonly DependencyProperty TimeTextProperty = Register<string?>(nameof(TimeText), null);

    /// <summary>完整的日期時間，顯示在工具提示並由輔助名稱讀出。</summary>
    public static readonly DependencyProperty TimeFullTextProperty = Register<string?>(nameof(TimeFullText), null);

    public static readonly DependencyProperty IsUnreadProperty = Register(nameof(IsUnread), false);

    /// <summary>討論串的郵件數；超過一封時顯示。</summary>
    public static readonly DependencyProperty ThreadCountProperty = Register(nameof(ThreadCount), 1, OnThreadCountChanged);

    public static readonly DependencyProperty HasAttachmentProperty = Register(nameof(HasAttachment), false);

    public static readonly DependencyProperty IsStarredProperty = Register(nameof(IsStarred), false);

    public static readonly DependencyProperty IsPendingSyncProperty = Register(nameof(IsPendingSync), false);

    /// <summary>
    /// 待同步圖示的說明，例如變更還沒送到伺服器與帳號目前的狀態；空白時使用一般的「待同步」。
    /// 工具提示、圖示的輔助名稱與列的輔助名稱都用它。
    /// </summary>
    public static readonly DependencyProperty PendingSyncTextProperty = Register<string?>(nameof(PendingSyncText), null);

    public static readonly DependencyProperty NeedsAttentionProperty = Register(nameof(NeedsAttention), false);

    public static readonly DependencyProperty HasDraftProperty = Register(nameof(HasDraft), false);

    /// <summary>討論串含有草稿的衝突副本；列上標示「衝突的版本」。</summary>
    public static readonly DependencyProperty HasConflictDraftProperty = Register(nameof(HasConflictDraft), false);

    /// <summary>討論串稍後處理中；列上顯示時鐘圖示，說明取自 <see cref="SnoozedText"/>。</summary>
    public static readonly DependencyProperty IsSnoozedProperty = Register(nameof(IsSnoozed), false);

    /// <summary>稍後處理中的說明（含喚回時間）；圖示的工具提示、輔助名稱與列的輔助名稱都用它。</summary>
    public static readonly DependencyProperty SnoozedTextProperty = Register<string?>(nameof(SnoozedText), null);

    /// <summary>
    /// 智慧整理的一句話重點（呼叫端只提供已有的結果）；有值時取代摘要的位置，狀態圖示中另有 AI 的標記，工具提示是重點本身。
    /// </summary>
    public static readonly DependencyProperty GistProperty = Register<string?>(nameof(Gist), null, OnGistChanged);

    /// <summary>「可能需要處理」的提示文字；有值時顯示提示圖示，圖示的工具提示、輔助名稱與列的輔助名稱都用它。</summary>
    public static readonly DependencyProperty TriageHintProperty = Register<string?>(nameof(TriageHint), null, OnTriageHintChanged);

    /// <summary>帳號名稱；只在檢視包含多個帳號時提供，空白時不顯示帳號標記也不讀出帳號。</summary>
    public static readonly DependencyProperty AccountNameProperty = Register<string?>(nameof(AccountName), null, OnAccountNameChanged);

    public static readonly DependencyProperty AccountIdentityProperty = DependencyProperty.Register(
        nameof(AccountIdentity), typeof(int), typeof(MailRow), new PropertyMetadata(1), IdentityColors.IsValid);

    public static readonly DependencyProperty AvatarNameProperty = Register<string?>(nameof(AvatarName), null);

    public static readonly DependencyProperty AvatarAddressProperty = Register<string?>(nameof(AvatarAddress), null);

    public static readonly DependencyProperty AvatarImageProperty = Register<ImageSource?>(nameof(AvatarImage), null);

    public static readonly DependencyProperty AvatarIdentityProperty = DependencyProperty.Register(
        nameof(AvatarIdentity), typeof(int), typeof(MailRow), new PropertyMetadata(IdentityColors.Neutral), IdentityColors.IsValid);

    public static readonly DependencyProperty IsSelectedProperty = Register(nameof(IsSelected), false, OnIsSelectedChanged);

    /// <summary>是否為前導項目；只有前導項目是 Tab 鍵的停駐點。</summary>
    public static readonly DependencyProperty IsLeadProperty = Register(nameof(IsLead), false);

    /// <summary>所在的區域是否擁有鍵盤焦點；決定選取底色是有焦點或沒有焦點的樣子。</summary>
    public static readonly DependencyProperty IsRegionFocusedProperty = Register(nameof(IsRegionFocused), false);

    /// <summary>是否固定顯示勾選方塊（有多選時）；沒有時只在滑過時顯示。單行版型一律顯示。</summary>
    public static readonly DependencyProperty ShowCheckBoxProperty = Register(nameof(ShowCheckBox), false);

    /// <summary>滑過時、以及清單擁有焦點時的前導項目上顯示的快速動作，最多四個；作用在這一列，不是作用在選取。</summary>
    public static readonly DependencyProperty QuickActionsProperty = DependencyProperty.Register(
        nameof(QuickActions),
        typeof(IReadOnlyList<CommandItem>),
        typeof(MailRow),
        new PropertyMetadata(null, OnQuickActionsChanged),
        value => value is null or IReadOnlyList<CommandItem> { Count: <= MaxQuickActions });

    /// <summary>
    /// 呼叫端組好的完整輔助名稱。有提供時輔助技術讀它；沒有時由元件依自己的屬性組成。
    /// 外殼的列 ViewModel 已有在地化的完整名稱時使用，避免兩邊各自組成而不一致。
    /// </summary>
    public static readonly DependencyProperty AccessibleNameProperty = Register<string?>(nameof(AccessibleName), null);

    /// <summary>
    /// 要在主旨與摘要中以強調樣式標示的詞（搜尋結果的文字詞項）；空白或沒有時不標示。
    /// 比對不分全形半形與大小寫（<see cref="TextHighlight"/>）。
    /// </summary>
    public static readonly DependencyProperty HighlightTermsProperty = Register<IReadOnlyList<string>?>(nameof(HighlightTerms), null);

    public static readonly RoutedEvent SelectionToggleRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(SelectionToggleRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailRow));

    /// <summary>輔助技術叫用這一列（清單項目的預設動作）；呼叫端把它當成只選取這一列再開啟。</summary>
    public static readonly RoutedEvent OpenRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(OpenRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailRow));

    /// <summary>輔助技術要求「只選取這一列」（取代原本的選取，不是加入）；呼叫端只改變選取，不開啟。</summary>
    public static readonly RoutedEvent SelectRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(SelectRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(MailRow));

    private static readonly DependencyPropertyKey LayoutKey = DependencyProperty.RegisterReadOnly(
        nameof(Layout), typeof(MailRowLayout), typeof(MailRow), new PropertyMetadata(MailRowLayout.ThreeLine));

    public static readonly DependencyProperty LayoutProperty = LayoutKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasSubjectKey = RegisterReadOnly(nameof(HasSubject));

    public static readonly DependencyProperty HasSubjectProperty = HasSubjectKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasPreviewKey = RegisterReadOnly(nameof(HasPreview));

    public static readonly DependencyProperty HasPreviewProperty = HasPreviewKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasGistKey = RegisterReadOnly(nameof(HasGist));

    public static readonly DependencyProperty HasGistProperty = HasGistKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasTriageHintKey = RegisterReadOnly(nameof(HasTriageHint));

    public static readonly DependencyProperty HasTriageHintProperty = HasTriageHintKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasAccountKey = RegisterReadOnly(nameof(HasAccount));

    public static readonly DependencyProperty HasAccountProperty = HasAccountKey.DependencyProperty;

    private static readonly DependencyPropertyKey HasQuickActionsKey = RegisterReadOnly(nameof(HasQuickActions));

    public static readonly DependencyProperty HasQuickActionsProperty = HasQuickActionsKey.DependencyProperty;

    private static readonly DependencyPropertyKey ThreadCountTextKey = DependencyProperty.RegisterReadOnly(
        nameof(ThreadCountText), typeof(string), typeof(MailRow), new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty ThreadCountTextProperty = ThreadCountTextKey.DependencyProperty;

    private static readonly DependencyPropertyKey IsOnHighlightKey = RegisterReadOnly(nameof(IsOnHighlight));

    /// <summary>高對比主題中列的底色是 Highlight（已選取或滑過）；此時所有文字與圖示改用 HighlightText。</summary>
    public static readonly DependencyProperty IsOnHighlightProperty = IsOnHighlightKey.DependencyProperty;

    // 隨版面與密度改變的 token。以資源參考保存在元件上，版型與內距跟著主題服務的切換即時更新
    private static readonly DependencyProperty WideLayoutMinWidthProperty = DependencyProperty.Register(
        "WideLayoutMinWidth", typeof(double), typeof(MailRow), new PropertyMetadata(double.PositiveInfinity, OnLayoutTokenChanged));

    private static readonly DependencyProperty CompositeMinHeightProperty = DependencyProperty.Register(
        "CompositeMinHeight", typeof(double), typeof(MailRow), new PropertyMetadata(0d, OnLayoutTokenChanged));

    private static readonly DependencyProperty PaddingVerticalProperty = DependencyProperty.Register(
        "PaddingVertical", typeof(double), typeof(MailRow), new PropertyMetadata(0d, OnPaddingTokenChanged));

    private static readonly DependencyProperty PaddingHorizontalProperty = DependencyProperty.Register(
        "PaddingHorizontal", typeof(double), typeof(MailRow), new PropertyMetadata(0d, OnPaddingTokenChanged));

    private const int MaxQuickActions = 4;

    // 密度不是元件的屬性：生效中的複合版型列高低於標準密度的值時，就是緊密密度
    private static readonly double StandardCompositeHeight = DesignTokens.Default.Density("Standard").Values
        .Single(value => value.Name == "MailRowHeight").Value;

    private double _availableWidth = double.PositiveInfinity;

    public MailRow()
    {
        SetResourceReference(WideLayoutMinWidthProperty, "Md.Layout.MailRowWideLayoutMinWidth");
        SetResourceReference(CompositeMinHeightProperty, "Md.Density.MailRowHeight");
        SetResourceReference(PaddingVerticalProperty, "Md.Density.MailRowPaddingVertical");
        SetResourceReference(PaddingHorizontalProperty, "Md.Density.MailRowPaddingHorizontal");
    }

    public event RoutedEventHandler SelectionToggleRequested
    {
        add => AddHandler(SelectionToggleRequestedEvent, value);
        remove => RemoveHandler(SelectionToggleRequestedEvent, value);
    }

    public event RoutedEventHandler OpenRequested
    {
        add => AddHandler(OpenRequestedEvent, value);
        remove => RemoveHandler(OpenRequestedEvent, value);
    }

    public event RoutedEventHandler SelectRequested
    {
        add => AddHandler(SelectRequestedEvent, value);
        remove => RemoveHandler(SelectRequestedEvent, value);
    }

    public string? Sender { get => (string?)GetValue(SenderProperty); set => SetValue(SenderProperty, value); }

    public string? Subject { get => (string?)GetValue(SubjectProperty); set => SetValue(SubjectProperty, value); }

    public string? Preview { get => (string?)GetValue(PreviewProperty); set => SetValue(PreviewProperty, value); }

    public string? TimeText { get => (string?)GetValue(TimeTextProperty); set => SetValue(TimeTextProperty, value); }

    public string? TimeFullText { get => (string?)GetValue(TimeFullTextProperty); set => SetValue(TimeFullTextProperty, value); }

    public bool IsUnread { get => (bool)GetValue(IsUnreadProperty); set => SetValue(IsUnreadProperty, value); }

    public int ThreadCount { get => (int)GetValue(ThreadCountProperty); set => SetValue(ThreadCountProperty, value); }

    public bool HasAttachment { get => (bool)GetValue(HasAttachmentProperty); set => SetValue(HasAttachmentProperty, value); }

    public bool IsStarred { get => (bool)GetValue(IsStarredProperty); set => SetValue(IsStarredProperty, value); }

    public bool IsPendingSync { get => (bool)GetValue(IsPendingSyncProperty); set => SetValue(IsPendingSyncProperty, value); }

    public string? PendingSyncText { get => (string?)GetValue(PendingSyncTextProperty); set => SetValue(PendingSyncTextProperty, value); }

    public bool NeedsAttention { get => (bool)GetValue(NeedsAttentionProperty); set => SetValue(NeedsAttentionProperty, value); }

    public bool HasDraft { get => (bool)GetValue(HasDraftProperty); set => SetValue(HasDraftProperty, value); }

    public bool HasConflictDraft { get => (bool)GetValue(HasConflictDraftProperty); set => SetValue(HasConflictDraftProperty, value); }

    public bool IsSnoozed { get => (bool)GetValue(IsSnoozedProperty); set => SetValue(IsSnoozedProperty, value); }

    public string? SnoozedText { get => (string?)GetValue(SnoozedTextProperty); set => SetValue(SnoozedTextProperty, value); }

    public string? Gist { get => (string?)GetValue(GistProperty); set => SetValue(GistProperty, value); }

    public string? TriageHint { get => (string?)GetValue(TriageHintProperty); set => SetValue(TriageHintProperty, value); }

    public string? AccountName { get => (string?)GetValue(AccountNameProperty); set => SetValue(AccountNameProperty, value); }

    public int AccountIdentity { get => (int)GetValue(AccountIdentityProperty); set => SetValue(AccountIdentityProperty, value); }

    public string? AvatarName { get => (string?)GetValue(AvatarNameProperty); set => SetValue(AvatarNameProperty, value); }

    public string? AvatarAddress { get => (string?)GetValue(AvatarAddressProperty); set => SetValue(AvatarAddressProperty, value); }

    public ImageSource? AvatarImage { get => (ImageSource?)GetValue(AvatarImageProperty); set => SetValue(AvatarImageProperty, value); }

    public int AvatarIdentity { get => (int)GetValue(AvatarIdentityProperty); set => SetValue(AvatarIdentityProperty, value); }

    public bool IsSelected { get => (bool)GetValue(IsSelectedProperty); set => SetValue(IsSelectedProperty, value); }

    public bool IsLead { get => (bool)GetValue(IsLeadProperty); set => SetValue(IsLeadProperty, value); }

    public bool IsRegionFocused { get => (bool)GetValue(IsRegionFocusedProperty); set => SetValue(IsRegionFocusedProperty, value); }

    public bool ShowCheckBox { get => (bool)GetValue(ShowCheckBoxProperty); set => SetValue(ShowCheckBoxProperty, value); }

    public IReadOnlyList<CommandItem>? QuickActions
    {
        get => (IReadOnlyList<CommandItem>?)GetValue(QuickActionsProperty);
        set => SetValue(QuickActionsProperty, value);
    }

    public string? AccessibleName { get => (string?)GetValue(AccessibleNameProperty); set => SetValue(AccessibleNameProperty, value); }

    public IReadOnlyList<string>? HighlightTerms
    {
        get => (IReadOnlyList<string>?)GetValue(HighlightTermsProperty);
        set => SetValue(HighlightTermsProperty, value);
    }

    public MailRowLayout Layout => (MailRowLayout)GetValue(LayoutProperty);

    public bool HasSubject => (bool)GetValue(HasSubjectProperty);

    public bool HasPreview => (bool)GetValue(HasPreviewProperty);

    public bool HasGist => (bool)GetValue(HasGistProperty);

    public bool HasTriageHint => (bool)GetValue(HasTriageHintProperty);

    public bool HasAccount => (bool)GetValue(HasAccountProperty);

    public bool HasQuickActions => (bool)GetValue(HasQuickActionsProperty);

    /// <summary>討論串數量的顯示文字；一封時是空字串。</summary>
    public string ThreadCountText => (string)GetValue(ThreadCountTextProperty);

    public bool IsOnHighlight => (bool)GetValue(IsOnHighlightProperty);

    /// <summary>
    /// 依固定的順序組成輔助名稱：未讀、寄件者摘要、主旨、時間、討論串數量、含草稿、有附件、已加星號、
    /// 待同步、需要處理、稍後處理中、智慧整理的提示與重點、帳號；只包含成立的項目。
    /// </summary>
    public string ComposeAccessibleName() => MailStrings.Join(
    [
        IsUnread ? MailStrings.Get("Unread") : null,
        Sender,
        HasSubject ? Subject : MailStrings.NoSubject,
        string.IsNullOrWhiteSpace(TimeFullText) ? TimeText : TimeFullText,
        ThreadCount > 1 ? MailStrings.Format("MessageCount", ThreadCount) : null,
        HasDraft ? MailStrings.Get("HasDraft") : null,
        HasConflictDraft ? MailStrings.ConflictDraft : null,
        HasAttachment ? MailStrings.HasAttachment : null,
        IsStarred ? MailStrings.Starred : null,
        IsPendingSync ? (string.IsNullOrWhiteSpace(PendingSyncText) ? MailStrings.PendingSync : PendingSyncText) : null,
        NeedsAttention ? MailStrings.NeedsAttention : null,
        IsSnoozed ? SnoozedText : null,
        HasTriageHint ? TriageHint : null,
        HasGist ? Gist : null,
        HasAccount ? MailStrings.Format("AccountLabel", AccountName) : null,
    ]);

    internal void RequestSelectionToggle() => RaiseEvent(new RoutedEventArgs(SelectionToggleRequestedEvent, this));

    internal void RequestOpen() => RaiseEvent(new RoutedEventArgs(OpenRequestedEvent, this));

    internal void RequestSelect() => RaiseEvent(new RoutedEventArgs(SelectRequestedEvent, this));

    protected override AutomationPeer OnCreateAutomationPeer() => new MailRowAutomationPeer(this);

    protected override Size MeasureOverride(Size constraint)
    {
        _availableWidth = constraint.Width;

        // 版型改變會換掉樣板；在這次量測中就套用新的樣板，否則量測結束時會清掉換樣板造成的重新量測要求
        if (UpdateLayoutKind())
        {
            ApplyTemplate();
        }

        return base.MeasureOverride(constraint);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == InteractionState.IsHoveredProperty || e.Property == HighContrastMode.IsHighContrastProperty)
        {
            UpdateIsOnHighlight();
        }
    }

    private static DependencyProperty Register<T>(string name, T defaultValue, PropertyChangedCallback? changed = null) =>
        DependencyProperty.Register(name, typeof(T), typeof(MailRow), new PropertyMetadata(defaultValue, changed));

    private static DependencyPropertyKey RegisterReadOnly(string name) =>
        DependencyProperty.RegisterReadOnly(name, typeof(bool), typeof(MailRow), new PropertyMetadata(false));

    private static void OnSubjectChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasSubjectKey, !string.IsNullOrWhiteSpace((string?)e.NewValue));

    private static void OnPreviewChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasPreviewKey, !string.IsNullOrWhiteSpace((string?)e.NewValue));

    private static void OnGistChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasGistKey, !string.IsNullOrWhiteSpace((string?)e.NewValue));

    private static void OnTriageHintChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasTriageHintKey, !string.IsNullOrWhiteSpace((string?)e.NewValue));

    private static void OnAccountNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasAccountKey, !string.IsNullOrWhiteSpace((string?)e.NewValue));

    private static void OnQuickActionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        d.SetValue(HasQuickActionsKey, e.NewValue is IReadOnlyList<CommandItem> { Count: > 0 });

    private static void OnThreadCountChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        int count = (int)e.NewValue;
        d.SetValue(ThreadCountTextKey, count > 1 ? CountFormat.Format(count) : string.Empty);
    }

    private static void OnIsSelectedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (MailRow)d;
        row.UpdateIsOnHighlight();
        if (UIElementAutomationPeer.FromElement(row) is { } peer)
        {
            peer.RaisePropertyChangedEvent(SelectionItemPatternIdentifiers.IsSelectedProperty, e.OldValue, e.NewValue);
        }
    }

    private static void OnLayoutTokenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MailRow)d).UpdateLayoutKind();

    private static void OnPaddingTokenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var row = (MailRow)d;
        double horizontal = (double)row.GetValue(PaddingHorizontalProperty);
        double vertical = (double)row.GetValue(PaddingVerticalProperty);
        row.SetValue(PaddingProperty, new Thickness(horizontal, vertical, horizontal, vertical));
    }

    /// <returns>版型是否改變。</returns>
    private bool UpdateLayoutKind()
    {
        MailRowLayout layout = _availableWidth >= (double)GetValue(WideLayoutMinWidthProperty) && !double.IsPositiveInfinity(_availableWidth)
            ? MailRowLayout.SingleLine
            : (double)GetValue(CompositeMinHeightProperty) < StandardCompositeHeight ? MailRowLayout.TwoLine : MailRowLayout.ThreeLine;
        if (layout == Layout)
        {
            return false;
        }

        SetValue(LayoutKey, layout);
        return true;
    }

    private void UpdateIsOnHighlight() =>
        SetValue(IsOnHighlightKey, HighContrastMode.GetIsHighContrast(this) && (IsSelected || InteractionState.GetIsHovered(this)));
}

/// <summary>
/// 讓輔助技術把郵件列當成清單項目，名稱是列的輔助名稱，能讀到選取狀態、只選取這一列、把它加入或移出選取，
/// 並能叫用它的預設動作「開啟」（與 Enter 相同）。
/// </summary>
public sealed class MailRowAutomationPeer(MailRow owner) : FrameworkElementAutomationPeer(owner), ISelectionItemProvider, IInvokeProvider
{
    private MailRow Row => (MailRow)Owner;

    bool ISelectionItemProvider.IsSelected => Row.IsSelected;

    IRawElementProviderSimple? ISelectionItemProvider.SelectionContainer => null;

    public override object? GetPattern(PatternInterface patternInterface) =>
        patternInterface is PatternInterface.SelectionItem or PatternInterface.Invoke ? this : base.GetPattern(patternInterface);

    void IInvokeProvider.Invoke() => Row.RequestOpen();

    // 選取的結果由呼叫端的選取模型決定。加入與移除只在狀態需要改變時發出切換的請求；
    // 「選取」是只選這一項（取代整個選取），即使這一列已在多選之中也要請求，否則多選會留下來
    void ISelectionItemProvider.AddToSelection() => RequestToggle(when: !Row.IsSelected);

    void ISelectionItemProvider.RemoveFromSelection() => RequestToggle(when: Row.IsSelected);

    void ISelectionItemProvider.Select() => Row.RequestSelect();

    protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

    protected override string GetClassNameCore() => nameof(MailRow);

    protected override string GetNameCore() =>
        string.IsNullOrWhiteSpace(Row.AccessibleName) ? Row.ComposeAccessibleName() : Row.AccessibleName;

    private void RequestToggle(bool when)
    {
        if (when)
        {
            Row.RequestSelectionToggle();
        }
    }
}
