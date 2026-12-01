using System.ComponentModel;
using System.Windows.Controls;
using System.Windows.Data;
using MailDesk.DesignSystem.Theming;
using MailDesk.DesignSystem.Tokens;

namespace MailDesk.Gallery;

public partial class MainWindow
{
    private readonly ThemeService _theme;
    private bool _updatingChoices;

    public MainWindow(IReadOnlyList<GalleryPage> pages, ThemeService theme)
    {
        _theme = theme;
        InitializeComponent();

        _updatingChoices = true;
        Fill(ThemeChoice, theme.Settings.Theme,
            (ThemePreference.System, "跟隨系統"), (ThemePreference.Light, "淺色"), (ThemePreference.Dark, "深色"), (ThemePreference.HighContrast, "高對比"));
        Fill(AccentChoice, theme.Settings.Accent, (AccentSource.MailDeskBlue, "MailDesk 藍"), (AccentSource.System, "系統強調色"));
        Fill(DensityChoice, theme.Settings.Density, (Density.Standard, "標準"), (Density.Compact, "緊密"));
        Fill(FontScaleChoice, theme.Settings.FontScale, [.. Enum.GetValues<FontScale>().Select(scale =>
            (scale, $"{DesignTokens.Default.FontScale(scale.ToString()) * 100:0}%"))]);
        _updatingChoices = false;
        theme.Changed += (_, _) => ShowSettings(theme.Settings);

        ICollectionView view = CollectionViewSource.GetDefaultView(pages);
        view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(GalleryPage.Category)));
        PageList.ItemsSource = view;
        if (pages.Count > 0)
        {
            PageList.SelectedIndex = 0;
        }
    }

    /// <summary>建立並顯示一個頁面，即使它已經是目前的頁面也重新建立。</summary>
    public void Display(GalleryPage page)
    {
        PageHost.Child = page.Create();
        PageScroller.ScrollToTop();
        if (!Equals(PageList.SelectedItem, page))
        {
            _updatingChoices = true;
            PageList.SelectedItem = page;
            _updatingChoices = false;
        }
    }

    private static void Fill<T>(ComboBox box, T current, params (T Value, string Label)[] choices)
        where T : struct, Enum
    {
        foreach ((T value, string label) in choices)
        {
            box.Items.Add(new ComboBoxItem { Content = label, Tag = value, IsSelected = value.Equals(current) });
        }
    }

    private static T Selected<T>(ComboBox box) => (T)((ComboBoxItem)box.SelectedItem).Tag;

    private static void Select<T>(ComboBox box, T value)
        where T : struct, Enum => box.SelectedItem = box.Items.Cast<ComboBoxItem>().First(item => value.Equals(item.Tag));

    private void ShowSettings(AppearanceSettings settings)
    {
        _updatingChoices = true;
        Select(ThemeChoice, settings.Theme);
        Select(AccentChoice, settings.Accent);
        Select(DensityChoice, settings.Density);
        Select(FontScaleChoice, settings.FontScale);
        _updatingChoices = false;
    }

    private void OnAppearanceChosen(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingChoices)
        {
            return;
        }

        _theme.Apply(new AppearanceSettings(
            Selected<ThemePreference>(ThemeChoice),
            Selected<AccentSource>(AccentChoice),
            Selected<Density>(DensityChoice),
            Selected<FontScale>(FontScaleChoice)));
    }

    private void OnPageChosen(object sender, SelectionChangedEventArgs e)
    {
        if (!_updatingChoices && PageList.SelectedItem is GalleryPage page)
        {
            Display(page);
        }
    }
}
