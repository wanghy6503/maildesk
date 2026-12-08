using System.Windows;
using MailDesk.DesignSystem.Mail;
using MailDesk.DesignSystem.Tests.Mail;

namespace MailDesk.DesignSystem.Tests.Accessibility;

/// <summary>
/// 高對比以可替換的來源決定，測試以假的來源切換，不改變這台電腦的系統設定。
/// 切換時介面立即改變：頭像不再使用識別色，改以外框與文字色呈現。
/// </summary>
public sealed class HighContrastTests
{
    [Fact]
    public void The_mode_follows_the_source_and_reports_every_change()
    {
        (bool before, bool afterOn, bool afterOff, int changes) = WpfThread.Invoke(_ =>
        {
            var source = new FakeSource();
            int count = 0;
            void Count(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => count++;

            // 換上來源時若原本的來源是開著的（其他測試可能套用過高對比主題），換的那一下本身就是一次變更；
            // 這裡只數假的來源之後的變更
            using (HighContrastMode.Current.UseSource(source))
            {
                HighContrastMode.Current.PropertyChanged += Count;
                try
                {
                    bool initial = HighContrastMode.Current.IsActive;
                    source.Set(true);
                    bool on = HighContrastMode.Current.IsActive;
                    source.Set(false);
                    return (initial, on, HighContrastMode.Current.IsActive, count);
                }
                finally
                {
                    HighContrastMode.Current.PropertyChanged -= Count;
                }
            }
        });

        Assert.False(before);
        Assert.True(afterOn);
        Assert.False(afterOff);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Turning_high_contrast_on_makes_the_avatar_drop_its_identity_colour_for_an_outline()
    {
        (Visibility circleBefore, Visibility outlineBefore, Visibility circleAfter, Visibility outlineAfter) =
            WpfThread.Invoke(_ =>
            {
                var source = new FakeSource();
                using (HighContrastMode.Current.UseSource(source))
                {
                    var avatar = new Avatar { DisplayName = "Ming", Address = "ming@example.com" };
                    MailTestHost.Layout(avatar, width: 64);
                    (Visibility, Visibility) Read() => (
                        MailTestHost.Part<FrameworkElement>(avatar, "PART_Circle").Visibility,
                        MailTestHost.Part<FrameworkElement>(avatar, "Outline").Visibility);

                    (Visibility circle, Visibility outline) = Read();
                    source.Set(true);
                    MailTestHost.Relayout(avatar);
                    (Visibility highContrastCircle, Visibility highContrastOutline) = Read();
                    return (circle, outline, highContrastCircle, highContrastOutline);
                }
            });

        Assert.Equal(Visibility.Visible, circleBefore);
        Assert.NotEqual(Visibility.Visible, outlineBefore);
        Assert.NotEqual(Visibility.Visible, circleAfter);
        Assert.Equal(Visibility.Visible, outlineAfter);
    }

    [Fact]
    public void The_original_source_comes_back_once_the_fake_one_is_released()
    {
        (bool original, bool fake, bool restored) = WpfThread.Invoke(_ =>
        {
            bool before = HighContrastMode.Current.IsActive;
            var source = new FakeSource();
            bool during;
            using (HighContrastMode.Current.UseSource(source))
            {
                source.Set(!before);
                during = HighContrastMode.Current.IsActive;
            }

            return (before, during, HighContrastMode.Current.IsActive);
        });

        // 原本的來源是主題服務目前套用的主題（其他測試可能套用過高對比主題），換回之後狀態回到換之前的值
        Assert.Equal(!original, fake);
        Assert.Equal(original, restored);
    }

    private sealed class FakeSource : IHighContrastSource
    {
        public event EventHandler? Changed;

        public bool IsActive { get; private set; }

        public void Set(bool active)
        {
            IsActive = active;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }
}
