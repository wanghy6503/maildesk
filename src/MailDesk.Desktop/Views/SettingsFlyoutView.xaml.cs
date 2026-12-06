using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using MailDesk.Core.Settings;
using MailDesk.Core.Snooze;
using MailDesk.DesignSystem.Controls;
using MailDesk.Desktop.Shell;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Feedback;
using MailDesk.Presentation.Operations;
using MailDesk.Presentation.Settings;
using MailDesk.Presentation.Snooze;
using MailDesk.Presentation.Workspace;

namespace MailDesk.Desktop.Views;

/// <summary>
/// 設定飛出視窗：外觀、閱讀窗格的位置、自動標已讀、快速動作、快捷鍵範本、閱讀與中文顯示（自己繫結它的呈現模型），以及規則與 AI 設定的入口。
/// 每一項變更立即套用並保存。
/// </summary>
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

    private readonly List<ComboBox> _quickActionSlots = [];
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
        AutoMarkReadChoice.ItemsSource = AutoMarkRead.Choices.Select(AutoMarkRead.ChoiceName).ToArray();
        CreateQuickActionSlots();

        ThemeChoice.SelectionChanged += (_, _) => Apply(ThemeChoice, Themes, value => Context?.Appearance.SetTheme(value));
        AccentChoice.SelectionChanged += (_, _) => Apply(AccentChoice, Accents, value => Context?.Appearance.SetAccentColor(value));
        DensityChoice.SelectionChanged += (_, _) => Apply(DensityChoice, Densities, value => Context?.Appearance.SetDensity(value));
        TextSizeChoice.SelectionChanged += (_, _) => Apply(TextSizeChoice, TextSizes, value => Context?.Appearance.SetTextSize(value));
        ReadingPaneChoice.SelectionChanged += (_, _) => Apply(ReadingPaneChoice, ReadingPanes, value => SetReadingPane(value));
        TemplateChoice.SelectionChanged += (_, _) => Apply(TemplateChoice, Templates, SetTemplate);
        AutoMarkReadChoice.SelectionChanged += (_, _) => Apply(AutoMarkReadChoice, [.. AutoMarkRead.Choices], SetAutoMarkRead);
        SingleKeySwitch.Checked += (_, _) => SetSingleKey(true);
        SingleKeySwitch.Unchecked += (_, _) => SetSingleKey(false);
        WakeOnReplyCard.Header = SnoozeCommands.WakeOnReplyLabel;
        WakeOnReplyCard.Description = SnoozeCommands.LocalOnlyText;
        WakeOnReplySwitch.Checked += (_, _) => SetWakeOnReply(true);
        WakeOnReplySwitch.Unchecked += (_, _) => SetWakeOnReply(false);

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
        RulesCard.Visibility = context.Options.SampleData ? Visibility.Collapsed : Visibility.Visible;
        AiCard.Visibility = context.Options.SampleData ? Visibility.Collapsed : Visibility.Visible;

        // 沒有操作日誌時（範例資料）沒有自動標已讀與快速動作，不顯示它們的設定
        AutoMarkRead? autoMarkRead = context.MailOperations.AutoMarkRead;
        AutoMarkReadCard.Visibility = autoMarkRead is null ? Visibility.Collapsed : Visibility.Visible;
        AutoMarkReadChoice.SelectedIndex = autoMarkRead is null ? -1 : AutoMarkRead.Choices.ToList().IndexOf(autoMarkRead.Setting);

        // 以範例資料啟動時沒有稍後處理，不顯示它的設定
        ISnoozeService? snooze = context.Snooze.Service;
        WakeOnReplyCard.Visibility = snooze is null ? Visibility.Collapsed : Visibility.Visible;
        WakeOnReplySwitch.IsChecked = snooze?.WakesOnReply ?? false;

        QuickActionsViewModel? quickActions = context.MailOperations.QuickActions;
        QuickActionsCard.Visibility = quickActions is null ? Visibility.Collapsed : Visibility.Visible;
        IReadOnlyList<QuickAction> chosen = quickActions?.Chosen ?? [];
        for (int slot = 0; slot < _quickActionSlots.Count; slot++)
        {
            // 第 0 個選項是「不顯示」，之後依 QuickActionsViewModel.Choices 的順序
            _quickActionSlots[slot].SelectedIndex = slot < chosen.Count ? QuickActionsViewModel.Choices.ToList().IndexOf(chosen[slot]) + 1 : 0;
        }

        _updating = false;
    }

    private void CreateQuickActionSlots()
    {
        string[] options = [QuickActionsViewModel.NoChoiceName, .. QuickActionsViewModel.Choices.Select(QuickActionsViewModel.ChoiceName)];
        for (int slot = 1; slot <= QuickActionPreferences.Limit; slot++)
        {
            var box = new ComboBox { ItemsSource = options, Margin = new Thickness(0, slot == 1 ? 0 : 4, 0, 0), MinWidth = 180 };
            AutomationProperties.SetAutomationId(box, "MailDesk.Settings.QuickAction" + slot.ToString(CultureInfo.InvariantCulture));
            AutomationProperties.SetName(box, QuickActionsViewModel.SlotName(slot));
            box.SelectionChanged += (_, _) => SetQuickActions();
            _quickActionSlots.Add(box);
            QuickActionSlots.Children.Add(box);
        }
    }

    private void SetQuickActions()
    {
        if (_updating || Context?.MailOperations.QuickActions is not { } quickActions)
        {
            return;
        }

        quickActions.Choose(
        [
            .. _quickActionSlots
                .Where(box => box.SelectedIndex > 0)
                .Select(box => QuickActionsViewModel.Choices[box.SelectedIndex - 1]),
        ]);

        // 重複的動作只留第一個；重新顯示實際生效的選擇
        Refresh();
    }

    private void SetAutoMarkRead(AutoMarkReadDelay delay)
    {
        if (Context?.MailOperations.AutoMarkRead is { } autoMarkRead)
        {
            autoMarkRead.Setting = delay;
        }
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

    private void OnManageRules(object sender, RoutedEventArgs e) => Context?.Execute(CommandIds.ManageRules);

    private void OnAiSettings(object sender, RoutedEventArgs e) => Context?.Execute(CommandIds.AiSettings);

    private void SetSingleKey(bool enabled)
    {
        if (!_updating)
        {
            Context?.Shortcuts.SetSingleKeyShortcuts(enabled);
        }
    }

    private void SetWakeOnReply(bool enabled)
    {
        if (!_updating)
        {
            Context?.Snooze.Service?.SetWakesOnReply(enabled);
        }
    }
}
