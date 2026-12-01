using System.IO;
using System.Text.Json;
using System.Windows;
using MailDesk.UiProbe.Verification;
using Wpf.Ui.Controls;

namespace MailDesk.UiProbe;

public partial class MainWindow : FluentWindow
{
    private readonly ProbeOptions _options;
    private double _contentRenderedMs;

    public MainWindow(ProbeOptions options)
    {
        _options = options;
        InitializeComponent();

        Loaded += (_, _) => Navigation.Navigate(typeof(MailPage));
        ContentRendered += OnContentRendered;
    }

    internal void SetStatus(string text) => StatusText.Text = text;

    private async void OnContentRendered(object? sender, EventArgs e)
    {
        _contentRenderedMs = App.MillisecondsSinceProcessStart;

        MailPage page = await MailPage.WaitForInstanceAsync();
        await page.WebReady;
        double webReadyMs = App.MillisecondsSinceProcessStart;
        SetStatus($"外殼可操作 {_contentRenderedMs:F0} ms，網頁內容就緒 {webReadyMs:F0} ms");

        if (_options.StartupReportFile is { } startupFile)
        {
            var timings = new { shellRenderedMs = _contentRenderedMs, webReadyMs };
            await File.WriteAllTextAsync(startupFile, JsonSerializer.Serialize(timings));
            Application.Current.Shutdown(0);
        }
        else if (_options.VerifyOutputDirectory is { } outputDirectory)
        {
            int failures = await new ProbeRunner(this, page, outputDirectory, _contentRenderedMs, webReadyMs).RunAsync();
            Application.Current.Shutdown(failures == 0 ? 0 : 1);
        }
    }
}
