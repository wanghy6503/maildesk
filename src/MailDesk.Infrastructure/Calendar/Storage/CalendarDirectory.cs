using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MailDesk.Core.Calendar;
using MailDesk.Core.Settings;

namespace MailDesk.Infrastructure.Calendar.Storage;

/// <summary>本機的行事曆顯示設定的一筆：顏色（沒有時用伺服器的）與是否隱藏。</summary>
/// <param name="Color">本機的顏色 <c>#RRGGBB</c>；沒有時為 <see langword="null"/>。</param>
/// <param name="Hidden">在檢視中隱藏。</param>
public sealed record CalendarDisplayEntry(string? Color, bool Hidden);

/// <summary>
/// 設定檔的 <see cref="SectionName"/> 區段：每個行事曆的本機顏色與隱藏。鍵是帳號的識別碼加上行事曆網址的雜湊，
/// 所以設定檔不含伺服器的網址，而且行事曆在還原後重新同步（本機的識別碼改變）時設定仍然對得上。
/// </summary>
/// <param name="Calendars">鍵對應的設定。</param>
public sealed record CalendarDisplayPreferences(IReadOnlyDictionary<string, CalendarDisplayEntry> Calendars)
{
    public const string SectionName = "calendarDisplay";

    public static CalendarDisplayPreferences Empty { get; } = new(new Dictionary<string, CalendarDisplayEntry>());
}

/// <summary>
/// 行事曆清單（<see cref="ICalendarDirectory"/>）與本機的顯示設定（<see cref="ICalendarDisplaySettings"/>）：
/// 清單取自行事曆的儲存，顏色與隱藏取自設定檔。
/// </summary>
public sealed partial class CalendarDirectory : ICalendarDirectory, ICalendarDisplaySettings, IDisposable
{
    private readonly CalendarStore _store;
    private readonly ISettingsStore _settings;
    private readonly Lock _gate = new();

    public CalendarDirectory(CalendarStore store, ISettingsStore settings)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(settings);
        _store = store;
        _settings = settings;
        _store.CalendarsChanged += OnCalendarsChanged;
    }

    public event EventHandler? Changed;

    public async Task<IReadOnlyList<CalendarInfo>> GetCalendarsAsync(CancellationToken cancellationToken = default)
    {
        IReadOnlyList<StoredCalendar> calendars = await _store.GetAllCalendarsAsync(cancellationToken).ConfigureAwait(false);
        CalendarDisplayPreferences preferences = Read();
        return
        [
            .. calendars.Select(calendar =>
            {
                CalendarDisplayEntry? entry = preferences.Calendars.GetValueOrDefault(KeyOf(calendar));
                return new CalendarInfo(
                    calendar.Id,
                    calendar.Account,
                    calendar.Name,
                    entry?.Color ?? calendar.ServerColor,
                    entry?.Hidden ?? false,
                    calendar.IsReadOnly || !calendar.Capabilities.CanWrite,
                    calendar.Ownership);
            }),
        ];
    }

    public async Task SetColorAsync(CalendarId calendar, string? color, CancellationToken cancellationToken = default)
    {
        if (color is not null && !ColorPattern().IsMatch(color))
        {
            throw new ArgumentException("A calendar color is #RRGGBB.", nameof(color));
        }

        await UpdateAsync(calendar, entry => entry with { Color = color?.ToUpperInvariant() }, cancellationToken).ConfigureAwait(false);
    }

    public Task SetHiddenAsync(CalendarId calendar, bool hidden, CancellationToken cancellationToken = default) =>
        UpdateAsync(calendar, entry => entry with { Hidden = hidden }, cancellationToken);

    public void Dispose() => _store.CalendarsChanged -= OnCalendarsChanged;

    /// <summary>行事曆在設定中的鍵：帳號的識別碼與網址的 SHA-256（前 16 個位元組）。</summary>
    internal static string KeyOf(StoredCalendar calendar)
    {
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(calendar.Href.AbsoluteUri));
        return calendar.Account.Value.ToString(CultureInfo.InvariantCulture) + ":" + Convert.ToHexStringLower(hash.AsSpan(0, 16));
    }

    private async Task UpdateAsync(CalendarId calendar, Func<CalendarDisplayEntry, CalendarDisplayEntry> change, CancellationToken cancellationToken)
    {
        StoredCalendar? stored = await _store.GetCalendarAsync(calendar, cancellationToken).ConfigureAwait(false);
        if (stored is null)
        {
            return;
        }

        string key = KeyOf(stored);
        lock (_gate)
        {
            var entries = new Dictionary<string, CalendarDisplayEntry>(Read().Calendars, StringComparer.Ordinal);
            CalendarDisplayEntry next = change(entries.GetValueOrDefault(key) ?? new CalendarDisplayEntry(null, false));
            if (next is { Color: null, Hidden: false })
            {
                entries.Remove(key);
            }
            else
            {
                entries[key] = next;
            }

            _settings.Write(CalendarDisplayPreferences.SectionName, new CalendarDisplayPreferences(entries));
        }

        Changed?.Invoke(this, EventArgs.Empty);
    }

    private CalendarDisplayPreferences Read() => _settings.Read(CalendarDisplayPreferences.SectionName, CalendarDisplayPreferences.Empty) ?? CalendarDisplayPreferences.Empty;

    private void OnCalendarsChanged(object? sender, EventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    [GeneratedRegex("^#[0-9A-Fa-f]{6}$", RegexOptions.CultureInvariant)]
    private static partial Regex ColorPattern();
}
