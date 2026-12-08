using System.ComponentModel;
using System.Windows;
using Wpf.Ui.Appearance;

namespace MailDesk.DesignSystem.Mail;

/// <summary>高對比是否開啟的來源。</summary>
/// <remarks>
/// 正式執行時是主題服務套用給 WPF-UI 的主題；測試以假的來源切換，不去動這台電腦的系統設定。
/// </remarks>
public interface IHighContrastSource
{
    /// <summary>目前是否使用高對比主題。</summary>
    bool IsActive { get; }

    /// <summary><see cref="IsActive"/> 可能改變時發出。</summary>
    event EventHandler? Changed;
}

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

    private IHighContrastSource _source;

    private HighContrastMode()
    {
        _source = new ApplicationThemeSource();
        _source.Changed += OnSourceChanged;
        IsActive = _source.IsActive;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public static HighContrastMode Current { get; } = new();

    public bool IsActive { get; private set; }

    public static bool GetIsHighContrast(DependencyObject element) => (bool)element.GetValue(IsHighContrastProperty);

    public static void SetIsHighContrast(DependencyObject element, bool value) => element.SetValue(IsHighContrastProperty, value);

    /// <summary>
    /// 改用另一個來源並立即套用；處置回傳的物件會換回原本的來源。測試以它切換高對比，不改變系統設定。
    /// </summary>
    public IDisposable UseSource(IHighContrastSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        IHighContrastSource previous = _source;
        previous.Changed -= OnSourceChanged;
        _source = source;
        _source.Changed += OnSourceChanged;
        Update();
        return new SourceScope(this, previous);
    }

    private void OnSourceChanged(object? sender, EventArgs e) => Update();

    private void Update()
    {
        bool active = _source.IsActive;
        if (active != IsActive)
        {
            IsActive = active;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsActive)));
        }
    }

    /// <summary>主題服務套用給 WPF-UI 的主題。</summary>
    private sealed class ApplicationThemeSource : IHighContrastSource
    {
        public ApplicationThemeSource() =>

            // 整個程序只有這一個執行個體，訂閱靜態事件不會造成任何元素無法回收
            ApplicationThemeManager.Changed += (_, _) => Changed?.Invoke(this, EventArgs.Empty);

        public event EventHandler? Changed;

        public bool IsActive => ApplicationThemeManager.IsHighContrast();
    }

    private sealed class SourceScope(HighContrastMode mode, IHighContrastSource previous) : IDisposable
    {
        private bool _restored;

        public void Dispose()
        {
            if (!_restored)
            {
                _restored = true;
                mode.UseSource(previous);
            }
        }
    }
}
