using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using MailDesk.DesignSystem.Controls;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Views;

/// <summary>
/// 快速設定：主題、密度、字級與閱讀窗格的位置，以及開啟設定中心的「所有設定」。每一項變更立即經由擁有者
/// （外觀與版面）套用並保存；設定中心、命令或檢視選項選單改變它們時，這裡立即重新顯示。
/// </summary>
internal sealed partial class SettingsFlyoutView : UserControl
{
    private static readonly ThemePreference[] Themes = [ThemePreference.System, ThemePreference.Light, ThemePreference.Dark];
    private static readonly Density[] Densities = [Density.Standard, Density.Compact];

    private static readonly TextSize[] TextSizes =
        [TextSize.Small, TextSize.Standard, TextSize.Large, TextSize.ExtraLarge, TextSize.Largest];

    private static readonly ReadingPanePosition[] ReadingPanes =
        [ReadingPanePosition.Right, ReadingPanePosition.Bottom, ReadingPanePosition.Off];

    private bool _updating;

    public SettingsFlyoutView()
    {
        InitializeComponent();
        ThemeChoice.ItemsSource = Labels("ThemeSystem", "ThemeLight", "ThemeDark");
        DensityChoice.ItemsSource = Labels("DensityStandard", "DensityCompact");
        TextSizeChoice.ItemsSource = Labels("TextSizeSmall", "TextSizeStandard", "TextSizeLarge", "TextSizeExtraLarge", "TextSizeLargest");
        ReadingPaneChoice.ItemsSource = Labels("ReadingPaneRight", "ReadingPaneBottom", "ReadingPaneOff");

        ThemeChoice.SelectionChanged += (_, _) => Apply(ThemeChoice, Themes, value => Context?.Appearance.SetTheme(value));
        DensityChoice.SelectionChanged += (_, _) => Apply(DensityChoice, Densities, value => Context?.Appearance.SetDensity(value));
        TextSizeChoice.SelectionChanged += (_, _) => Apply(TextSizeChoice, TextSizes, value => Context?.Appearance.SetTextSize(value));
        ReadingPaneChoice.SelectionChanged += (_, _) => Apply(ReadingPaneChoice, ReadingPanes, SetReadingPane);

        DataContextChanged += OnDataContextChanged;
    }

    /// <summary>「所有設定」：承載者收起飛出視窗；設定中心由這個檢視以「設定」命令開啟。</summary>
    public event EventHandler? AllSettingsRequested;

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
        DensityChoice.SelectedIndex = Array.IndexOf(Densities, context.Appearance.Density);
        TextSizeChoice.SelectedIndex = Array.IndexOf(TextSizes, context.Appearance.TextSize);
        ReadingPaneChoice.SelectedIndex = Array.IndexOf(ReadingPanes, context.Shell.ReadingPanePosition);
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

    private void OnAllSettings(object sender, RoutedEventArgs e)
    {
        AllSettingsRequested?.Invoke(this, EventArgs.Empty);
        Context?.Execute(CommandIds.Settings);
    }
}
