using System.ComponentModel;
using System.Windows;
using Wpf.Ui.Appearance;

namespace MailDesk.DesignSystem.Mail;

/// <summary>
/// 目前是否使用高對比主題。
/// </summary>
/// <remarks>
/// 高對比的色彩 token 都對應到系統色，多數外觀不需要另外處理；但有些表達方式本身要換：
/// 頭像改為外框，Highlight 底色（選取與滑過）上的所有文字與圖示改用 HighlightText。
/// 這些元件的樣式把 <see cref="IsHighContrastProperty"/> 繫結到 <see cref="Current"/> 的 <see cref="IsActive"/>，
/// 再以觸發條件切換。判斷依據是主題服務套用給 WPF-UI 的主題，所以 Gallery 強制高對比時也成立。
/// </remarks>
public sealed class HighContrastMode : INotifyPropertyChanged
{
    public static readonly DependencyProperty IsHighContrastProperty = DependencyProperty.RegisterAttached(
        "IsHighContrast", typeof(bool), typeof(HighContrastMode), new PropertyMetadata(false));

    private HighContrastMode()
    {
        IsActive = ApplicationThemeManager.IsHighContrast();

        // 整個程序只有這一個執行個體，訂閱靜態事件不會造成任何元素無法回收
        ApplicationThemeManager.Changed += (_, _) => Update();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static HighContrastMode Current { get; } = new();

    public bool IsActive { get; private set; }

    public static bool GetIsHighContrast(DependencyObject element) => (bool)element.GetValue(IsHighContrastProperty);

    public static void SetIsHighContrast(DependencyObject element, bool value) => element.SetValue(IsHighContrastProperty, value);

    private void Update()
    {
        bool active = ApplicationThemeManager.IsHighContrast();
        if (active != IsActive)
        {
            IsActive = active;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
    }
}
