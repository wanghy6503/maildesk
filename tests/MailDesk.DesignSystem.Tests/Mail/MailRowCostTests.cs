using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Interaction;
using MailDesk.DesignSystem.Mail;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests.Mail;

/// <summary>郵件列不使用陰影、模糊、透明度遮罩與動畫：逐列的昂貴效果在長清單中會拖慢捲動。</summary>
public sealed partial class MailRowCostTests
{
    [Theory]
    [InlineData(ThemePreference.Light, 380)]
    [InlineData(ThemePreference.Light, 720)]
    [InlineData(ThemePreference.Dark, 380)]
    [InlineData(ThemePreference.HighContrast, 720)]
    public void The_applied_visual_tree_has_no_effects_masks_or_storyboards(ThemePreference theme, double width)
    {
        List<string> findings = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light with { Theme = theme });
            List<string> problems = [];
            foreach (InteractionPreview preview in new[] { InteractionPreview.None, InteractionPreview.Hover | InteractionPreview.Focus })
            {
                var row = new MailRow
                {
                    Sender = "Ming",
                    Subject = "Report",
                    Preview = "Preview",
                    TimeText = "14:32",
                    IsUnread = true,
                    IsSelected = true,
                    IsRegionFocused = true,
                    HasDraft = true,
                    HasAttachment = true,
                    IsStarred = true,
                    IsPendingSync = true,
                    NeedsAttention = true,
                    ThreadCount = 4,
                    AccountName = "Work",
                    ShowCheckBox = true,
                    QuickActions = [new CommandItem { Id = "mail.archive", Label = "Archive", Icon = "Archive20" }],
                };
                InteractionState.SetPreview(row, preview);
                MailTestHost.Layout(row, width);
                foreach (DependencyObject element in MailTestHost.Descendants(row).Prepend(row))
                {
                    problems.AddRange(Inspect(element));
                }
            }

            service.Apply(MailTestHost.Light);
            return problems;
        });

        Assert.True(findings.Count == 0, string.Join(Environment.NewLine, findings));
    }

    [Theory]
    [InlineData("MailRow.xaml")]
    [InlineData("Identity.xaml")]
    [InlineData("StatusTag.xaml")]
    [InlineData("Shared.xaml")]
    public void The_row_dictionaries_declare_no_effects_masks_or_animations(string file)
    {
        string xaml = File.ReadAllText(Repository.PathOf($"src/MailDesk.DesignSystem/Mail/{file}"));

        Assert.Empty(ExpensiveMarkup().Matches(xaml).Select(match => match.Value));
    }

    private static IEnumerable<string> Inspect(DependencyObject element)
    {
        string name = element is FrameworkElement { Name.Length: > 0 } named ? $"{element.GetType().Name} '{named.Name}'" : element.GetType().Name;
        if (element is UIElement { Effect: not null })
        {
            yield return $"{name} has an effect.";
        }

        if (element is UIElement { OpacityMask: not null })
        {
            yield return $"{name} has an opacity mask.";
        }

        if (element is Control control)
        {
            IEnumerable<TriggerBase> triggers = [.. control.Template?.Triggers ?? Enumerable.Empty<TriggerBase>(), .. control.Style?.Triggers ?? Enumerable.Empty<TriggerBase>()];
            if (triggers.Any(trigger => trigger is EventTrigger || trigger.EnterActions.Count > 0 || trigger.ExitActions.Count > 0))
            {
                yield return $"{name} starts storyboards from its triggers.";
            }
        }
    }

    [GeneratedRegex(@"Storyboard|Animation|Effect|OpacityMask|BitmapCache|DropShadow|Blur", RegexOptions.CultureInvariant)]
    private static partial Regex ExpensiveMarkup();
}
