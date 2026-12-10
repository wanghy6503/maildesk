using System.Globalization;
using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.ICalendar;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>一段時間的長度：全天是天數，計時是確切的長度（浮動的是牆上時間的差）。</summary>
internal readonly record struct EventLength(int Days, TimeSpan Exact)
{
    public static EventLength Between(CalendarTime start, CalendarTime end) => (start.Kind, end.Kind) switch
    {
        (CalendarTimeKind.Date, CalendarTimeKind.Date) => new(end.Date!.Value.DayNumber - start.Date!.Value.DayNumber, TimeSpan.Zero),
        (CalendarTimeKind.Instant, CalendarTimeKind.Instant) => new(0, end.Instant!.Value - start.Instant!.Value),
        (CalendarTimeKind.Floating, CalendarTimeKind.Floating) => new(0, end.Floating!.Value - start.Floating!.Value),
        _ => default,
    };

    /// <summary>開始加上長度：全天加天數；時刻加確切的長度（位移是 <paramref name="form"/> 的時區在那個時刻的位移）；浮動加在牆上時間。</summary>
    public CalendarTime After(CalendarTime start, TimeForm form) => start.Kind switch
    {
        CalendarTimeKind.Date => CalendarTime.OnDate(start.Date!.Value.AddDays(Days)),
        CalendarTimeKind.Instant => form.Zone is { } zone
            ? CalendarTime.At(TimeZones.CalendarTimeZoneResolver.Moment(NodaTime.Instant.FromDateTimeOffset(start.Instant!.Value + Exact).InZone(zone)))
            : CalendarTime.At(start.Instant!.Value + Exact),
        _ => CalendarTime.FloatingAt(start.Floating!.Value + Exact),
    };
}

/// <summary>
/// 一次編輯對原文的逐行修改：時間、欄位、規則、例外、排除與截止。修改記在 <see cref="Changes"/>，
/// 寫出時補上用到的資料庫時區的定義，並依角色更新序號與時間戳記。
/// </summary>
internal sealed class EventWriter(EditableResource resource)
{
    /// <summary>寫入的 <c>TZID</c>（原文的寫法）與它們涵蓋的年份。</summary>
    private readonly HashSet<string> _zones = new(StringComparer.Ordinal);
    private int _fromYear = int.MaxValue;
    private int _toYear = int.MinValue;

    public BlockChanges Changes { get; } = new();

    public EditableResource Resource { get; } = resource;

    private IcalBlock Root => Resource.Root;

    private CalendarEditContext Context => Resource.Context;

    /// <summary>
    /// 改成的時間的寫法：全天是日期；時區（與全天、浮動）沒有改變時沿用 <paramref name="existing"/>（保留原文的 <c>TZID</c> 寫法）；
    /// 改成浮動時是浮動；其他以資料庫的正式名稱寫出（UTC 寫成 UTC）。
    /// </summary>
    public static TimeForm FormFor(CalendarEventFields changed, CalendarEventFields seen, TimeForm existing)
    {
        if (changed.IsAllDay)
        {
            return TimeForm.Date;
        }

        bool sameZone = !seen.IsAllDay && existing.IsTimed && string.Equals(FieldComparison.ZoneKey(seen), FieldComparison.ZoneKey(changed), StringComparison.Ordinal);
        if (sameZone && (changed.Start.Kind == CalendarTimeKind.Instant) == (existing.Zone is not null))
        {
            return existing;
        }

        return changed.Start.Kind == CalendarTimeKind.Floating || changed.TimeZone is null
            ? TimeForm.Floating
            : TimeForm.ForDatabaseZone(changed.TimeZone) ?? existing;
    }

    /// <summary>寫出一個時間屬性：<c>TZID</c> 與 <c>VALUE</c> 以外的參數保留，值依寫法。</summary>
    public void SetTime(IcalBlock block, string name, TimeForm form, DateTime wall, string? after = null) => SetTime(Changes, block, name, form, wall, after);

    /// <summary>
    /// 設定元件的開始與結束：原文以 <c>DURATION</c> 表示結束時改 <c>DURATION</c>，否則寫 <c>DTEND</c>（原本沒有而結束是預設的長度時不加）。
    /// </summary>
    public void SetSpan(IcalBlock block, TimeForm form, CalendarTime start, CalendarTime end) => SetSpan(Changes, block, form, start, end);

    /// <summary>
    /// 寫入時間以外的欄位：標題、地點、描述（去掉 HTML 版本）、顯示為、提醒（可以表示的換掉）、來賓（差異）。
    /// <paramref name="allDay"/> 是元件在這次修改之前是否為全天：原有的提醒以原本的種類判斷能不能表示（全天改成計時時，當天上午 9 點的提醒仍要換掉）。
    /// </summary>
    public void Fields(EventComponent component, IEnumerable<CalendarFieldKind> kinds, CalendarEventFields changed, GuestDiff guests, bool allDay)
    {
        IcalBlock block = component.Block;
        foreach (CalendarFieldKind kind in kinds)
        {
            switch (kind)
            {
                case CalendarFieldKind.Summary:
                    Changes.SetValue(block, "SUMMARY", IcalValues.Escape(changed.Summary), visible: true);
                    break;
                case CalendarFieldKind.Location:
                    SetText(block, "LOCATION", changed.Location);
                    break;
                case CalendarFieldKind.Description:
                    SetText(block, "DESCRIPTION", changed.Description);
                    Changes.RemoveAll(block, "X-ALT-DESC", visible: true);
                    break;
                case CalendarFieldKind.Transparency:
                    Changes.SetValue(block, "TRANSP", changed.Transparency == CalendarTransparency.Free ? "TRANSPARENT" : "OPAQUE", visible: false);
                    break;
                case CalendarFieldKind.Alarms:
                    EventAlarms.Replace(block, EventAlarms.Read(block, allDay), changed.Alarms, Context.WriteNoAlarmPlaceholder && changed.Alarms.Count == 0, Changes);
                    break;
                case CalendarFieldKind.Guests:
                    EventGuests.Apply(component, guests, Context.Organizer, Context.MyAddresses, Changes);
                    break;
            }
        }
    }

    /// <summary>
    /// 以「所有的發生」移動系列：系列的開始加上位移、長度取改成的長度；<c>EXDATE</c>、<c>RDATE</c>、例外的識別與 <c>UNTIL</c> 加上同樣的位移，
    /// <c>BYDAY</c> 依日期的位移輪轉；沒有被移動過的例外（開始等於它的識別）一起移動，長度與系列原本相同的取新的長度；目標自己的例外改成改成的時間。
    /// 呼叫端已確認規則可以這樣移動。
    /// </summary>
    public void MoveSeries(SeriesMove move, TimeForm form, CalendarEventFields seen, CalendarEventFields changed, EventComponent? target)
    {
        EventComponent master = Resource.Master!;
        ComponentTimes series = Resource.MasterTimes!;
        TimeOnly seriesTime = TimeOnly.FromDateTime(series.StartWall);
        EventLength length = EventLength.Between(changed.Start, changed.End);
        EventLength original = EventLength.Between(series.Start, series.End);
        bool kindChanged = seen.IsAllDay != changed.IsAllDay;

        DateTime from = move.FromWall(series.Start, seriesTime);
        DateTime start = move.MapWall(from);
        CalendarTime newStart = form.Time(start);
        SetSpan(master.Block, form, newStart, length.After(newStart, form));

        Func<CalendarTime, DateTime> map = value => move.MapWall(move.FromWall(value, seriesTime));
        RewriteDates(master.Block, "EXDATE", form, map);
        RewriteDates(master.Block, "RDATE", form, map);
        RewriteRules(master.Block, rule =>
        {
            if (rule.Get("UNTIL") is { } until && RecurrenceRules.UntilOf(until, series.Form, Context.LocalZone) is { } value)
            {
                rule = rule.With("UNTIL", form.Until(move.MapWall(move.FromWall(value, TimeOnly.MaxValue))));
            }

            return RecurrenceRules.Rotate(rule, move.DateShift(from)) ?? rule;
        });

        foreach (EventComponent exception in Resource.Exceptions)
        {
            ComponentTimes times = Resource.Times[exception.Block];
            SetIdentifier(exception.Block, form, map(times.RecurrenceId!.Value));
            if (ReferenceEquals(exception, target))
            {
                SetSpan(exception.Block, FormFor(changed, seen, times.Form), changed.Start, changed.End);
            }
            else if (FieldComparison.SameOccurrence(times.Start, times.RecurrenceId!.Value) && times.Start.Kind == series.Start.Kind)
            {
                CalendarTime moved = form.Time(map(times.Start));
                EventLength own = EventLength.Between(times.Start, times.End);
                SetSpan(exception.Block, form, moved, (kindChanged || own == original ? length : own).After(moved, form));
            }
        }
    }

    /// <summary>以新的規則取代系列的 <c>RRULE</c>（沒有時加上）；一週的第一天沿用原規則的值。</summary>
    public void ReplaceRule(CalendarRecurrenceRule rule, TimeForm form)
    {
        IcalBlock block = Resource.Master!.Block;
        string? weekStart = Resource.Rules.Select(line => RuleValue.Parse(line.Value ?? string.Empty).Get("WKST")).FirstOrDefault(value => value is not null);
        string value = RecurrenceRules.Format(rule, form, weekStart);
        Changes.Set(block, "RRULE", [], value, visible: true, after: block.Items.Any(item => item is IcalLine line && line.Is("DTEND")) ? "DTEND" : "DTSTART");
    }

    /// <summary>改成不重複：去掉規則、加入與排除的日期與所有的例外，事件的時間是改成的時間。</summary>
    public void MakeSingle(TimeForm form, CalendarEventFields changed)
    {
        IcalBlock block = Resource.Master!.Block;
        foreach (string name in new[] { "RRULE", "RDATE", "EXDATE", "EXRULE" })
        {
            Changes.RemoveAll(block, name, visible: true);
        }

        RemoveBlocks(Resource.Exceptions.Select(exception => exception.Block));
        SetSpan(block, form, changed.Start, changed.End);
    }

    /// <summary>
    /// 新增那一次的例外：以提供欄位的元件為基礎（去掉規則與日期清單），<c>RECURRENCE-ID</c> 寫成系列開始的形式，開始與結束是那一次的時間；
    /// 放在同一個 <c>UID</c> 的最後一個事件之後。
    /// </summary>
    public EventComponent CreateException(EventTarget target, bool visible)
    {
        IcalBlock copy = target.Source.Block.Copy();
        copy.Items.RemoveAll(item => item is IcalLine line && (line.Is("RRULE") || line.Is("RDATE") || line.Is("EXDATE") || line.Is("EXRULE") || line.Is("RECURRENCE-ID")));

        // 複本的時間與識別是例外的內容本身，不是這次的修改：不記入修改，序號由這次修改的欄位決定
        var setup = new BlockChanges();
        TimeForm series = Resource.MasterTimes!.Form;
        SetSpan(setup, copy, target.Form, target.Start, target.End);
        SetTime(setup, copy, "RECURRENCE-ID", series, series.Wall(target.Occurrence!.Value, TimeOnly.FromDateTime(Resource.MasterTimes.StartWall)), after: "DTSTART");
        int last = Root.Items.FindLastIndex(item => item is IcalBlock block && block.Is("VEVENT") && new EventComponent(block).Uid == Resource.Uid);
        Root.Items.Insert(last + 1, copy);
        Changes.Created(copy, Resource.Master!.Sequence);
        Changes.Mark(copy, visible);
        return new EventComponent(copy);
    }

    /// <summary>
    /// 刪除那一次：來自 <c>RDATE</c> 時去掉那個值，那一次仍在系列中時（系列的開始或規則產生的）加一個 <c>EXDATE</c>；那一次的例外一併去掉。
    /// </summary>
    public void Exclude(CalendarTime slot)
    {
        IcalBlock block = Resource.Master!.Block;
        TimeForm form = Resource.MasterTimes!.Form;
        TimeOnly seriesTime = TimeOnly.FromDateTime(Resource.MasterTimes.StartWall);
        DateTime wall = form.Wall(slot, seriesTime);
        bool fromDates = FilterDates(block, "RDATE", value => form.Wall(value, seriesTime) != wall);
        if (!fromDates || StillGenerated(slot))
        {
            (IReadOnlyList<string> parameters, string value) = form.Format(wall);
            int anchor = block.Items.FindLastIndex(item => item is IcalLine line && (line.Is("EXDATE") || line.Is("RRULE") || line.Is("DTEND") || line.Is("DTSTART")));
            Changes.Insert(block, anchor + 1, IcalLine.Compose(["EXDATE", .. parameters], value), visible: true);
        }

        RemoveBlocks(Resource.Exceptions.Where(item => FieldComparison.SameOccurrence(Resource.IdentifierOf(item), slot)).Select(item => item.Block));
        Changes.Mark(block, visible: true);
    }

    /// <summary>
    /// 截止系列在那一次之前：<c>RRULE</c> 去掉 <c>COUNT</c>、<c>UNTIL</c> 設為那一次的前一刻（計時是開始減一秒，全天是前一天）；
    /// 不早於那一次的 <c>EXDATE</c>、<c>RDATE</c> 與例外去掉。
    /// </summary>
    public void Truncate(CalendarTime slot)
    {
        IcalBlock block = Resource.Master!.Block;
        TimeForm form = Resource.MasterTimes!.Form;
        TimeOnly seriesTime = TimeOnly.FromDateTime(Resource.MasterTimes.StartWall);
        DateTime wall = form.Wall(slot, seriesTime);
        string until = form.Until(form.IsTimed ? wall.AddSeconds(-1) : wall.AddDays(-1));
        RewriteRules(block, rule => rule.With("COUNT", null).With("UNTIL", until));
        FilterDates(block, "EXDATE", value => form.Wall(value, seriesTime) < wall);
        FilterDates(block, "RDATE", value => form.Wall(value, seriesTime) < wall);
        RemoveBlocks(Resource.Exceptions.Where(item => form.Wall(Resource.IdentifierOf(item), seriesTime) >= wall).Select(item => item.Block));
        Changes.Mark(block, visible: true);
    }

    /// <summary>
    /// 分割的剩下的部分：系列從那一次開始（開始與結束是那一次的時間），<c>COUNT</c> 改為剩下的次數；早於那一次的 <c>EXDATE</c>、<c>RDATE</c> 與例外去掉。
    /// </summary>
    public void KeepFrom(CalendarTime slot, int? count)
    {
        EventComponent master = Resource.Master!;
        ComponentTimes series = Resource.MasterTimes!;
        TimeForm form = series.Form;
        TimeOnly seriesTime = TimeOnly.FromDateTime(series.StartWall);
        DateTime wall = form.Wall(slot, seriesTime);
        FilterDates(master.Block, "EXDATE", value => form.Wall(value, seriesTime) >= wall);
        FilterDates(master.Block, "RDATE", value => form.Wall(value, seriesTime) >= wall);
        RemoveBlocks(Resource.Exceptions.Where(item => form.Wall(Resource.IdentifierOf(item), seriesTime) < wall).Select(item => item.Block));

        CalendarTime start = form.Time(wall);
        SetSpan(master.Block, form, start, EventLength.Between(series.Start, series.End).After(start, form));
        if (count is { } remaining)
        {
            RewriteRules(master.Block, rule => rule.With("COUNT", remaining.ToString(CultureInfo.InvariantCulture)));
        }
    }

    /// <summary>
    /// 只留下 <c>EXDATE</c> 或 <c>RDATE</c> 中符合 <paramref name="keep"/> 的值：保留的值與參數照原樣，沒有值的行去掉。
    /// 有值被去掉時傳回 <see langword="true"/>。
    /// </summary>
    public bool FilterDates(IcalBlock block, string name, Func<CalendarTime, bool> keep)
    {
        bool removed = false;
        for (int index = block.Items.Count - 1; index >= 0; index--)
        {
            if (block.Items[index] is not IcalLine line || !line.Is(name))
            {
                continue;
            }

            string? tzid = EventReader.ZoneOf(line);
            List<string> values = [.. (line.Value ?? string.Empty).Split(',')];
            List<string> kept = [.. values.Where(value => Resource.Reader.TimeOf(value.Split('/')[0], tzid) is not { } time || keep(time))];
            if (kept.Count == values.Count)
            {
                continue;
            }

            removed = true;
            if (kept.Count == 0)
            {
                Changes.RemoveAt(block, index, visible: true);
            }
            else
            {
                Changes.Replace(block, index, line.WithText(string.Join(';', line.Segments) + ":" + string.Join(',', kept)), visible: true);
            }
        }

        return removed;
    }

    /// <summary>
    /// 去掉不再對應系列（新的規則）任何一次的例外與 <c>EXDATE</c>：以系列（不含排除）展開那些識別所在的期間判斷。
    /// 展開不完整時不去掉任何內容。
    /// </summary>
    public void Prune()
    {
        EventComponent master = Resource.Master!;
        IcalBlock probe = master.Block.Copy();
        probe.Items.RemoveAll(item => item is IcalLine line && line.Is("EXDATE"));
        var reader = new EventReader(EditableResource.ZonesOf(Root) ?? Resource.Reader.Zones);
        if (reader.Times(new EventComponent(probe)) is not { } times || SeriesSlots.Create(Root.Blocks.Where(block => block.Is("VTIMEZONE")), probe, untilZone: Context.LocalZone) is not { } slots)
        {
            return;
        }

        List<(EventComponent Exception, CalendarTime Id)> exceptions = [];
        HashSet<IcalBlock> present = PresentBlocks();
        foreach (EventComponent exception in Resource.Exceptions.Where(item => present.Contains(item.Block)))
        {
            if (exception.First("RECURRENCE-ID") is { } line && reader.TimeOf(line) is { } id)
            {
                exceptions.Add((exception, id));
            }
        }

        List<CalendarTime> excluded = [.. reader.Dates(master, "EXDATE").Select(item => item.Time)];
        List<DateTimeOffset> keys = [.. exceptions.Select(item => SeriesSlots.Key(item.Id)), .. excluded.Select(SeriesSlots.Key)];
        if (keys.Count == 0)
        {
            return;
        }

        if (slots.Members(keys.Min().AddDays(-1), keys.Max().AddDays(1)) is not { } members)
        {
            return;
        }

        TimeOnly seriesTime = TimeOnly.FromDateTime(times.StartWall);
        HashSet<DateTime> walls = [.. members.Select(id => times.Form.Wall(id, seriesTime))];
        HashSet<DateOnly> days = [.. walls.Select(DateOnly.FromDateTime)];
        bool Matches(CalendarTime value) => value.Kind == CalendarTimeKind.Date && times.Form.IsTimed
            ? days.Contains(value.Date!.Value)
            : walls.Contains(times.Form.Wall(value, seriesTime));

        List<IcalBlock> stale = [.. exceptions.Where(item => !Matches(item.Id)).Select(item => item.Exception.Block)];
        if (stale.Count > 0)
        {
            RemoveBlocks(stale);
            Changes.Mark(master.Block, visible: true);
        }

        FilterDates(master.Block, "EXDATE", Matches);
    }

    /// <summary>寫出：補上寫入的資料庫時區的定義（涵蓋事件的年份），依角色更新序號與時間戳記。</summary>
    public string Finish(CalendarEventRole role, bool stamp = true)
    {
        if (_zones.Count > 0)
        {
            (int from, int to) = Coverage();
            foreach (string zone in _zones)
            {
                TimeZoneDefinitions.Ensure(Root, zone, from, to);
            }
        }

        if (stamp)
        {
            Changes.Stamp(role, Context.Now);
        }

        return Resource.Document.ToText();
    }

    /// <summary>原文中目前的元件區塊（以參考比對）。</summary>
    public HashSet<IcalBlock> PresentBlocks() => new(Root.Blocks, ReferenceEqualityComparer.Instance);

    /// <summary>記下寫入的時區與年份，寫出時補上定義。</summary>
    public void Track(TimeForm form, DateTime wall)
    {
        if (form.Kind == TimeFormKind.Zoned && form.Zone is not null && form.ZoneParameter is { } zone)
        {
            _zones.Add(zone);
        }

        _fromYear = Math.Min(_fromYear, wall.Year);
        _toYear = Math.Max(_toYear, wall.Year);
    }

    /// <summary>一次去掉多個元件區塊（逐一去掉在有數千個例外時是平方的時間）。</summary>
    private void RemoveBlocks(IEnumerable<IcalBlock> blocks)
    {
        HashSet<IcalBlock> removed = new(blocks, ReferenceEqualityComparer.Instance);
        if (removed.Count > 0)
        {
            Root.Items.RemoveAll(item => item is IcalBlock block && removed.Contains(block));
        }
    }

    /// <summary>寫入的 <c>RECURRENCE-ID</c>：寫成系列開始的形式，<c>RANGE</c> 等其他參數保留。</summary>
    private void SetIdentifier(IcalBlock block, TimeForm form, DateTime wall) => SetTime(Changes, block, "RECURRENCE-ID", form, wall, after: "DTSTART");

    private void SetTime(BlockChanges changes, IcalBlock block, string name, TimeForm form, DateTime wall, string? after)
    {
        Track(form, wall);
        (IReadOnlyList<string> parameters, string value) = form.Format(wall);
        int index = block.Items.FindIndex(item => item is IcalLine line && line.Is(name));
        if (index < 0)
        {
            int anchor = after is null ? -1 : block.Items.FindIndex(item => item is IcalLine line && line.Is(after));
            changes.Insert(block, anchor >= 0 ? anchor + 1 : BlockChanges.PropertyEnd(block), IcalLine.Compose([name, .. parameters], value), visible: true);
            return;
        }

        IcalLine existing = (IcalLine)block.Items[index];
        changes.Replace(block, index, existing.WithText(string.Join(';', [existing.Segments[0], .. parameters, .. Others(existing)]) + ":" + value), visible: true);
    }

    private void SetSpan(BlockChanges changes, IcalBlock block, TimeForm form, CalendarTime start, CalendarTime end)
    {
        bool usesDuration = block.Lines.Any(line => line.Is("DURATION")) && !block.Lines.Any(line => line.Is("DTEND"));
        SetTime(changes, block, "DTSTART", form, form.Wall(start, TimeOnly.MinValue), after: "UID");
        EventLength length = EventLength.Between(start, end);
        if (usesDuration)
        {
            changes.SetValue(block, "DURATION", form.IsTimed ? IcalValues.Exact(length.Exact) : IcalValues.Nominal(TimeSpan.FromDays(length.Days)), visible: true);
            return;
        }

        bool isDefault = form.IsTimed ? length.Exact == TimeSpan.Zero : length.Days == 1;
        if (block.Items.Any(item => item is IcalLine line && line.Is("DTEND")) || !isDefault)
        {
            SetTime(changes, block, "DTEND", form, form.Wall(end, TimeOnly.MinValue), after: "DTSTART");
        }
    }

    /// <summary>以 <paramref name="map"/> 改寫 <c>EXDATE</c> 或 <c>RDATE</c> 的每個值，寫成 <paramref name="form"/> 的形式；期間的結束一起改寫。</summary>
    private void RewriteDates(IcalBlock block, string name, TimeForm form, Func<CalendarTime, DateTime> map)
    {
        for (int index = 0; index < block.Items.Count; index++)
        {
            if (block.Items[index] is not IcalLine line || !line.Is(name))
            {
                continue;
            }

            string? tzid = EventReader.ZoneOf(line);
            bool period = false;
            List<string> values = [];
            foreach (string value in (line.Value ?? string.Empty).Split(','))
            {
                string[] parts = value.Split('/');
                if (Resource.Reader.TimeOf(parts[0], tzid) is not { } time)
                {
                    values.Add(value);
                    continue;
                }

                DateTime wall = map(time);
                Track(form, wall);
                string text = form.Format(wall).Value;
                if (parts.Length == 2 && form.IsTimed)
                {
                    period = true;
                    text += "/" + (Resource.Reader.TimeOf(parts[1], tzid) is { } end ? form.Format(map(end)).Value : parts[1]);
                }

                values.Add(text);
            }

            List<string> parameters = [.. form.Format(default).Parameters];
            if (period)
            {
                parameters.Add("VALUE=PERIOD");
            }

            Changes.Replace(block, index, line.WithText(string.Join(';', [line.Segments[0], .. parameters, .. Others(line)]) + ":" + string.Join(',', values)), visible: true);
        }
    }

    private void RewriteRules(IcalBlock block, Func<RuleValue, RuleValue> rewrite)
    {
        for (int index = 0; index < block.Items.Count; index++)
        {
            if (block.Items[index] is IcalLine line && line.Is("RRULE"))
            {
                string value = rewrite(RuleValue.Parse(line.Value ?? string.Empty)).ToString();
                Changes.Replace(block, index, line.WithText(string.Join(';', line.Segments) + ":" + value), visible: true);
            }
        }
    }

    /// <summary>那一次（去掉 <c>RDATE</c> 之後）仍由系列的開始或規則產生。</summary>
    private bool StillGenerated(CalendarTime slot)
    {
        if (FieldComparison.SameOccurrence(slot, Resource.MasterTimes!.Start))
        {
            return true;
        }

        IcalBlock probe = Resource.Master!.Block.Copy();
        probe.Items.RemoveAll(item => item is IcalLine line && (line.Is("RDATE") || line.Is("EXDATE")));
        return SeriesSlots.Create(Resource.Zones, probe, untilZone: Context.LocalZone)?.Find(slot) is not null;
    }

    private void SetText(IcalBlock block, string name, string value)
    {
        if (value.Length == 0)
        {
            Changes.RemoveAll(block, name, visible: true);
            return;
        }

        int index = block.Items.FindIndex(item => item is IcalLine line && line.Is(name));
        if (index < 0)
        {
            Changes.Insert(block, BlockChanges.PropertyEnd(block), IcalLine.Compose([name], IcalValues.Escape(value)), visible: true);
            return;
        }

        // 換了文字之後另一種表示（ALTREP）不再相同，去掉它
        IcalLine line = (IcalLine)block.Items[index];
        IEnumerable<string> parameters = line.Segments.Skip(1).Where(segment => !string.Equals(IcalLine.ParameterName(segment), "ALTREP", StringComparison.OrdinalIgnoreCase));
        Changes.Replace(block, index, line.WithText(string.Join(';', [line.Segments[0], .. parameters]) + ":" + IcalValues.Escape(value)), visible: true);
    }

    /// <summary>時區定義涵蓋的年份：寫入的時間的年份，系列有規則時依規則延伸。</summary>
    private (int From, int To) Coverage()
    {
        int from = _fromYear == int.MaxValue ? Context.Now.Year : _fromYear;
        IEnumerable<string> rules = Resource.Master is { } master && Root.Items.Contains(master.Block) ? master.All("RRULE").Select(line => line.Value ?? string.Empty) : [];
        return TimeZoneDefinitions.Coverage(from, Math.Max(from, _toYear), rules);
    }

    /// <summary><c>TZID</c> 與 <c>VALUE</c> 以外的參數（照原樣）。</summary>
    private static IEnumerable<string> Others(IcalLine line) =>
        line.Segments.Skip(1).Where(segment => IcalLine.ParameterName(segment).ToUpperInvariant() is not ("TZID" or "VALUE"));
}
