using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Shapes;
using MailDesk.DesignSystem.Mail;
using MailDesk.DesignSystem.Theming;

namespace MailDesk.DesignSystem.Tests.Mail;

public sealed class AvatarTests
{
    [Theory]
    [InlineData("林雅婷", "yating.lin@example.com", "林")]
    [InlineData("christopher hale", "chris.hale@example.com", "C")]
    [InlineData("Ünal Demir", null, "Ü")]
    [InlineData("\"Mei\" Tanaka", null, "M")]
    [InlineData("  王小明  ", null, "王")]
    [InlineData(null, "zoe.harper@example.com", "Z")]
    [InlineData("", "  42team@example.com", "4")]
    [InlineData("—", "ming@example.com", "M")]
    [InlineData("\U00020000字", null, "\U00020000")]
    [InlineData(null, null, "")]
    [InlineData("  ", "", "")]
    public void Initials_follow_the_naming_rules(string? name, string? address, string expected) =>
        Assert.Equal(expected, Avatar.InitialsFor(name, address));

    [Fact]
    public void The_control_shows_the_initials_of_its_name_and_address()
    {
        (string named, string addressOnly) = WpfThread.Invoke(_ =>
            (new Avatar { DisplayName = "ming", Address = "x@example.com" }.Initials, new Avatar { Address = "zoe@example.com" }.Initials));

        Assert.Equal("M", named);
        Assert.Equal("Z", addressOnly);
    }

    [Theory]
    [InlineData("ming.wang@example.com", 8)]
    [InlineData("yating.lin@example.com", 6)]
    [InlineData("zoe.harper@example.com", 2)]
    [InlineData("noreply@example.com", 7)]
    public void Identity_from_an_address_never_changes_between_runs_or_versions(string address, int expected) =>
        Assert.Equal(expected, Avatar.IdentityFor(address));

    [Fact]
    public void Identity_ignores_case_and_surrounding_spaces_and_uses_the_neutral_color_without_an_address()
    {
        Assert.Equal(Avatar.IdentityFor("ming.wang@example.com"), Avatar.IdentityFor("  Ming.Wang@EXAMPLE.com "));
        Assert.Equal(8, Avatar.IdentityFor(null));
        Assert.Equal(8, Avatar.IdentityFor(" "));
    }

    [Fact]
    public void Identities_are_spread_over_all_eight_colors()
    {
        int[] counts = new int[9];
        for (int i = 0; i < 800; i++)
        {
            counts[Avatar.IdentityFor($"person{i}@example.com")]++;
        }

        Assert.Equal(0, counts[0]);
        for (int identity = 1; identity <= 8; identity++)
        {
            // 平均每色 100 個；任何一色少於一半或多於一倍半都表示雜湊偏斜
            Assert.InRange(counts[identity], 50, 150);
        }
    }

    [Fact]
    public void Identity_outside_one_to_eight_is_rejected()
    {
        bool rejected = WpfThread.Invoke(_ =>
        {
            try
            {
                new Avatar().Identity = 9;
                return false;
            }
            catch (ArgumentException)
            {
                return true;
            }
        });

        Assert.True(rejected);
    }

    [Fact]
    public void Assistive_technology_skips_the_avatar()
    {
        (bool control, bool content, int children) = WpfThread.Invoke(_ =>
        {
            Avatar avatar = MailTestHost.Layout(new Avatar { DisplayName = "Ming" });
            AutomationPeer peer = UIElementAutomationPeer.CreatePeerForElement(avatar);
            return (peer.IsControlElement(), peer.IsContentElement(), peer.GetChildren()?.Count ?? 0);
        });

        Assert.False(control);
        Assert.False(content);
        Assert.Equal(0, children);
    }

    [Fact]
    public void High_contrast_replaces_the_identity_fill_with_an_outline()
    {
        (bool active, Visibility fill, Visibility outline, Visibility normalFill) = WpfThread.Invoke(service =>
        {
            service.Apply(MailTestHost.Light);
            Avatar normal = MailTestHost.Layout(new Avatar { DisplayName = "Ming", Identity = 3 });
            Visibility lightFill = MailTestHost.Part<Ellipse>(normal, "PART_Circle").Visibility;

            service.Apply(MailTestHost.Light with { Theme = ThemePreference.HighContrast });
            try
            {
                Avatar avatar = MailTestHost.Layout(new Avatar { DisplayName = "Ming", Identity = 3 });
                return (HighContrastMode.Current.IsActive, MailTestHost.Part<Ellipse>(avatar, "PART_Circle").Visibility,
                    MailTestHost.Part<Ellipse>(avatar, "Outline").Visibility, lightFill);
            }
            finally
            {
                service.Apply(MailTestHost.Light);
            }
        });

        Assert.True(active);
        Assert.Equal(Visibility.Collapsed, fill);
        Assert.Equal(Visibility.Visible, outline);
        Assert.Equal(Visibility.Visible, normalFill);
    }

    [Fact]
    public void Account_tag_shows_the_full_name_in_its_tooltip_and_automation_name()
    {
        (object? tooltip, string name, bool trimmed) = WpfThread.Invoke(_ =>
        {
            var tag = new AccountTag { AccountName = "Engineering shared mailbox (Taipei office)", MaxWidth = 80 };
            MailTestHost.Layout(tag, 300);
            TextBlock text = MailTestHost.Descendants(tag).OfType<TextBlock>().Single();
            text.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            return (tag.ToolTip, UIElementAutomationPeer.CreatePeerForElement(tag).GetName(), text.DesiredSize.Width > tag.ActualWidth);
        });

        Assert.Equal("Engineering shared mailbox (Taipei office)", tooltip);
        Assert.Equal("Engineering shared mailbox (Taipei office)", name);
        Assert.True(trimmed);
    }
}
