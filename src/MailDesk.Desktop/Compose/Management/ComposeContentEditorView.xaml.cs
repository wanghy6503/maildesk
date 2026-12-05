using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using MailDesk.Presentation.Compose;
using MailDesk.Presentation.Compose.Editor;
using MailDesk.Presentation.Compose.Management;
using Microsoft.Win32;
using MenuItem = System.Windows.Controls.MenuItem;

namespace MailDesk.Desktop.Compose.Management;

/// <summary>
/// 簽名或範本頁的編輯區：清單、名稱（範本另有主旨與變數的說明）、格式工具列與撰寫編輯器（同一個編輯器主機與信任區）。
/// </summary>
/// <remarks>以 <see cref="Initialize"/> 接上頁的檢視模型與編輯器主機（只能一次，在網頁區載入之前），不再使用時呼叫 <see cref="Release"/>。</remarks>
internal sealed partial class ComposeContentEditorView : UserControl
{
    private static readonly string[] Colors = ["c1", "c2", "c3", "c4", "c5", "c6", "c7", "c8", "c9", "c10"];

    private ComposeContentPageViewModel? _page;
    private ComposeEditorView? _editor;
    private Action<Task>? _watch;

    public ComposeContentEditorView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 接上頁的檢視模型：自動化識別碼以 <paramref name="automationPrefix"/> 開頭（例如 <c>MailDesk.ComposeManagement.Signatures</c>），
    /// 編輯器以這個檢視的網頁區建立。範本頁另外顯示主旨、變數的說明與「從目前的草稿建立」。
    /// </summary>
    public void Initialize(ComposeContentPageViewModel page, ComposeEditorHost host, string automationPrefix, Action<Task> watch)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(host);
        if (_page is not null)
        {
            throw new InvalidOperationException("The editor view is initialized once.");
        }

        _page = page;
        _watch = watch;
        DataContext = page;
        AutomationProperties.SetAutomationId(List, automationPrefix + ".List");
        AutomationProperties.SetAutomationId(NewButton, automationPrefix + ".New");
        AutomationProperties.SetAutomationId(NameBox, automationPrefix + ".Name");
        AutomationProperties.SetAutomationId(EditorRegion, automationPrefix + ".Editor");
        AutomationProperties.SetAutomationId(SaveButton, automationPrefix + ".Save");
        AutomationProperties.SetAutomationId(DeleteButton, automationPrefix + ".Delete");
        AutomationProperties.SetName(NameBox, ComposeManagementStrings.Get("Field.Name"));
        LabelToolbar();
        if (page is TemplatesPageViewModel templates)
        {
            AutomationProperties.SetName(List, templates.ListLabel);
            AutomationProperties.SetName(EditorRegion, templates.EditorLabel);
            SubjectPanel.Visibility = Visibility.Visible;
            SubjectBox.SetBinding(TextBox.TextProperty, new Binding(nameof(TemplatesPageViewModel.Subject)) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
            AutomationProperties.SetAutomationId(SubjectBox, automationPrefix + ".Subject");
            AutomationProperties.SetName(SubjectBox, ComposeManagementStrings.Get("Field.Subject"));
            HelpText.Text = templates.VariablesHelp;
            HelpText.Visibility = Visibility.Visible;
            CreateFromDraftButton.Command = templates.CreateFromDraftCommand;
            CreateFromDraftButton.Visibility = Visibility.Visible;
            AutomationProperties.SetAutomationId(CreateFromDraftButton, automationPrefix + ".CreateFromDraft");
            EmptyText.Text = ComposeManagementStrings.Get("Templates.Empty");
        }
        else if (page is SignaturesPageViewModel signatures)
        {
            AutomationProperties.SetName(List, signatures.ListLabel);
            AutomationProperties.SetName(EditorRegion, signatures.EditorLabel);
            EmptyText.Text = ComposeManagementStrings.Get("Signatures.Empty");
        }

        page.Items.CollectionChanged += (_, _) => UpdateEmpty();
        UpdateEmpty();
        _editor = host.Attach(EditorRegion);
        page.AttachEditor(_editor.Editor);
    }

    /// <summary>卸下編輯器並釋放網頁區。</summary>
    public void Release()
    {
        _page?.DetachEditor();
        _editor?.Dispose();
        _editor = null;
    }

    private void UpdateEmpty() => EmptyText.Visibility = _page?.Items.Count > 0 ? Visibility.Collapsed : Visibility.Visible;

    private void LabelToolbar()
    {
        foreach (ToggleButton toggle in Toolbar.Children.OfType<ToggleButton>())
        {
            string title = (string)toggle.Tag switch
            {
                "format.bold" => ComposeManagementStrings.Get("Toolbar.Bold"),
                "format.italic" => ComposeManagementStrings.Get("Toolbar.Italic"),
                "format.underline" => ComposeManagementStrings.Get("Toolbar.Underline"),
                "format.strike" => ComposeManagementStrings.Get("Toolbar.Strike"),
                "format.bulletList" => ComposeManagementStrings.Get("Toolbar.BulletList"),
                "format.orderedList" => ComposeManagementStrings.Get("Toolbar.OrderedList"),
                "format.link" => ComposeManagementStrings.Get("Toolbar.Link"),
                _ => ComposeManagementStrings.Get("Toolbar.Clear"),
            };
            AutomationProperties.SetName(toggle, title);
            toggle.ToolTip = title;
        }

        Label(ColorButton, ComposeStrings.Get("Toolbar.Color"));
        Label(SizeButton, ComposeStrings.Get("Toolbar.Size"));
        Label(ImageButton, ComposeStrings.Get("Toolbar.InsertImage"));
    }

    private static void Label(FrameworkElement element, string text)
    {
        AutomationProperties.SetName(element, text);
        element.ToolTip = text;
    }

    private void OnFormatClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string commandId } && _page is { } page)
        {
            Watch(page.RunFormatAsync(commandId));
        }
    }

    private void OnColorClick(object sender, RoutedEventArgs e)
    {
        ContextMenu menu = Menu(ColorButton);
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Color.Default"), () => _page?.SetColorAsync(null), _page?.Toolbar.Color is null));
        for (int i = 0; i < Colors.Length; i++)
        {
            string color = Colors[i];
            menu.Items.Add(Item(ComposeStrings.Format("Toolbar.Color.Item", i + 1), () => _page?.SetColorAsync(color), _page?.Toolbar.Color == color));
        }

        menu.IsOpen = true;
    }

    private void OnSizeClick(object sender, RoutedEventArgs e)
    {
        ContextMenu menu = Menu(SizeButton);
        string? current = _page?.Toolbar.Size;
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Small"), () => _page?.SetFontSizeAsync("small"), current == "small"));
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Normal"), () => _page?.SetFontSizeAsync(null), current is null));
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Large"), () => _page?.SetFontSizeAsync("large"), current == "large"));
        menu.Items.Add(Item(ComposeStrings.Get("Toolbar.Size.Huge"), () => _page?.SetFontSizeAsync("huge"), current == "huge"));
        menu.IsOpen = true;
    }

    private void OnLinkClick(object sender, RoutedEventArgs e)
    {
        LinkButton.IsChecked = _page?.Toolbar.IsLink == true;
        LinkAddress.Text = _page?.Toolbar.Link ?? string.Empty;
        LinkError.Visibility = Visibility.Collapsed;
        RemoveLinkButton.Visibility = _page?.Toolbar.IsLink == true ? Visibility.Visible : Visibility.Collapsed;
        LinkFlyout.IsOpen = true;
    }

    private async void OnApplyLinkClick(object sender, RoutedEventArgs e)
    {
        if (_page is not { } page)
        {
            return;
        }

        if (!await page.SetLinkAsync(LinkAddress.Text))
        {
            LinkError.Visibility = Visibility.Visible;
            return;
        }

        LinkFlyout.IsOpen = false;
        page.Editor?.Focus(ComposeEditorFocusPosition.Restore);
    }

    private void OnRemoveLinkClick(object sender, RoutedEventArgs e)
    {
        LinkFlyout.IsOpen = false;
        if (_page is { } page)
        {
            Watch(page.RemoveLinkAsync());
            page.Editor?.Focus(ComposeEditorFocusPosition.Restore);
        }
    }

    private void OnInsertImageClick(object sender, RoutedEventArgs e)
    {
        if (_page is not { } page)
        {
            return;
        }

        var dialog = new OpenFileDialog
        {
            Multiselect = false,
            Title = ComposeStrings.Get("Dialog.Image"),
            Filter = ComposeStrings.Get("Dialog.ImageFilter") + "|*.png;*.jpg;*.jpeg;*.gif;*.webp",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true)
        {
            return;
        }

        string path = dialog.FileName;
        Watch(InsertImageAsync(page, path));
    }

    private static async Task InsertImageAsync(ComposeContentPageViewModel page, string path)
    {
        byte[] content;
        try
        {
            content = await File.ReadAllBytesAsync(path).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return;
        }

        await page.InsertImageAsync(Path.GetFileName(path), content).ConfigureAwait(true);
    }

    private static ContextMenu Menu(UIElement target) => new() { PlacementTarget = target, Placement = PlacementMode.Bottom };

    private MenuItem Item(string header, Func<Task?> run, bool isChecked)
    {
        MenuItem item = new() { Header = header, IsCheckable = false, IsChecked = isChecked };
        item.Click += (_, _) =>
        {
            if (run() is { } work)
            {
                Watch(work);
            }
        };
        return item;
    }

    private void Watch(Task work) => _watch?.Invoke(work);
}
