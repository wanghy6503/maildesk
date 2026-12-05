using CommunityToolkit.Mvvm.ComponentModel;
using MailDesk.Presentation.Commands;
using MailDesk.Presentation.Compose.Editor;

namespace MailDesk.Presentation.Compose;

/// <summary>
/// 格式工具列的狀態：每個按鈕是否處於開啟的狀態，依編輯器回報的選取更新。純文字格式不顯示工具列。
/// 按鈕的動作與 <c>format.*</c> 命令相同，由 <see cref="ComposeViewModel.RunFormatAsync(string)"/> 執行。
/// </summary>
public sealed class ComposeToolbarViewModel : ObservableObject
{
    private static readonly Dictionary<string, ComposeEditorCommand> Commands = new(StringComparer.Ordinal)
    {
        [CommandIds.FormatBold] = ComposeEditorCommand.ToggleBold,
        [CommandIds.FormatItalic] = ComposeEditorCommand.ToggleItalic,
        [CommandIds.FormatUnderline] = ComposeEditorCommand.ToggleUnderline,
        [CommandIds.FormatStrike] = ComposeEditorCommand.ToggleStrike,
        [CommandIds.FormatCode] = ComposeEditorCommand.ToggleCode,
        [CommandIds.FormatBulletList] = ComposeEditorCommand.ToggleBulletList,
        [CommandIds.FormatOrderedList] = ComposeEditorCommand.ToggleOrderedList,
        [CommandIds.FormatQuote] = ComposeEditorCommand.ToggleBlockquote,
        [CommandIds.FormatIndent] = ComposeEditorCommand.Indent,
        [CommandIds.FormatOutdent] = ComposeEditorCommand.Outdent,
        [CommandIds.FormatClear] = ComposeEditorCommand.ClearFormatting,
    };

    private bool _isVisible = true;
    private ComposeEditorSelection? _selection;

    /// <summary>格式命令對應的編輯器命令；連結不在其中（需要先取得網址），不是格式命令時為 <see langword="null"/>。</summary>
    public static ComposeEditorCommand? EditorCommandFor(string commandId) => Commands.GetValueOrDefault(commandId);

    /// <summary>是不是 <c>format.*</c> 的命令（含連結）。</summary>
    public static bool IsFormatCommand(string commandId) => Commands.ContainsKey(commandId) || commandId == CommandIds.FormatLink;

    /// <summary>工具列顯示中：HTML 格式。</summary>
    public bool IsVisible
    {
        get => _isVisible;
        internal set => SetProperty(ref _isVisible, value);
    }

    public bool IsBold => HasMark("bold");

    public bool IsItalic => HasMark("italic");

    public bool IsUnderline => HasMark("underline");

    public bool IsStrike => HasMark("strike");

    public bool IsCode => HasMark("code");

    public bool IsLink => _selection?.Link is not null;

    public bool IsBulletList => HasBlock("bulletList");

    public bool IsOrderedList => HasBlock("orderedList");

    public bool IsQuote => HasBlock("blockquote");

    /// <summary>目前的文字色彩代號（<c>c1</c> ～ <c>c10</c>）；預設色彩為 <see langword="null"/>。</summary>
    public string? Color => _selection?.Color;

    /// <summary>目前的字級（<c>small</c>、<c>large</c>、<c>huge</c>）；標準字級為 <see langword="null"/>。</summary>
    public string? Size => _selection?.Size;

    /// <summary>目前連結的網址；沒有時為 <see langword="null"/>。</summary>
    public string? Link => _selection?.Link;

    /// <summary>以編輯器回報的選取更新所有按鈕的狀態。</summary>
    internal void Update(ComposeEditorSelection selection)
    {
        _selection = selection;
        OnPropertyChanged(string.Empty);
    }

    private bool HasMark(string mark) => _selection?.Marks.Contains(mark, StringComparer.Ordinal) == true;

    private bool HasBlock(string block) => _selection?.Blocks.Contains(block, StringComparer.Ordinal) == true;
}
