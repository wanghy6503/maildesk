using System.Globalization;
using MailDesk.Presentation.Commands;

namespace MailDesk.Presentation.Tests.Commands;

/// <summary>可以直接設定作用對象與帳號狀態的工作脈絡。</summary>
internal sealed class FakeCommandContext : ICommandContext
{
    private readonly Dictionary<CommandTargetKind, CommandTarget> _targets = [];

    public MailAccountState AccountState { get; set; } = MailAccountState.Operable;

    public CommandTarget? GetTarget(CommandTargetKind kind) => _targets.GetValueOrDefault(kind);

    public FakeCommandContext WithTarget(CommandTargetKind kind, params object[] items)
    {
        _targets[kind] = new CommandTarget(kind, items);
        return this;
    }

    public FakeCommandContext WithoutTarget(CommandTargetKind kind)
    {
        _targets.Remove(kind);
        return this;
    }
}

/// <summary>只在測試推進時前進的時間；序列等待的逾時不需要真的等待。</summary>
internal sealed class ManualTimeProvider : TimeProvider
{
    private long _ticks;

    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    public override long GetTimestamp() => _ticks;

    public void Advance(TimeSpan duration) => _ticks += duration.Ticks;
}

internal sealed class RecordingPresenter : IOverlayPresenter
{
    public List<OverlayViewModel> Shown { get; } = [];

    public void Show(OverlayViewModel overlay) => Shown.Add(overlay);
}

/// <summary>在一段範圍內使用指定的介面文化，結束時還原。</summary>
internal sealed class UiCultureScope : IDisposable
{
    private readonly CultureInfo _previous = CultureInfo.CurrentUICulture;

    public UiCultureScope(string name) => CultureInfo.CurrentUICulture = new CultureInfo(name);

    public void Dispose() => CultureInfo.CurrentUICulture = _previous;
}

/// <summary>
/// 以工作區的命令建立的完整命令系統，所有命令都綁定到記錄執行的執行者。
/// </summary>
internal sealed class CommandHarness
{
    public CommandHarness(ShortcutSettings? settings = null, IEnumerable<CommandDefinition>? definitions = null)
    {
        Registry = new CommandRegistry(definitions ?? WorkspaceCommands.Create());
        foreach (CommandDefinition definition in Registry.All)
        {
            string id = definition.Id;
            Registry.Bind(id, target => Executed.Add((id, target)));
        }

        Store = new InMemoryShortcutSettingsStore(settings);
        Shortcuts = new ShortcutService(Registry, Store);
        Commands = new CommandDispatcher(Registry, Context);
        Resolver = new ShortcutResolver(Shortcuts, Commands, Time);
    }

    public FakeCommandContext Context { get; } = new();

    public ManualTimeProvider Time { get; } = new();

    public CommandRegistry Registry { get; }

    public InMemoryShortcutSettingsStore Store { get; }

    public ShortcutService Shortcuts { get; }

    public CommandDispatcher Commands { get; }

    public ShortcutResolver Resolver { get; }

    public List<(string CommandId, CommandTarget? Target)> Executed { get; } = [];

    public IEnumerable<string> ExecutedIds => Executed.Select(execution => execution.CommandId);

    /// <summary>以文字形式的按鍵（例如 <c>Ctrl+Shift+P</c>）模擬一次按鍵。</summary>
    public KeyResolution Press(string chord, CommandScope focus = CommandScope.Window, bool textInput = false, bool composing = false, bool overlayOpen = false) =>
        Resolver.Resolve(new KeyInput(KeyChord.Parse(chord), focus, textInput, composing, overlayOpen));
}
