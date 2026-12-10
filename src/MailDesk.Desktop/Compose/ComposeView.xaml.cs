using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using MailDesk.Core.Ai;
using MailDesk.Core.Ai.Compose;
using MailDesk.Core.Compose;
using MailDesk.DesignSystem.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.Desktop.Input;
using MailDesk.Presentation.Ai.Compose;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Compose.Management;
using MenuItem = System.Windows.Controls.MenuItem;

namespace MailDesk.Desktop.Compose;

/// <summary>
/// 撰寫檢視：閱讀區內嵌與獨立視窗共用。欄位與狀態繫結到 <see cref="ComposeViewModel"/>；
/// 這裡把網頁區接成編輯器、把按鈕與選單接到命令，並處理焦點、檔案的拖放與貼上。
/// </summary>
/// <remarks>以 <see cref="Initialize"/> 接上一份草稿（只能一次），從版面移除時呼叫 <see cref="Release"/>。只能在介面執行緒上使用。</remarks>
internal sealed partial class ComposeView : UserControl
{
    private static readonly string[] Colors = ["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "c9", "c10"];

    private ComposeViewModel? _compose;
    private ComposeShell? _shell;
    private ComposeEditorView? _editor;
    private bool _initialFocusDone;

    public ComposeView()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Drop += OnDrop;
        DragOver += OnDragOver;
        PreviewKeyDown += OnPreviewKeyDown;
        AddHandler(GotKeyboardFocusEvent, new KeyboardFocusChangedEventHandler(OnGotKeyboardFocus), handledEventsToo: true);
    }

    /// <summary>這個檢視顯示的撰寫檢視模型；還沒有接上時為 <see langword="null"/>。</summary>
    public ComposeViewModel? Compose => _compose;

    /// <summary>有開啟中的彈出層：收件者的自動完成清單或連結的飛出視窗（Esc 先關閉它們）。</summary>
    public bool HasOpenPopup => LinkFlyout.IsOpen || _compose?.Recipients.HasOpenSuggestions == true;

    /// <summary>關閉最上層的彈出層。</summary>
    public void CloseTopmostPopup()
    {
        if (LinkFlyout.IsOpen)
        {
            LinkFlyout.IsOpen = false;
            return;
        }

        _compose?.Recipients.CloseSuggestions();
    }

    /// <summary>
    /// 接上一份草稿：寄件者選擇器的分組、編輯器（以這個檢視的網頁區）、命令系統的快捷鍵與按鈕的說明。
    /// 必須在檢視載入（網頁區建立瀏覽器）之前呼叫。
    /// </summary>
    /// <param name="compose">撰寫檢視模型。</param>
    /// <param name="shell">撰寫的外殼：編輯器主機、命令系統與開啟入口。</param>
    /// <param name="isModalOverlayOpen">檢視所在的視窗目前是否有強制回應的覆蓋介面。</param>
    public void Initialize(ComposeViewModel compose, ComposeShell shell, Func<bool> isModalOverlayOpen)
    {
        ArgumentNullException.ThrowIfNull(compose);
        ArgumentNullException.ThrowIfNull(shell);
        if (_compose is not null)
        {
            throw new InvalidOperationException("A compose view shows one draft for its whole life.");
        }

        _compose = compose;
        _shell = shell;

        // 選擇器的項目先於資料內容設定：選取的身分繫結到資料內容時，項目中已經有它
        SetIdentityItems(compose);
        DataContext = compose;

        _editor = shell.EditorHost.Attach(EditorRegion);
        _editor.AttachShortcuts(shell.Resolver, isModalOverlayOpen, shell.ShowUnavailableReason);
        compose.AttachEditor(_editor.Editor);
        compose.FocusRequested += OnFocusRequested;
        compose.LinkRequested += OnLinkRequested;
        compose.TemplateMenuRequested += OnTemplateMenuRequested;
        compose.PropertyChanged += OnComposeChanged;
        if (compose.Assistant is { } assistant)
        {
            AssistantPanel.Attach(assistant);
            assistant.PropertyChanged += OnAssistantChanged;
        }

        LabelButtons();
        RefreshAvailability();
    }

    /// <summary>從版面移除之前呼叫：取消訂閱並釋放編輯器的網頁區。檢視模型的生命週期由開啟入口管理。</summary>
    public void Release()
    {
        if (_compose is { } compose)
        {
            compose.FocusRequested -= OnFocusRequested;
            compose.LinkRequested -= OnLinkRequested;
            compose.TemplateMenuRequested -= OnTemplateMenuRequested;
            compose.PropertyChanged -= OnComposeChanged;
            if (compose.Assistant is { } assistant)
            {
                assistant.PropertyChanged -= OnAssistantChanged;
            }

            if (_editor is not null && ReferenceEquals(compose.Editor, _editor.Editor))
            {
                compose.DetachEditor();
            }
        }

        AssistantPanel.Release();
        _editor?.Dispose();
        _editor = null;
    }

    /// <summary>把焦點移到撰寫檢視：上次的位置仍在檢視中時回到那裡，否則依初始焦點。</summary>
    public void FocusDefault()
    {
        if (IsKeyboardFocusWithin)
        {
            return;
        }

        if (_compose?.InitialFocus == ComposeFocus.Body && _compose.Editor is { IsReady: true } editor)
        {
            editor.Focus(ComposeEditorFocusPosition.Restore);
            return;
        }

        FocusInitial();
    }

    /// <summary>以命令目前的可用性更新寄送等按鈕的說明（寄送處理沒有提供時寄送按鈕顯示原因）。</summary>
    public void RefreshAvailability()
    {
        if (_shell is not { } shell || _compose is not { } compose)
        {
            return;
        }

        string? reason = shell.Commands.FindSendUnavailableReason();
        Availability.SetReason(SendButton, reason);
        Availability.SetReason(PopOutButton, compose.IsInline ? null : ComposeStrings.Get("Unavailable.NotInline"));
    }

    private void LabelButtons()
    {
        foreach (ToggleButton toggle in Toolbar.Children.OfType<ToggleButton>())
        {
            Label(toggle, (string)toggle.Tag);
        }

        Label(ColorButton, ComposeStrings.Get("Toolbar.Color"));
        Label(SizeButton, ComposeStrings.Get("Toolbar.Size"));
        Label(ImageButton, ComposeStrings.Get("Toolbar.InsertImage"));
        Label(SendButton, CommandIds.ComposeSend);
        Label(AttachButton, CommandIds.ComposeAttach);
        Label(DiscardButton, CommandIds.ComposeDiscard);
        Label(PopOutButton, CommandIds.ComposePopOut);
        Label(MoreButton, ComposeStrings.Get("More"));
        Label(CloseButton, ComposeStrings.Get("Close"));
        Label(AiButton, AiComposeStrings.Get("Menu.Name"));
        AutomationProperties.SetAutomationId(AiButton, "MailDesk.Compose.Ai");
        AutomationProperties.SetAutomationId(ColorButton, "MailDesk.Compose.Color");
        AutomationProperties.SetAutomationId(SizeButton, "MailDesk.Compose.Size");
        AutomationProperties.SetAutomationId(ImageButton, "MailDesk.Compose.InsertImage");
        AutomationProperties.SetAutomationId(MoreButton, "MailDesk.Compose.More");
        AutomationProperties.SetAutomationId(CloseButton, "MailDesk.Compose.Close");
    }

    /// <summary>按鈕的名稱與工具提示：命令的識別字取登錄表的標題與快捷鍵，其他是已在地化的文字。</summary>
    private void Label(FrameworkElement element, string commandIdOrText)
    {
        if (_shell is { } shell && shell.Dispatcher?.Registry.Contains(commandIdOrText) == true)
        {
            CommandDefinition definition = shell.Dispatcher.Registry.Get(commandIdOrText);
            AutomationProperties.SetName(element, definition.Title);
            if (string.IsNullOrEmpty(AutomationProperties.GetAutomationId(element)))
            {
                AutomationProperties.SetAutomationId(element, commandIdOrText);
            }

            element.ToolTip = new ShortcutToolTip(definition.Title, shell.Shortcuts?.Keymap.ShortcutText(commandIdOrText));
            return;
        }

        AutomationProperties.SetName(element, commandIdOrText);
        element.ToolTip = commandIdOrText;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_initialFocusDone || _compose is null)
        {
            return;
        }

        _initialFocusDone = true;

        // 內文開頭的初始焦點由檢視模型在編輯器載入文件之後交給編輯器；焦點在「傳送」時由這裡設定
        if (_compose.StartsAtSend || _compose.InitialFocus != ComposeFocus.Body)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, FocusInitial);
        }
    }

    private void FocusInitial()
    {
        if (_compose?.StartsAtSend == true)
        {
            SendButton.Focus();
            return;
        }

        switch (_compose?.InitialFocus)
        {
            case ComposeFocus.Subject:
                SubjectBox.Focus();
                break;
            case ComposeFocus.Body:
                _compose.Editor?.Focus(ComposeEditorFocusPosition.Start);
                break;
            default:
                RecipientsView.ToInput.FocusInput();
                break;
        }
    }

    private void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_compose is { } compose)
        {
            _shell?.Launcher.Activated(compose);
        }
    }

    private void OnComposeChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ComposeViewModel.IsInline) or null or "")
        {
            RefreshAvailability();
        }

        // 身分在管理介面改變之後，選擇器的項目重新建立；選取的身分繫結隨之更新
        if (e.PropertyName == nameof(ComposeViewModel.IdentityOptions) && _compose is { } compose)
        {
            SetIdentityItems(compose);
            Identity.SelectedItem = compose.SelectedIdentity;
        }
    }

    /// <summary>
    /// AI 撰寫助手的面板關閉時，焦點若在面板中就回到編輯器（編輯器還沒就緒時回到「AI」按鈕），不留在收合的控制項上。
    /// 這時面板可能已經收合，所以以實際擁有焦點的元素判斷，不以面板的焦點狀態判斷。
    /// </summary>
    private void OnAssistantChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AiComposeAssistantViewModel.IsOpen) || _compose is not { Assistant.IsOpen: false } compose
            || Keyboard.FocusedElement is not UIElement focused || !AssistantPanel.IsAncestorOf(focused))
        {
            return;
        }

        if (compose.Editor is { IsReady: true } editor)
        {
            editor.Focus(ComposeEditorFocusPosition.Restore);
        }
        else
        {
            AiButton.Focus();
        }
    }

    private void OnFocusRequested(object? sender, ComposeFocusTarget target)
    {
        // 欄位的可見度可能剛改變（展開主旨），等版面更新後再移動焦點
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            switch (target)
            {
                case ComposeFocusTarget.Subject:
                    SubjectBox.Focus();
                    break;
                case ComposeFocusTarget.Body:
                    _compose?.Editor?.Focus(ComposeEditorFocusPosition.Restore);
                    break;
                case ComposeFocusTarget.Identity:
                    Identity.Focus();
                    break;
                case ComposeFocusTarget.Send:
                    SendButton.Focus();
                    break;
                case ComposeFocusTarget.Attachments:
                    if (!AttachmentList.MoveFocus(new TraversalRequest(FocusNavigationDirection.First)))
                    {
                        AttachButton.Focus();
                    }

                    break;
                default:
                    RecipientsView.ToInput.FocusInput();
                    break;
            }
        });
    }

    private void OnFormatClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string commandId } && _compose is { } compose)
        {
            Watch(compose.RunFormatAsync(commandId));
        }
    }

    private void OnLinkRequested(object? sender, EventArgs e)
    {
        LinkAddress.Text = _compose?.Toolbar.Link ?? string.Empty;
        LinkError.Visibility = Visibility.Collapsed;
        RemoveLinkButton.Visibility = _compose?.Toolbar.IsLink == true ? Visibility.Visible : Visibility.Collapsed;
        LinkFlyout.IsOpen = true;
    }

    private async void OnApplyLinkClick(object sender, RoutedEventArgs e)
    {
        if (_compose is not { } compose)
        {
            return;
        }

        if (!await compose.SetLinkAsync(LinkAddress.Text))
        {
            LinkError.Visibility = Visibility.Visible;
            return;
        }

        LinkFlyout.IsOpen = false;
        compose.Editor?.Focus(ComposeEditorFocusPosition.Restore);
    }

    private void OnRemoveLinkClick(object sender, RoutedEventArgs e)
    {
        LinkFlyout.IsOpen = false;
        if (_compose is { } compose)
        {
            Watch(compose.RemoveLinkAsync());
            compose.Editor?.Focus(ComposeEditorFocusPosition.Restore);
        }
    }

    private void OnColorClick(object sender, RoutedEventArgs e)
    {
        ContextMenu menu = Menu(ColorButton, "MailDesk.Compose.Color.Menu");
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Color.Default"), () => _compose?.SetColorAsync(null), _compose?.Toolbar.Color is null));
        for (int i = 0; i < Colors.Length; i++)
        {
            string color = Colors[i];
            menu.Items.Add(Item(ComposeStrings.Format("Toolbar.Color.Item", i + 1), () => _compose?.SetColorAsync(color), _compose?.Toolbar.Color == color));
        }

        menu.IsOpen = true;
    }

    private void OnSizeClick(object sender, RoutedEventArgs e)
    {
        ContextMenu menu = Menu(SizeButton, "MailDesk.Compose.Size.Menu");
        string? current = _compose?.Toolbar.Size;
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Small"), () => _compose?.SetFontSizeAsync("small"), current == "small"));
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Normal"), () => _compose?.SetFontSizeAsync(null), current is null));
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Large"), () => _compose?.SetFontSizeAsync("large"), current == "large"));
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Huge"), () => _compose?.SetFontSizeAsync("huge"), current == "huge"));
        menu.IsOpen = true;
    }

    private void OnInsertImageClick(object sender, RoutedEventArgs e)
    {
        if (_compose is { } compose && _shell?.PickImage(compose) is { } path)
        {
            Watch(compose.InsertImageFileAsync(path));
        }
    }

    private void OnSendClick(object sender, RoutedEventArgs e)
    {
        if (_compose is { } compose)
        {
            _shell?.Send(compose, ComposeSendAction.Send);
        }
    }

    private void OnSendOptionsClick(object sender, RoutedEventArgs e)
    {
        if (_compose is not { } compose || _shell is not { } shell)
        {
            return;
        }

        ContextMenu menu = Menu(SendOptionsButton, "MailDesk.Compose.SendOptions.Menu");
        menu.Items.Add(Item(ComposeStrings.Get("SendLater"), () => shell.Send(compose, ComposeSendAction.SendLater), isChecked: false, "compose.sendLater"));
        if (compose.CanSendAndArchive)
        {
            menu.Items.Add(Item(ComposeStrings.Get("SendAndArchive"), () => shell.Send(compose, ComposeSendAction.SendAndArchive), isChecked: false, "MailDesk.Compose.SendAndArchive"));
        }

        menu.Items.Add(ReminderMenu(compose));
        menu.IsOpen = true;
    }

    private void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (_compose is { } compose && _shell?.PickAttachments(compose) is { Count: > 0 } paths)
        {
            Watch(compose.AddFilesAsync(paths));
        }
    }

    private void OnDiscardClick(object sender, RoutedEventArgs e)
    {
        if (_compose is { } compose && _shell is { } shell)
        {
            Watch(shell.Launcher.DiscardAsync(compose));
        }
    }

    private void OnMoreClick(object sender, RoutedEventArgs e)
    {
        if (_compose is not { } compose)
        {
            return;
        }

        ContextMenu menu = Menu(MoreButton, "MailDesk.Compose.More.Menu");
        menu.Items.Add(compose.IsPlainText
            ? Item(ComposeStrings.Get("ConvertToHtml"), compose.ConvertToHtmlAsync, isChecked: false, "MailDesk.Compose.ConvertToHtml")
            : Item(ComposeStrings.Get("ConvertToPlain"), compose.ConvertToPlainAsync, isChecked: false, "MailDesk.Compose.ConvertToPlain"));
        if (compose.CanChooseSignature)
        {
            var signatures = new MenuItem { Header = ComposeManagementStrings.Get("Menu.Signature") };
            AutomationProperties.SetAutomationId(signatures, "MailDesk.Compose.Signature");
            signatures.SubmenuOpened += (_, _) => Watch(FillSignaturesAsync(compose, signatures));
            signatures.Items.Add(new MenuItem { Header = ComposeManagementStrings.Get("Menu.NoSignatures"), IsEnabled = false });
            menu.Items.Add(signatures);
        }

        if (compose.CanInsertTemplate)
        {
            var templates = new MenuItem { Header = ComposeManagementStrings.Get("Menu.InsertTemplate") };
            AutomationProperties.SetAutomationId(templates, "compose.insertTemplate");
            templates.SubmenuOpened += (_, _) => Watch(FillTemplatesAsync(compose, templates));
            templates.Items.Add(new MenuItem { Header = ComposeManagementStrings.Get("Menu.NoTemplates"), IsEnabled = false });
            menu.Items.Add(templates);
        }

        if (_shell?.Management is { } management)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item(
                ComposeManagementStrings.Get("Menu.SaveAsTemplate"),
                () => management.Open(ComposeManagementPage.Templates, draft: compose, createTemplateFromDraft: true),
                isChecked: false,
                "MailDesk.Compose.SaveAsTemplate"));
            menu.Items.Add(Item(
                ComposeManagementStrings.Get("Menu.Manage"),
                () => management.Open(ComposeManagementPage.Signatures, draft: compose),
                isChecked: false,
                "MailDesk.Compose.Manage"));
        }

        menu.IsOpen = true;
    }

    /// <summary>
    /// 撰寫工具列的「AI」選單：依指示起草、改寫（各種方式與翻譯的目標語言）、適用於草稿的自訂動作（沒有時不顯示）、建議主旨與開啟面板。
    /// 改寫、自訂動作與主旨建議開啟面板並立即產生建議；採用一律由使用者在面板中按下。AI 不可用時直接開啟面板，面板說明原因並提供「設定 AI」。
    /// </summary>
    private void OnAiClick(object sender, RoutedEventArgs e)
    {
        if (_compose?.Assistant is not { } assistant)
        {
            return;
        }

        if (assistant.UnavailableReason is not null)
        {
            assistant.Open(assistant.Mode);
            return;
        }

        ContextMenu menu = Menu(AiButton, "MailDesk.Compose.Ai.Menu");
        menu.Items.Add(Item(AiComposeStrings.Get("Menu.Draft"), () => assistant.Open(AiComposeMode.Draft), isChecked: false, "compose.ai.draft"));
        // 沒有選取文字時改寫作用在整份內文：子選單的說明寫明這一點（面板中也有同樣的說明）
        var rewrite = new MenuItem { Header = AiComposeStrings.Get("Menu.Rewrite"), ToolTip = AiComposeStrings.Get("Scope.Hint") };
        AutomationProperties.SetAutomationId(rewrite, "compose.ai.rewrite");
        foreach (AiRewriteStyleOption style in assistant.Styles.Where(option => option.Style != AiRewriteStyle.Translate))
        {
            rewrite.Items.Add(Item(style.Text, () => assistant.RewriteAsync(style.Style), isChecked: false, "MailDesk.Compose.Ai.Rewrite." + style.Style));
        }

        var translate = new MenuItem { Header = AiComposeStrings.Get("Menu.Translate") };
        AutomationProperties.SetAutomationId(translate, "MailDesk.Compose.Ai.Translate");
        foreach (AiLanguageOption language in assistant.TranslateLanguages)
        {
            translate.Items.Add(Item(language.Text, () => assistant.RewriteAsync(AiRewriteStyle.Translate, language.Language), isChecked: false, "MailDesk.Compose.Ai.Translate." + language.Language.Tag));
        }

        rewrite.Items.Add(translate);
        menu.Items.Add(rewrite);
        if (assistant.CustomActions.Count > 0)
        {
            // 自訂動作與改寫一樣作用在選取的文字或整份內文；名稱是使用者取的，底線要重複一次才不會被當成快速鍵
            var custom = new MenuItem { Header = AiComposeStrings.Get("Menu.Custom"), ToolTip = AiComposeStrings.Get("Scope.Hint") };
            AutomationProperties.SetAutomationId(custom, "MailDesk.Compose.Ai.Custom");
            foreach (AiCustomAction action in assistant.CustomActions)
            {
                custom.Items.Add(Item(
                    MenuText.Literal(action.Name),
                    () => assistant.RunCustomAsync(action),
                    isChecked: false,
                    "MailDesk.Compose.Ai.Custom." + action.Id.Value));
            }

            menu.Items.Add(custom);
        }

        menu.Items.Add(Item(AiComposeStrings.Get("Menu.Subject"), assistant.SuggestSubjectAsync, isChecked: false, "compose.ai.subject"));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item(AiComposeStrings.Get("Menu.Panel"), () => assistant.Open(assistant.Mode), isChecked: false, "compose.ai.assistant"));
        menu.IsOpen = true;
    }

    /// <summary><c>compose.insertTemplate</c>：在「更多」按鈕下方開啟範本的選單，焦點在第一個範本。</summary>
    private void OnTemplateMenuRequested(object? sender, EventArgs e)
    {
        if (_compose is not { } compose)
        {
            return;
        }

        ContextMenu menu = Menu(MoreButton, "MailDesk.Compose.Templates.Menu");
        menu.Items.Add(new MenuItem { Header = ComposeManagementStrings.Get("Menu.NoTemplates"), IsEnabled = false });
        menu.Opened += (_, _) => Watch(FillTemplatesAsync(compose, menu));
        menu.IsOpen = true;
    }

    private async Task FillSignaturesAsync(ComposeViewModel compose, ItemsControl menu)
    {
        IReadOnlyList<ComposeSignatureChoice> choices = await compose.SignatureChoicesAsync();
        if (choices.Count == 0)
        {
            return;
        }

        menu.Items.Clear();
        foreach (ComposeSignatureChoice choice in choices)
        {
            menu.Items.Add(Item(choice.Text, () => compose.SelectSignatureAsync(choice.Signature), choice.IsCurrent));
        }
    }

    private async Task FillTemplatesAsync(ComposeViewModel compose, ItemsControl menu)
    {
        IReadOnlyList<Core.Compose.Templates.TemplateSummary> templates = await compose.TemplateChoicesAsync();
        if (templates.Count == 0)
        {
            return;
        }

        // 範本的名稱是使用者取的，底線要重複一次才不會被當成快速鍵
        menu.Items.Clear();
        foreach (Core.Compose.Templates.TemplateSummary template in templates)
        {
            menu.Items.Add(Item(MenuText.Literal(template.Name), () => compose.InsertTemplateAsync(template.Id), isChecked: false));
        }

        if (menu.Items[0] is MenuItem first)
        {
            first.Focus();
        }
    }

    private void SetIdentityItems(ComposeViewModel compose)
    {
        var identities = new ListCollectionView(compose.IdentityOptions.ToList());
        identities.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ComposeIdentityOption.AccountText)));
        Identity.ItemsSource = identities;
    }

    private void OnPopOutClick(object sender, RoutedEventArgs e)
    {
        if (_compose is { } compose && _shell is { } shell)
        {
            Watch(shell.Launcher.PopOutAsync(compose));
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        if (_compose is { } compose)
        {
            Watch(compose.CloseAsync());
        }
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (!e.Handled && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }
    }

    /// <summary>拖到撰寫檢視的檔案加為附件（資料夾由草稿服務拒絕並說明）。</summary>
    private void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Handled || _compose is not { } compose || e.Data.GetData(DataFormats.FileDrop) is not string[] { Length: > 0 } paths)
        {
            return;
        }

        e.Handled = true;
        Watch(compose.AddFilesAsync(paths));
    }

    /// <summary>
    /// 焦點不在文字輸入時貼上檔案：剪貼簿有檔案而且沒有文字時加為附件。文字輸入與編輯器中的貼上照常由它們處理。
    /// </summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control || _compose is not { } compose
            || KeyboardScope.IsTextInput(Keyboard.FocusedElement as DependencyObject))
        {
            return;
        }

        StringCollection? files = null;
        try
        {
            if (Clipboard.ContainsFileDropList() && !Clipboard.ContainsText())
            {
                files = Clipboard.GetFileDropList();
            }
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // 剪貼簿被其他程式占用：當作沒有可以貼上的檔案
            return;
        }

        if (files is { Count: > 0 })
        {
            e.Handled = true;
            Watch(compose.AddFilesAsync([.. files.Cast<string>().Where(path => !string.IsNullOrEmpty(path)).Select(Path.GetFullPath)]));
        }
    }

    private static ContextMenu Menu(UIElement target, string automationId)
    {
        ContextMenu menu = new() { PlacementTarget = target, Placement = PlacementMode.Bottom };
        AutomationProperties.SetAutomationId(menu, automationId);
        return menu;
    }

    private MenuItem Item(string header, Func<Task?> run, bool isChecked, string? automationId = null)
    {
        MenuItem item = new() { Header = header, IsCheckable = false, IsChecked = isChecked };
        if (automationId is not null)
        {
            AutomationProperties.SetAutomationId(item, automationId);
        }

        item.Click += (_, _) =>
        {
            if (run() is { } work)
            {
                Watch(work);
            }
        };
        return item;
    }

    private MenuItem Item(string header, Action run, bool isChecked, string automationId) =>
        Item(header, () =>
        {
            run();
            return null;
        }, isChecked, automationId);

    private void Watch(Task work) => _shell?.Watch(work);
}
