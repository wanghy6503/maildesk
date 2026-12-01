using System.Windows;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests;

public sealed class WpfUiBridgeTests
{
    /// <summary>
    /// WPF-UI 的字典沒有定義、而是由它的強調色管理員在執行期直接寫進應用程式資源的鍵；它的控制項樣板仍然參考這些鍵。
    /// 主題服務停用了那個管理員（否則它寫入的值會蓋過橋接），因此由橋接定義。
    /// </summary>
    private static readonly string[] WrittenByAccentManager =
        ["AccentFillColorDefault", "AccentFillColorSecondary", "AccentFillColorTertiary", "SystemAccentBrush"];

    [Fact]
    public void Every_bridged_key_exists_in_the_WPF_UI_dictionaries()
    {
        // WPF-UI 改名或移除某個鍵時，橋接會靜默失效；以它實際的字典內容確認每個鍵仍然存在
        string[] missing = WpfThread.Invoke(_ =>
        {
            HashSet<object> keys =
            [
                .. Keys("/Wpf.Ui;component/Resources/Theme/Light.xaml"),
                .. Keys("/Wpf.Ui;component/Resources/Wpf.Ui.xaml"),
                .. WrittenByAccentManager,
            ];
            return WpfUiBridge.ColorKeys.Concat(WpfUiBridge.BrushKeys)
                .Select(pair => pair.Key)
                .Where(key => !keys.Contains(key))
                .ToArray();
        });

        Assert.Empty(missing);
    }

    [Fact]
    public void Every_bridged_key_points_to_a_defined_color_token()
    {
        HashSet<string> tokens = [.. Repository.Tokens.Colors.Select(token => token.Name)];

        Assert.DoesNotContain(WpfUiBridge.ColorKeys.Concat(WpfUiBridge.BrushKeys), pair => !tokens.Contains(pair.Value));
    }

    [Fact]
    public void Each_WPF_UI_key_is_bridged_once()
    {
        string[] keys = [.. WpfUiBridge.ColorKeys.Concat(WpfUiBridge.BrushKeys).Select(pair => pair.Key)];

        Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
    }

    private static IEnumerable<object> Keys(string path)
    {
        var dictionary = (ResourceDictionary)Application.LoadComponent(new Uri(path, UriKind.Relative));
        return All(dictionary);

        static IEnumerable<object> All(ResourceDictionary dictionary) =>
            dictionary.Keys.Cast<object>().Concat(dictionary.MergedDictionaries.SelectMany(All));
    }
}
