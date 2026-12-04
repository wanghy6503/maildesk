using MailDesk.E2E.Tests.Harness;

namespace MailDesk.E2E.Tests;

/// <summary>
/// 產生供視覺審查的截圖。每一張都只擷取受測視窗自己的內容，輸出在 artifacts 的端對端截圖目錄下。
/// 視窗大小由保存的視窗位置決定，單位與版面的門檻值相同，因此可以精確地落在各個門檻的兩側。
/// </summary>
public sealed class ShellScreenshotTests
{
    private const double Height = 900;

    private static ProfileSettings Profile(double width, double height = Height) =>
        ProfileSettings.InChinese().Window(20, 20, width, height);

    private static AppLaunchOptions Options(AppTheme theme, ProfileSettings settings, params string[] extra) => new()
    {
        Theme = theme,
        ExtraArguments = ["--sample-data", .. extra],
        PrepareProfile = settings.Prepare,
    };

    /// <summary>啟動、依 <paramref name="arrange"/> 佈置畫面，然後擷取一張截圖。</summary>
    /// <param name="element">只擷取這個元素；省略時擷取整個主視窗。</param>
    /// <param name="restore">擷取之後、關閉之前要還原的狀態，例如關掉開啟中的彈出層。</param>
    private static void Capture(
        string name,
        AppLaunchOptions options,
        Action<Shell> arrange,
        string? element = null,
        Action<Shell>? restore = null)
    {
        using AppSession session = AppSession.Launch(options);
        var shell = new Shell(session);
        try
        {
            arrange(shell);
            string path = element is null
                ? shell.Capture(name)
                : shell.Capture(name, element, reopen: () => arrange(shell));
            Assert.True(File.Exists(path), $"Screenshot {path} was not written.");
            restore?.Invoke(shell);
            Assert.Equal(0, session.Close());
        }
        catch
        {
            session.TryCaptureDiagnosticScreenshot(name);
            throw;
        }
    }

    /// <summary>
    /// 選取第一個討論串。單一窗格的版面中選取不會開啟閱讀檢視（規格把開啟留給明確的動作），
    /// 因此只有閱讀窗格存在時才等待標頭出現。
    /// </summary>
    private static void SelectFirstThread(Shell shell)
    {
        shell.SelectRow(0);
        if (shell.Session.TryFindElement(ShellIds.ReadingPane, TimeSpan.FromSeconds(2)) is not null)
        {
            shell.WaitForThread();
            shell.WaitForReadingContent();
        }
    }

    /// <summary>開啟第一個討論串；閱讀窗格不可見時閱讀檢視取代清單，標頭有回到清單的按鈕。</summary>
    private static void OpenFirstThread(Shell shell)
    {
        shell.OpenRow(0);
        shell.WaitForThread();
        shell.WaitForReadingContent();
        Assert.Null(shell.Session.TryFindElement(ShellIds.ListRows, TimeSpan.FromSeconds(1)));
        Assert.True(shell.IsVisible(ShellIds.Back), "The reading view in place of the list has no way back to the list.");
    }

    [Theory]
    [InlineData(1440, AppTheme.Light)]
    [InlineData(1440, AppTheme.Dark)]
    [InlineData(1040, AppTheme.Light)]
    [InlineData(1040, AppTheme.Dark)]
    [InlineData(760, AppTheme.Light)]
    [InlineData(760, AppTheme.Dark)]
    public void A_thread_is_selected_at_each_width_in_each_theme(double width, AppTheme theme) =>
        Capture(
            $"width-{width:0}-{theme.ToString().ToLowerInvariant()}",
            Options(theme, Profile(width)),
            SelectFirstThread);

    [Fact]
    public void Several_threads_selected_show_the_batch_panel() =>
        Capture("batch-panel", Options(AppTheme.Light, Profile(1440)), shell =>
        {
            shell.SelectRow(0);
            shell.AddRowToSelection(1);
            shell.AddRowToSelection(2);
            shell.Session.FindElement(ShellIds.ReadingBatch);
        });

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void The_reading_pane_can_sit_below_the_list(AppTheme theme) =>
        Capture($"reading-pane-bottom-{Suffix(theme)}", Options(theme, Profile(1440)), shell =>
        {
            SelectFirstThread(shell);
            shell.InvokeMenuCommand(ShellIds.ViewOptions, ShellIds.ReadingPaneBottom);
            shell.Session.FindElement(ShellIds.ReadingSplitter);
            shell.WaitForReadingContent();
        });

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void The_reading_pane_can_be_turned_off(AppTheme theme) =>
        Capture($"reading-pane-off-{Suffix(theme)}", Options(theme, Profile(1440)), shell =>
        {
            SelectFirstThread(shell);
            shell.InvokeMenuCommand(ShellIds.ViewOptions, ShellIds.ReadingPaneOff);
            Assert.Null(shell.Session.TryFindElement(ShellIds.ReadingPage, TimeSpan.FromSeconds(1)));
        });

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void Without_the_reading_pane_an_opened_thread_takes_the_place_of_the_list(AppTheme theme) =>
        Capture($"reading-view-off-{Suffix(theme)}", Options(theme, Profile(1440)), shell =>
        {
            shell.InvokeMenuCommand(ShellIds.ViewOptions, ShellIds.ReadingPaneOff);
            OpenFirstThread(shell);
        });

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void A_narrow_window_opens_a_thread_in_place_of_the_list(AppTheme theme) =>
        Capture($"reading-view-760-{Suffix(theme)}", Options(theme, Profile(760)), OpenFirstThread);

    private static string Suffix(AppTheme theme) => theme.ToString().ToLowerInvariant();

    [Fact]
    public void The_command_palette_covers_the_window() =>
        Capture("command-palette", Options(AppTheme.Light, Profile(1440)), shell =>
        {
            SelectFirstThread(shell);
            shell.InvokeMenuCommand(ShellIds.More, ShellIds.CommandPaletteCommand);
            shell.Session.FindElement(ShellIds.CommandPalette);
        });

    [Fact]
    public void The_settings_flyout_shows_the_appearance_and_layout_preferences() =>
        Capture(
            "settings-flyout",
            Options(AppTheme.Light, Profile(1440)),
            shell =>
            {
                SelectFirstThread(shell);
                shell.OpenSettingsFlyout();
            },
            element: ShellIds.Settings,
            restore: shell => shell.CloseSettingsFlyout());

    [Fact]
    public void The_folder_pane_opens_as_a_floating_panel_once_the_window_is_too_narrow_for_it() =>
        Capture(
            "folder-flyout",
            Options(AppTheme.Light, Profile(1040)),
            shell =>
            {
                SelectFirstThread(shell);
                Assert.Null(shell.Session.TryFindElement(ShellIds.FolderPane, TimeSpan.FromSeconds(1)));
                shell.OpenFolderFlyout();
            },
            element: ShellIds.FolderFlyout,
            restore: shell => shell.CloseFolderFlyout());

    [Fact]
    public void Compact_density_fits_more_rows() =>
        Capture(
            "density-compact",
            Options(AppTheme.Light, Profile(1440).With(ProfileSettings.AppearanceSection, new { density = "Compact" })),
            SelectFirstThread);

    [Fact]
    public void The_largest_text_size_still_fits() =>
        Capture(
            "text-size-largest",
            Options(AppTheme.Light, Profile(1440).With(ProfileSettings.AppearanceSection, new { textSize = "Largest" })),
            SelectFirstThread);

    [Fact]
    public void High_contrast_uses_the_system_colours() =>
        Capture("high-contrast", Options(AppTheme.HighContrast, Profile(1440)), SelectFirstThread);

    [Fact]
    public void Without_an_account_the_shell_shows_its_empty_states()
    {
        var options = new AppLaunchOptions
        {
            Theme = AppTheme.Light,
            PrepareProfile = Profile(1440).Prepare,
        };

        Capture("no-accounts", options, shell => shell.Session.FindElement(ShellIds.ListEmpty));
    }

    [Fact]
    public void The_pseudo_locale_shows_which_text_comes_from_resource_files() =>
        Capture(
            "pseudo-locale",
            Options(AppTheme.Light, Profile(1440), "--pseudo-locale"),
            SelectFirstThread);
}
