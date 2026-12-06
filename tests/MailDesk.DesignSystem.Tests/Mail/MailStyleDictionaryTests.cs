using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Media;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests.Mail;

/// <summary>每個郵件元件的樣式字典都能單獨載入，並在三種主題與各種互動狀態下套用而不丟出例外。</summary>
public sealed class MailStyleDictionaryTests
{
    private static readonly string[] Names =
    [
        "Shared", "Identity", "StatusTag", "MailRow", "MailList", "SearchBox", "Batch", "Attachment", "Recipient", "EmptyState", "InlineNotice", "NavItem",
    ];

    public static TheoryData<string> Dictionaries => new(Names);

    [Theory]
    [MemberData(nameof(Dictionaries))]
    public void Each_dictionary_loads_on_its_own(string name)
    {
        int count = WpfThread.Invoke(_ =>
        {
            var dictionary = new ResourceDictionary { Source = new Uri($"pack://application:,,,/MailDesk.DesignSystem;component/Mail/{name}.xaml") };

            // 讀出每個值，延遲載入的樣式與範本也會在這裡建立
            return dictionary.Keys.Cast<object>().Count(key => dictionary[key] is not null);
        });

        Assert.True(count > 0);
    }

    [Fact]
    public void The_aggregate_dictionary_merges_every_component_dictionary()
    {
        string[] merged = WpfThread.Invoke(_ =>
        {
            var dictionary = new ResourceDictionary { Source = new Uri("pack://application:,,,/MailDesk.DesignSystem;component/Mail/MailComponents.xaml") };
            return dictionary.MergedDictionaries.Select(child => Path.GetFileNameWithoutExtension(child.Source.OriginalString)).ToArray();
        });

        Assert.Equal(Names, merged);
    }

    [Theory]
    [InlineData(ThemePreference.Light)]
    [InlineData(ThemePreference.Dark)]
    [InlineData(ThemePreference.HighContrast)]
    public void Every_component_applies_its_template_in_every_theme_and_state(ThemePreference theme)
    {
        List<string> failures = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light with { Theme = theme });
            List<string> problems = [];
            foreach (InteractionPreview preview in new[] { InteractionPreview.None, InteractionPreview.Hover | InteractionPreview.Pressed | InteractionPreview.Focus })
            {
                foreach ((string label, Func<FrameworkElement> create, double width) in Samples())
                {
                    try
                    {
                        FrameworkElement element = create();
                        InteractionState.SetPreview(element, preview);
                        MailTestHost.Layout(element, width);
                        if (element is Control control && (control.Template is null || VisualTreeHelper.GetChildrenCount(control) == 0))
                        {
                            problems.Add($"{label}: no template was applied.");
                        }
                    }
                    catch (Exception exception) when (exception is not OutOfMemoryException)
                    {
                        problems.Add($"{label} ({preview}): {exception.GetType().Name}: {exception.Message}");
                    }
                }
            }

            service.Apply(MailTestHost.Light);
            return problems;
        });

        Assert.True(failures.Count == 0, string.Join(Environment.NewLine, failures));
    }

    [Fact]
    public void Every_component_except_the_avatar_has_an_automation_name()
    {
        List<string> unnamed = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            List<string> missing = [];
            foreach ((string label, Func<FrameworkElement> create, double width) in Samples())
            {
                FrameworkElement element = MailTestHost.Layout(create(), width);
                AutomationPeer? peer = UIElementAutomationPeer.CreatePeerForElement(element);
                bool hidden = element is Avatar;
                if (hidden ? peer?.IsControlElement() != false : string.IsNullOrWhiteSpace(peer?.GetName()))
                {
                    missing.Add(label);
                }
            }

            return missing;
        });

        Assert.True(unnamed.Count == 0, "Without an automation name: " + string.Join(", ", unnamed));
    }

    internal static IEnumerable<(string Label, Func<FrameworkElement> Create, double Width)> Samples()
    {
        CommandItem[] commands =
        [
            new() { Id = "mail.archive", Label = "封存", Icon = "Archive20" },
            new() { Id = "mail.delete", Label = "刪除", Icon = "Delete20", UnavailableReason = "範例資料僅供瀏覽", Detail = "會處理 3 個、略過 2 個" },
            new() { Id = "mail.markRead", Label = "標為已讀" },
        ];

        yield return ("avatar with initials", () => new Avatar { DisplayName = "王小明", Address = "ming@example.com", Identity = 3, Size = AvatarSize.Large }, 100);
        yield return ("avatar without a name", () => new Avatar { Size = AvatarSize.Small }, 100);
        yield return ("account tag", () => new AccountTag { AccountName = "Work account", Identity = 2 }, 100);
        foreach (double width in new[] { 380d, 720d })
        {
            yield return ($"mail row at {width}", () => new MailRow
            {
                Sender = "王小明",
                Subject = "Quarterly report",
                Preview = "Please review the attached draft before Friday.",
                TimeText = "14:32",
                TimeFullText = "2026-12-01 14:32",
                IsUnread = true,
                ThreadCount = 3,
                HasAttachment = true,
                IsStarred = true,
                IsPendingSync = true,
                NeedsAttention = true,
                HasDraft = true,
                AccountName = "Work",
                AccountIdentity = 4,
                AvatarName = "王小明",
                AvatarAddress = "ming@example.com",
                IsSelected = true,
                IsRegionFocused = true,
                IsLead = true,
                ShowCheckBox = true,
                QuickActions = commands,
            }, width);
            yield return ($"mail row without subject at {width}", () => new MailRow { Sender = "noreply@example.com" }, width);
        }

        yield return ("date group header", () => new DateGroupHeader { Title = "Today" }, 380);
        yield return ("filter chip", () => new FilterChip { Content = "Unread", Count = 1200, IsChecked = true }, 200);
        yield return ("filter bar", () => Named(new FilterBar { Items = { new FilterChip { Content = "All", IsChecked = true }, new FilterChip { Content = "Unread", Count = 3 } } }, "Filters"), 380);
        yield return ("search box", () => new MailSearchBox
        {
            Scopes = new[] { new SearchChipItem { Label = "Inbox" }, new SearchChipItem { Label = "All mail", IsRemovable = false } },
            Conditions = new[] { new SearchChipItem { Label = "From: Ming" }, new SearchChipItem { Label = "after:2026-13-01", Problem = "Not a date" } },
            Text = "report",
            PlaceholderText = "Search mail",
            IsBusy = true,
            Suggestions = new[] { "report 2026", "reports from Ming" },
        }, 480);
        yield return ("batch command bar", () => Named(new BatchCommandBar { ItemsSource = commands }, "Selection commands"), 600);
        yield return ("batch panel", () => new BatchPanel { Heading = "3 conversations selected", AccountSummary = "From 2 accounts", ScopeDescription = "Loaded items only", Commands = commands }, 600);
        yield return ("attachment", () => new AttachmentItem
        {
            FileName = "quarterly-report-final-version.pdf",
            SizeText = "2.4 MB",
            State = AttachmentState.Downloading,
            Progress = 40,
            IsDangerous = true,
            Actions = commands,
        }, 320);
        yield return ("failed attachment", () => new AttachmentItem { FileName = "setup.exe", State = AttachmentState.Failed }, 320);
        yield return ("recipient", () => new RecipientChip { DisplayName = "王小明", Address = "ming@example.com", IsSelected = true, Problem = RecipientProblem.Invalid }, 300);
        yield return ("duplicate recipient", () => new RecipientChip { Address = "ming@example.com", Problem = RecipientProblem.Duplicate }, 300);
        yield return ("empty state", () => new EmptyState { Icon = "Mail48", Title = "No mail", Description = "Nothing here yet.", PrimaryAction = commands[0], SecondaryAction = commands[2] }, 500);
        foreach (NoticeSeverity severity in Enum.GetValues<NoticeSeverity>())
        {
            yield return ($"{severity} notice", () => new InlineNotice { Severity = severity, Title = "Title", Message = "Message", Actions = commands[..2], DismissCommand = new NoCommand() }, 500);
        }

        foreach (StatusTagVariant variant in Enum.GetValues<StatusTagVariant>())
        {
            yield return ($"{variant} status tag", () => new StatusTag { Text = "Draft", Variant = variant, Icon = "Drafts16" }, 200);
        }

        yield return ("nav item", () => new NavItem { Icon = "Folder20", Label = "Inbox", Count = 3, IsCurrent = true, IsExpandable = true, IsExpanded = true, Level = 2, IsDropTarget = true }, 240);
        yield return ("nav item with attention count", () => new NavItem { Icon = "Warning20", Label = "Needs attention", Count = 1000, IsCountAttention = true }, 240);
    }

    private static T Named<T>(T element, string name)
        where T : FrameworkElement
    {
        AutomationProperties.SetName(element, name);
        return element;
    }

    /// <summary>沒有作用的命令，讓需要命令才顯示的按鈕出現。</summary>
    internal sealed class NoCommand : System.Windows.Input.ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter)
        {
        }
    }
}
