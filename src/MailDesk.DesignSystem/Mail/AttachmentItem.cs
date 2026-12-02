using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace MailDesk.DesignSystem.Mail;

public enum AttachmentState
{
    NotDownloaded,
    Downloading,
    Downloaded,
    Failed,
}

/// <summary>附件類型圖示的類別，依副檔名決定。</summary>
public enum AttachmentKind
{
    Other,
    Pdf,
    Image,
    Document,
    Spreadsheet,
    Presentation,
    Archive,
    Audio,
    Video,
    Code,
}

/// <summary>
/// 一個附件：類型圖示、檔名（過長時省略中間並保留副檔名）、大小、下載狀態、動作按鈕，以及危險檔案類型的警示。
/// 檔案是否危險、可用的動作與大小的顯示文字都由呼叫端提供。
/// </summary>
public sealed class AttachmentItem : Control
{
    public static readonly DependencyProperty FileNameProperty = DependencyProperty.Register(
        nameof(FileName), typeof(string), typeof(AttachmentItem), new PropertyMetadata(null, OnFileNameChanged));

    /// <summary>大小的顯示文字，例如「2.4 MB」。</summary>
    public static readonly DependencyProperty SizeTextProperty = DependencyProperty.Register(
        nameof(SizeText), typeof(string), typeof(AttachmentItem), new PropertyMetadata(null));

    public static readonly DependencyProperty StateProperty = DependencyProperty.Register(
        nameof(State), typeof(AttachmentState), typeof(AttachmentItem), new PropertyMetadata(AttachmentState.NotDownloaded, OnStatusChanged));

    /// <summary>下載進度，0 到 100。</summary>
    public static readonly DependencyProperty ProgressProperty = DependencyProperty.Register(
        nameof(Progress), typeof(double), typeof(AttachmentItem), new PropertyMetadata(0d, OnStatusChanged));

    public static readonly DependencyProperty IsDangerousProperty = DependencyProperty.Register(
        nameof(IsDangerous), typeof(bool), typeof(AttachmentItem), new PropertyMetadata(false));

    /// <summary>動作，例如開啟、另存、移除（撰寫時）、重試。</summary>
    public static readonly DependencyProperty ActionsProperty = DependencyProperty.Register(
        nameof(Actions), typeof(IEnumerable<CommandItem>), typeof(AttachmentItem), new PropertyMetadata(null));

    private static readonly DependencyPropertyKey FileStemKey = RegisterReadOnly(nameof(FileStem), string.Empty);

    public static readonly DependencyProperty FileStemProperty = FileStemKey.DependencyProperty;

    private static readonly DependencyPropertyKey FileExtensionKey = RegisterReadOnly(nameof(FileExtension), string.Empty);

    public static readonly DependencyProperty FileExtensionProperty = FileExtensionKey.DependencyProperty;

    private static readonly DependencyPropertyKey KindIconKey = RegisterReadOnly(nameof(KindIcon), IconFor(AttachmentKind.Other));

    /// <summary>依副檔名決定的類型圖示名稱。</summary>
    public static readonly DependencyProperty KindIconProperty = KindIconKey.DependencyProperty;

    private static readonly DependencyPropertyKey StatusTextKey = RegisterReadOnly(nameof(StatusText), string.Empty);

    public static readonly DependencyProperty StatusTextProperty = StatusTextKey.DependencyProperty;

    private static readonly Dictionary<string, AttachmentKind> KindsByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = AttachmentKind.Pdf,
        [".png"] = AttachmentKind.Image,
        [".jpg"] = AttachmentKind.Image,
        [".jpeg"] = AttachmentKind.Image,
        [".gif"] = AttachmentKind.Image,
        [".bmp"] = AttachmentKind.Image,
        [".webp"] = AttachmentKind.Image,
        [".heic"] = AttachmentKind.Image,
        [".svg"] = AttachmentKind.Image,
        [".tif"] = AttachmentKind.Image,
        [".tiff"] = AttachmentKind.Image,
        [".doc"] = AttachmentKind.Document,
        [".docx"] = AttachmentKind.Document,
        [".odt"] = AttachmentKind.Document,
        [".rtf"] = AttachmentKind.Document,
        [".txt"] = AttachmentKind.Document,
        [".md"] = AttachmentKind.Document,
        [".xls"] = AttachmentKind.Spreadsheet,
        [".xlsx"] = AttachmentKind.Spreadsheet,
        [".ods"] = AttachmentKind.Spreadsheet,
        [".csv"] = AttachmentKind.Spreadsheet,
        [".ppt"] = AttachmentKind.Presentation,
        [".pptx"] = AttachmentKind.Presentation,
        [".odp"] = AttachmentKind.Presentation,
        [".key"] = AttachmentKind.Presentation,
        [".zip"] = AttachmentKind.Archive,
        [".rar"] = AttachmentKind.Archive,
        [".7z"] = AttachmentKind.Archive,
        [".tar"] = AttachmentKind.Archive,
        [".gz"] = AttachmentKind.Archive,
        [".mp3"] = AttachmentKind.Audio,
        [".wav"] = AttachmentKind.Audio,
        [".m4a"] = AttachmentKind.Audio,
        [".flac"] = AttachmentKind.Audio,
        [".aac"] = AttachmentKind.Audio,
        [".mp4"] = AttachmentKind.Video,
        [".mov"] = AttachmentKind.Video,
        [".avi"] = AttachmentKind.Video,
        [".mkv"] = AttachmentKind.Video,
        [".webm"] = AttachmentKind.Video,
        [".html"] = AttachmentKind.Code,
        [".htm"] = AttachmentKind.Code,
        [".xml"] = AttachmentKind.Code,
        [".json"] = AttachmentKind.Code,
        [".js"] = AttachmentKind.Code,
        [".cs"] = AttachmentKind.Code,
        [".py"] = AttachmentKind.Code,
    };

    public AttachmentItem() => UpdateStatusText();

    public string? FileName { get => (string?)GetValue(FileNameProperty); set => SetValue(FileNameProperty, value); }

    public string? SizeText { get => (string?)GetValue(SizeTextProperty); set => SetValue(SizeTextProperty, value); }

    public AttachmentState State { get => (AttachmentState)GetValue(StateProperty); set => SetValue(StateProperty, value); }

    public double Progress { get => (double)GetValue(ProgressProperty); set => SetValue(ProgressProperty, value); }

    public bool IsDangerous { get => (bool)GetValue(IsDangerousProperty); set => SetValue(IsDangerousProperty, value); }

    public IEnumerable<CommandItem>? Actions { get => (IEnumerable<CommandItem>?)GetValue(ActionsProperty); set => SetValue(ActionsProperty, value); }

    /// <summary>檔名去掉副檔名的部分；顯示時空間不足就在這裡加上省略號。</summary>
    public string FileStem => (string)GetValue(FileStemProperty);

    /// <summary>副檔名（含句點），永遠完整顯示。</summary>
    public string FileExtension => (string)GetValue(FileExtensionProperty);

    public string KindIcon => (string)GetValue(KindIconProperty);

    /// <summary>狀態的顯示文字，下載中時包含百分比。</summary>
    public string StatusText => (string)GetValue(StatusTextProperty);

    /// <summary>
    /// 把檔名分成主檔名與副檔名，讓顯示時可以只截斷主檔名而保留副檔名。
    /// 以句點開頭且沒有其他句點的名稱（例如 <c>.gitignore</c>）視為沒有副檔名。
    /// </summary>
    public static (string Stem, string Extension) SplitFileName(string? fileName)
    {
        if (string.IsNullOrEmpty(fileName))
        {
            return (string.Empty, string.Empty);
        }

        string extension = Path.GetExtension(fileName);
        return extension.Length == 0 || extension.Length == fileName.Length
            ? (fileName, string.Empty)
            : (fileName[..^extension.Length], extension);
    }

    public static AttachmentKind KindFor(string? fileName) =>
        KindsByExtension.GetValueOrDefault(SplitFileName(fileName).Extension, AttachmentKind.Other);

    protected override AutomationPeer OnCreateAutomationPeer() => new NamedAutomationPeer(this, AutomationControlType.ListItem, () => MailStrings.Join(
    [
        FileName,
        SizeText,
        StatusText,
        IsDangerous ? MailStrings.AttachmentDangerous : null,
    ]));

    private static DependencyPropertyKey RegisterReadOnly(string name, string defaultValue) =>
        DependencyProperty.RegisterReadOnly(name, typeof(string), typeof(AttachmentItem), new PropertyMetadata(defaultValue));

    private static string IconFor(AttachmentKind kind) => kind switch
    {
        AttachmentKind.Pdf => "DocumentPdf20",
        AttachmentKind.Image => "Image20",
        AttachmentKind.Document => "DocumentText20",
        AttachmentKind.Spreadsheet => "Table20",
        AttachmentKind.Presentation => "SlideText20",
        AttachmentKind.Archive => "FolderZip20",
        AttachmentKind.Audio => "MusicNote220",
        AttachmentKind.Video => "Video20",
        AttachmentKind.Code => "Code20",
        _ => "Document20",
    };

    private static void OnFileNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        string? name = (string?)e.NewValue;
        (string stem, string extension) = SplitFileName(name);
        d.SetValue(FileStemKey, stem);
        d.SetValue(FileExtensionKey, extension);
        d.SetValue(KindIconKey, IconFor(KindFor(name)));
    }

    private static void OnStatusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((AttachmentItem)d).UpdateStatusText();

    private void UpdateStatusText() => SetValue(StatusTextKey, State switch
    {
        AttachmentState.Downloading => MailStrings.Format("AttachmentDownloading", Math.Round(Progress).ToString(CultureInfo.CurrentCulture)),
        AttachmentState.Downloaded => MailStrings.Get("AttachmentDownloaded"),
        AttachmentState.Failed => MailStrings.Get("AttachmentFailed"),
        _ => MailStrings.Get("AttachmentNotDownloaded"),
    });
}
