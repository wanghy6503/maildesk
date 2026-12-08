using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using MailDesk.DesignSystem.Interaction;

namespace MailDesk.WebView.Tests.Accessibility;

/// <summary>
/// 在行程內走訪一個畫面的自動化樹，找出螢幕助讀程式與自動化操作會遇到的問題。
/// 只讀取自動化對等項，不顯示視窗、不取得前景、不送出任何輸入。
/// </summary>
internal static class AutomationAudit
{
    /// <summary>可互動、因此一定要有名稱才念得出來的控制項類型。</summary>
    private static readonly HashSet<AutomationControlType> NeedsName =
    [
        AutomationControlType.Button,
        AutomationControlType.CheckBox,
        AutomationControlType.ComboBox,
        AutomationControlType.Edit,
        AutomationControlType.Hyperlink,
        AutomationControlType.List,
        AutomationControlType.ListItem,
        AutomationControlType.MenuItem,
        AutomationControlType.RadioButton,
        AutomationControlType.Slider,
        AutomationControlType.SplitButton,
        AutomationControlType.Tab,
        AutomationControlType.TabItem,
        AutomationControlType.Tree,
        AutomationControlType.TreeItem,
    ];

    /// <summary>可能只有裝飾作用的類型；有名稱或有可操作的模式時才是真正的內容。</summary>
    private static readonly HashSet<AutomationControlType> MayBeDecoration =
    [
        AutomationControlType.Custom,
        AutomationControlType.Image,
        AutomationControlType.Text,
    ];

    /// <summary>瀏覽器自己的視窗由網頁內容負責，不在本稽核的範圍內。</summary>
    private const string BrowserClassNamePrefix = "Chrome_";

    /// <summary>走訪 <paramref name="root"/> 的自動化樹並回報所有問題。必須在建立元素的執行緒上呼叫，且元素已經排版過。</summary>
    public static IReadOnlyList<AutomationFinding> Inspect(string screen, DependencyObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        List<AutomationFinding> findings = [];
        AutomationPeer? peer = root switch
        {
            UIElement element => UIElementAutomationPeer.CreatePeerForElement(element),
            _ => null,
        };

        if (peer is null)
        {
            return findings;
        }

        // 對等項會快取子項；畫面剛排版完，先讓它重新取得目前的子項
        peer.ResetChildrenCache();
        Visit(screen, peer, parentPath: string.Empty, findings);
        findings.AddRange(KeyboardProblems(screen, root));
        return findings;
    }

    /// <summary>
    /// 可以操作、卻被壓到沒有大小的控制項：字級放大之後仍然要能按得到。
    /// 收合或還沒有虛擬化出來的控制項不算，它們在使用者看到之前會重新排版。
    /// </summary>
    public static IEnumerable<string> UnusableControls(string screen, DependencyObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (FrameworkElement element in Descendants(root).OfType<FrameworkElement>())
        {
            if (element is not (ButtonBase or Selector or TextBoxBase)
                || element.Visibility != Visibility.Visible
                || !element.IsEnabled)
            {
                continue;
            }

            // 捲軸的組成部件由 WPF 自己排版；空的清單沒有高度是正常的
            if (IsWithinScrollBar(element) || element is Selector { HasItems: false })
            {
                continue;
            }

            if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                yield return $"{screen}: {element.GetType().Name} '{AutomationProperties.GetAutomationId(element)}' "
                    + $"is {element.ActualWidth:0.#} by {element.ActualHeight:0.#}";
            }
        }
    }

    /// <summary>
    /// 鍵盤到不了或到了卻看不到焦點的控制項：看得到、可以操作，卻不能取得焦點、被 Tab 略過，或沒有任何焦點框。
    /// 清單與選單中的項目以方向鍵移動（同一組只有一個 Tab 停駐點），不要求每一個都是 Tab 停駐點；
    /// 捲軸的組成部件與標題列的視窗按鈕由系統慣例以其他方式操作（捲動、Alt+空白鍵），不列入。
    /// </summary>
    public static IEnumerable<AutomationFinding> KeyboardProblems(string screen, DependencyObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        foreach (Control control in Descendants(root).OfType<Control>())
        {
            if (control is not (ButtonBase or TextBoxBase or PasswordBox or ComboBox or Slider)
                || !control.IsVisible
                || !control.IsEnabled
                || IsWithinScrollBar(control)
                || HasAncestor<Wpf.Ui.Controls.TitleBar>(control)
                || HasTemplatedParent<ComboBox>(control)
                || HasTemplatedParent<System.Windows.Controls.DatePicker>(control) && control is TextBoxBase)
            {
                continue;
            }

            if (HasKeyboardAlternative(control))
            {
                continue;
            }

            string path = $"{control.GetType().Name}#{AutomationProperties.GetAutomationId(control)}('{Trim(AutomationProperties.GetName(control))}')";
            if (!control.Focusable)
            {
                yield return new AutomationFinding(screen, AuditRule.KeyboardUnreachable, path, "the control cannot take the keyboard focus");
                continue;
            }

            if (!KeyboardNavigation.GetIsTabStop(control) && !IsArrowNavigated(control))
            {
                yield return new AutomationFinding(screen, AuditRule.KeyboardUnreachable, path, "Tab skips the control");
            }

            if (control.FocusVisualStyle is null && !InteractionState.GetTrack(control) && !HasFocusTrigger(control))
            {
                yield return new AutomationFinding(screen, AuditRule.FocusNotVisible, path, "the control shows no focus indicator");
            }
        }
    }

    /// <summary>
    /// 元件樣板中只給滑鼠用的捷徑按鈕，鍵盤有對等的操作：導覽項目的展開箭頭（左右方向鍵）、
    /// 搜尋欄的清除（Esc）與以描述搜尋（命令選擇區中的同名命令）、收件者標記的移除（Delete 或退格鍵）、
    /// 郵件列的勾選方塊（Ctrl+空白鍵與 Shift 加方向鍵）。
    /// </summary>
    private static bool HasKeyboardAlternative(FrameworkElement control) =>
        (control.TemplatedParent, control.Name) switch
        {
            (MailDesk.DesignSystem.Mail.NavItem, "PART_Expander") => true,
            (MailDesk.DesignSystem.Mail.MailSearchBox, "PART_Clear" or "PART_Describe") => true,
            (MailDesk.DesignSystem.Mail.RecipientChip, "PART_Remove") => true,
            (MailDesk.DesignSystem.Mail.MailRow, "CheckBox") => true,
            _ => false,
        };

    /// <summary>清單、樹狀、選單、工具列或標明以方向鍵移動的群組中的項目。</summary>
    private static bool IsArrowNavigated(DependencyObject element)
    {
        for (DependencyObject? node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ListBoxItem or TreeViewItem or MenuItem or ToolBar or Menu)
            {
                return true;
            }

            if (KeyboardNavigation.GetTabNavigation(node) is KeyboardNavigationMode.Once or KeyboardNavigationMode.Local
                && KeyboardNavigation.GetDirectionalNavigation(node) is not KeyboardNavigationMode.None)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasAncestor<T>(DependencyObject element)
        where T : DependencyObject
    {
        for (DependencyObject? node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is T)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasTemplatedParent<T>(FrameworkElement element)
        where T : DependencyObject =>
        element.TemplatedParent is T || (element.TemplatedParent is FrameworkElement parent && HasTemplatedParent<T>(parent));

    /// <summary>
    /// 控制項的樣板或樣式在取得鍵盤焦點時改變外觀（自己畫焦點框）；或者它是另一個元件樣板中的零件，
    /// 由那個元件在焦點進入時畫出整體的焦點框（例如搜尋欄中的文字框）；或者包住它的控制項在焦點進入其中時
    /// 畫出外框（例如收件者欄位中由程式建立的文字框）。
    /// </summary>
    private static bool HasFocusTrigger(Control control)
    {
        for (Control? node = control; node is not null; node = node.TemplatedParent as Control)
        {
            if (TriggersMentionFocus(node.Template?.Triggers) || StyleMentionsFocus(node.Style))
            {
                return true;
            }
        }

        for (DependencyObject? node = VisualTreeHelper.GetParent(control); node is not null and not Window; node = VisualTreeHelper.GetParent(node))
        {
            if (node is Control container && (MentionsFocusWithin(container.Template?.Triggers) || MentionsFocusWithin(container.Style?.Triggers)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool MentionsFocusWithin(TriggerCollection? triggers) =>
        triggers is not null && triggers.Any(trigger => trigger switch
        {
            Trigger single => single.Property == UIElement.IsKeyboardFocusWithinProperty,
            MultiTrigger multiple => multiple.Conditions.Any(condition => condition.Property == UIElement.IsKeyboardFocusWithinProperty),
            _ => false,
        });

    private static bool StyleMentionsFocus(Style? style) =>
        style is not null && (TriggersMentionFocus(style.Triggers) || StyleMentionsFocus(style.BasedOn));

    private static bool TriggersMentionFocus(TriggerCollection? triggers) =>
        triggers is not null && triggers.Any(trigger => trigger switch
        {
            Trigger single => IsFocusProperty(single.Property),
            MultiTrigger multiple => multiple.Conditions.Any(condition => IsFocusProperty(condition.Property)),
            _ => false,
        });

    private static bool IsFocusProperty(DependencyProperty? property) =>
        property == UIElement.IsKeyboardFocusedProperty
        || property == UIElement.IsFocusedProperty
        || property == UIElement.IsKeyboardFocusWithinProperty
        || property == InteractionState.IsFocusVisibleProperty;

    private static bool IsWithinScrollBar(DependencyObject element)
    {
        for (DependencyObject? node = element; node is not null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is ScrollBar)
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            DependencyObject child = VisualTreeHelper.GetChild(root, index);
            yield return child;
            foreach (DependencyObject descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    /// <summary>自動化樹中看得到的可互動控制項數量；用來確認稽核真的看到了畫面的內容，而不是空的樹。</summary>
    public static int InteractiveCount(DependencyObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root is not UIElement element || UIElementAutomationPeer.CreatePeerForElement(element) is not { } peer)
        {
            return 0;
        }

        peer.ResetChildrenCache();
        return Count(peer);

        static int Count(AutomationPeer node) =>
            (node.IsControlElement()
                && NeedsName.Contains(node.GetAutomationControlType())
                && Safe(() => node.IsOffscreen() ? "offscreen" : string.Empty).Length == 0 ? 1 : 0)
            + Children(node).Sum(Count);
    }

    /// <summary>自動化樹中每個有名稱的群組：螢幕助讀程式可以在這些區域之間移動。</summary>
    public static IEnumerable<string> Regions(DependencyObject root)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root is not UIElement element || UIElementAutomationPeer.CreatePeerForElement(element) is not { } peer)
        {
            yield break;
        }

        peer.ResetChildrenCache();
        foreach (string group in Groups(peer))
        {
            yield return group;
        }
    }

    private static IEnumerable<string> Groups(AutomationPeer peer)
    {
        if (peer.GetAutomationControlType() == AutomationControlType.Group && Safe(peer.GetName) is { Length: > 0 } name)
        {
            yield return name;
        }

        foreach (AutomationPeer child in Children(peer))
        {
            foreach (string group in Groups(child))
            {
                yield return group;
            }
        }
    }

    private static void Visit(string screen, AutomationPeer peer, string parentPath, List<AutomationFinding> findings)
    {
        string className = Safe(peer.GetClassName);
        if (className.StartsWith(BrowserClassNamePrefix, StringComparison.Ordinal))
        {
            return;
        }

        // 捲軸的組成部件由 WPF 自己提供，輔助技術以捲動模式操作它們，不需要各自的名稱
        if (Owner(peer) is ScrollBar)
        {
            return;
        }

        string name = Safe(peer.GetName);
        AutomationControlType type = peer.GetAutomationControlType();
        string id = Safe(peer.GetAutomationId);
        string path = parentPath.Length == 0
            ? Describe(className, type, name, id)
            : $"{parentPath} > {Describe(className, type, name, id)}";

        if (peer.IsControlElement())
        {
            Check(screen, peer, type, name, path, findings);
        }

        foreach (AutomationPeer child in Children(peer))
        {
            Visit(screen, child, path, findings);
        }
    }

    private static void Check(
        string screen,
        AutomationPeer peer,
        AutomationControlType type,
        string name,
        string path,
        List<AutomationFinding> findings)
    {
        // 離開畫面之外或被收合的元素不是問題：它們在使用者看到它們之前會重新建立
        if (Safe(() => peer.IsOffscreen() ? "offscreen" : string.Empty) == "offscreen")
        {
            return;
        }

        bool named = !string.IsNullOrWhiteSpace(name);
        if (named && LooksLikeObjectText(name))
        {
            findings.Add(new AutomationFinding(
                screen, AuditRule.ObjectName, path, $"the name is the data object's text: '{Trim(name)}'"));
        }
        else if (!named && NeedsName.Contains(type))
        {
            findings.Add(new AutomationFinding(
                screen, AuditRule.MissingName, path, $"an interactive {type} has no name"));
        }

        PatternInterface[] expected = ExpectedPatterns(type, Owner(peer));
        if (expected.Length > 0 && !expected.Any(pattern => HasPattern(peer, pattern)))
        {
            findings.Add(new AutomationFinding(
                screen,
                AuditRule.MissingPattern,
                path,
                $"a {type} exposes none of the patterns {string.Join(", ", expected)}"));
        }

        if (!named && MayBeDecoration.Contains(type) && IsDecoration(peer))
        {
            findings.Add(new AutomationFinding(
                screen,
                AuditRule.DecorationInControlView,
                path,
                $"an unnamed {type} with no content and no pattern is in the control view"));
        }
    }

    /// <summary>沒有名稱、沒有說明、沒有模式，而且在控制項檢視中沒有任何子項：輔助技術停在這裡得不到任何資訊。</summary>
    private static bool IsDecoration(AutomationPeer peer) =>
        string.IsNullOrWhiteSpace(Safe(peer.GetHelpText))
        && !HasAnyPattern(peer)
        && !HasControlDescendant(peer);

    private static bool HasControlDescendant(AutomationPeer peer) =>
        Children(peer).Any(child => child.IsControlElement() || HasControlDescendant(child));

    private static bool HasAnyPattern(AutomationPeer peer) =>
        Enum.GetValues<PatternInterface>().Any(pattern => HasPattern(peer, pattern));

    private static bool HasPattern(AutomationPeer peer, PatternInterface pattern)
    {
        try
        {
            return peer.GetPattern(pattern) is not null;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private static PatternInterface[] ExpectedPatterns(AutomationControlType type, UIElement? owner) => type switch
    {
        AutomationControlType.Button =>
            [PatternInterface.Invoke, PatternInterface.Toggle, PatternInterface.ExpandCollapse, PatternInterface.SelectionItem],
        AutomationControlType.SplitButton => [PatternInterface.Invoke, PatternInterface.ExpandCollapse],
        AutomationControlType.CheckBox => [PatternInterface.Toggle],
        AutomationControlType.RadioButton => [PatternInterface.SelectionItem, PatternInterface.Toggle],
        AutomationControlType.ListItem => [PatternInterface.SelectionItem, PatternInterface.Invoke],

        // 只用來排版的清單沒有選取的概念；可以選取的清單才要讓輔助技術讀出與改變選取
        AutomationControlType.List => owner is Selector ? [PatternInterface.Selection] : [],
        AutomationControlType.Edit => [PatternInterface.Value, PatternInterface.Text],
        AutomationControlType.ComboBox => [PatternInterface.ExpandCollapse, PatternInterface.Selection, PatternInterface.Value],
        AutomationControlType.Slider => [PatternInterface.RangeValue],
        AutomationControlType.TreeItem => [PatternInterface.ExpandCollapse, PatternInterface.SelectionItem],
        AutomationControlType.Tab => [PatternInterface.Selection],
        AutomationControlType.TabItem => [PatternInterface.SelectionItem],
        AutomationControlType.MenuItem => [PatternInterface.Invoke, PatternInterface.Toggle, PatternInterface.ExpandCollapse],
        _ => [],
    };

    /// <summary>
    /// 名稱看起來是物件的文字而不是給人看的句子：記錄型別的 <c>Type { Member = value }</c>、
    /// 或是把命名空間一起念出來的完整型別名稱。
    /// </summary>
    internal static bool LooksLikeObjectText(string name) =>
        name.Contains('{', StringComparison.Ordinal)
        || name.Contains('}', StringComparison.Ordinal)
        || name.StartsWith("MailDesk.", StringComparison.Ordinal)
        || name.StartsWith("System.", StringComparison.Ordinal)
        || name.StartsWith("Wpf.Ui.", StringComparison.Ordinal);

    private static UIElement? Owner(AutomationPeer peer) => (peer as UIElementAutomationPeer)?.Owner;

    private static List<AutomationPeer> Children(AutomationPeer peer)
    {
        try
        {
            return peer.GetChildren() ?? [];
        }
        catch (Exception exception) when (exception is InvalidOperationException or NullReferenceException)
        {
            return [];
        }
    }

    private static string Describe(string className, AutomationControlType type, string name, string id)
    {
        string label = className.Length > 0 ? className : type.ToString();
        label = id.Length > 0 ? $"{label}#{id}" : label;
        return name.Length > 0 ? $"{label}('{Trim(name)}')" : label;
    }

    private static string Trim(string value)
    {
        string single = value.ReplaceLineEndings(" ").Trim();
        return single.Length <= 60 ? single : single[..60] + "…";
    }

    private static string Safe(Func<string> read)
    {
        try
        {
            return read() ?? string.Empty;
        }
        catch (Exception exception) when (exception is InvalidOperationException or NullReferenceException)
        {
            return string.Empty;
        }
    }
}
