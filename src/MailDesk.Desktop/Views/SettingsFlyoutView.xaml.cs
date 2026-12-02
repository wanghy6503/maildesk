using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Views;

/// <summary>設定飛出視窗：外觀、閱讀窗格的位置與快捷鍵範本。每一項變更立即套用並保存。</summary>
internal sealed partial class SettingsFlyoutView : UserControl
{
    private static readonly ThemePreference[] Themes = [ThemePreference.System, ThemePreference.Light, ThemePreference.Dark];
    private static readonly AccentColorSource[] Accents = [AccentColorSource.MailDeskBlue, AccentColorSource.System];
    private static readonly Density[] Densities = [Density.Standard, Density.Compact];

    private static readonly TextSize[] TextSizes =
        [TextSize.Small, TextSize.Standard, TextSize.Large, TextSize.ExtraLarge, TextSize.Largest];

    private static readonly ReadingPanePosition[] ReadingPanes =
        [ReadingPanePosition.Right, ReadingPanePosition.Bottom, ReadingPanePosition.Off];

    private static readonly ShortcutTemplate[] Templates = [ShortcutTemplate.Outlook, ShortcutTemplate.Gmail];

    private bool _updating;

    public SettingsFlyoutView()
    {
        InitializeComponent();
        ThemeChoice.ItemsSource = Labels("ThemeSystem", "ThemeLight", "ThemeDark");
        AccentChoice.ItemsSource = Labels("AccentMailDesk", "AccentSystem");
        DensityChoice.ItemsSource = Labels("DensityStandard", "DensityCompact");
        TextSizeChoice.ItemsSource = Labels("TextSizeSmall", "TextSizeStandard", "TextSizeLarge", "TextSizeExtraLarge", "TextSizeLargest");
        ReadingPaneChoice.ItemsSource = Labels("ReadingPaneRight", "ReadingPaneBottom", "ReadingPaneOff");
        TemplateChoice.ItemsSource = Labels("ShortcutTemplateOutlook", "ShortcutTemplateGmail");

        ThemeChoice.SelectionChanged += (_, _) => Apply(ThemeChoice, Themes, value => Context?.Appearance.SetTheme(value));
        AccentChoice.SelectionChanged += (_, _) => Apply(AccentChoice, Accents, value => Context?.Appearance.SetAccentColor(value));
        DensityChoice.SelectionChanged += (_, _) => Apply(DensityChoice, Densities, value => Context?.Appearance.SetDensity(value));
        TextSizeChoice.SelectionChanged += (_, _) => Apply(TextSizeChoice, TextSizes, value => Context?.Appearance.SetTextSize(value));
        ReadingPaneChoice.SelectionChanged += (_, _) => Apply(ReadingPaneChoice, ReadingPanes, value => SetReadingPane(value));
        TemplateChoice.SelectionChanged += (_, _) => Apply(TemplateChoice, Templates, SetTemplate);
        SingleKeySwitch.Checked += (_, _) => SetSingleKey(true);
        SingleKeySwitch.Unchecked += (_, _) => SetSingleKey(false);

        DataContextChanged += OnDataContextChanged;
    }

    private ShellContext? Context => DataContext as ShellContext;

    /// <summary>以目前的設定重新整理；飛出視窗每次開啟前呼叫。</summary>
    public void Refresh()
    {
        if (Context is not { } context)
        {
            return;
        }

        _updating = true;
        ThemeChoice.SelectedIndex = Array.IndexOf(Themes, context.Appearance.Theme);
        AccentChoice.SelectedIndex = Array.IndexOf(Accents, context.Appearance.AccentColor);
        DensityChoice.SelectedIndex = Array.IndexOf(Densities, context.Appearance.Density);
        TextSizeChoice.SelectedIndex = Array.IndexOf(TextSizes, context.Appearance.TextSize);
        ReadingPaneChoice.SelectedIndex = Array.IndexOf(ReadingPanes, context.Shell.ReadingPanePosition);
        TemplateChoice.SelectedIndex = Array.IndexOf(Templates, context.Shortcuts.Settings.Template);
        SingleKeySwitch.IsChecked = context.Shortcuts.Settings.SingleKeyShortcutsEnabled;
        _updating = false;
    }

    private static string[] Labels(params string[] keys) => [.. keys.Select(key => ShellStrings.Table[key])];

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is ShellContext old)
        {
            old.Appearance.PropertyChanged -= OnSettingChanged;
            old.Shell.PropertyChanged -= OnSettingChanged;
        }

        if (e.NewValue is ShellContext context)
        {
            context.Appearance.PropertyChanged += OnSettingChanged;
            context.Shell.PropertyChanged += OnSettingChanged;
        }

        Refresh();
    }

    private void OnSettingChanged(object? sender, PropertyChangedEventArgs e) => Refresh();

    private void Apply<T>(SegmentedControl control, T[] values, Action<T> apply)
    {
        if (!_updating && control.SelectedIndex >= 0 && control.SelectedIndex < values.Length)
        {
            apply(values[control.SelectedIndex]);
        }
    }

    private void SetReadingPane(ReadingPanePosition position)
    {
        if (Context is { } context)
        {
            context.Shell.ReadingPanePosition = position;
        }
    }

    private void SetTemplate(ShortcutTemplate template)
    {
        if (Context is not { } context)
        {
            return;
        }

        IReadOnlyList<ShortcutConflict> conflicts = context.Shortcuts.SetTemplate(template);
        if (conflicts.Any(conflict => conflict.IsError))
        {
            context.Toasts.Show(new Toast(ShellStrings.Table["ShortcutConflictMessage"]));
            Refresh();
        }
    }

    private void SetSingleKey(bool enabled)
    {
        if (!_updating)
        {
            Context?.Shortcuts.SetSingleKeyShortcuts(enabled);
        }
    }
}
