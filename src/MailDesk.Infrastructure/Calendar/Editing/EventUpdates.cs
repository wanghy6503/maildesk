using MailDesk.Core.Calendar;
using MailDesk.Infrastructure.Calendar.TimeZones;
using NodaTime;

namespace MailDesk.Infrastructure.Calendar.Editing;

/// <summary>比較的結果：要寫入的欄位與分歧的欄位。</summary>
internal sealed record Comparison(CalendarApplyStatus Status, List<CalendarFieldKind> Write, List<CalendarFieldKind> Diverged);

/// <summary>欄位的修改：只有這一次、所有的發生，以及共用的比較與範圍的判斷。</summary>
internal static class EventUpdates
{
    public static CalendarApplyResult Update(string text, CalendarEventUpdate update, CalendarEditContext context)
    {
        (EditableResource? resource, CalendarApplyStatus failure) = EditableResource.Load(text, update.Uid, context);
        if (resource is null)
        {
            return new CalendarApplyResult(failure);
        }

        if (Prepare(resource, update, out List<CalendarFieldKind> kinds) is { } refused)
        {
            return new CalendarApplyResult(refused);
        }

        if (kinds.Count == 0)
        {
            return new CalendarApplyResult(CalendarApplyStatus.AlreadyApplied);
        }

        bool recurring = resource.IsRecurring;
        CalendarEditScope scope = recurring ? update.Scope : CalendarEditScope.AllOccurrences;
        if (scope == CalendarEditScope.ThisAndFollowing || (scope == CalendarEditScope.ThisOccurrence && kinds.Contains(CalendarFieldKind.Recurrence)))
        {
            return new CalendarApplyResult(CalendarApplyStatus.ScopeNotAvailable);
        }

        // 以「所有的發生」移動系列的某一次時，只有讀出時的系列開始能分辨系列是否已經被這筆編輯移動過（移動剛好是重複的間隔時，
        // 同一個識別仍在系列中、時間也仍是看到的值）；沒有它時無法保證重新套用不會再移動一次，所以不套用
        if (scope == CalendarEditScope.AllOccurrences && recurring && update.Occurrence is not null && kinds.Contains(CalendarFieldKind.Time) && update.SeriesStart is null)
        {
            return new CalendarApplyResult(CalendarApplyStatus.InvalidFields);
        }

        if (scope == CalendarEditScope.AllOccurrences && !CanMove(resource, update, kinds))
        {
            return new CalendarApplyResult(CalendarApplyStatus.ScopeNotAvailable);
        }

        (EventTarget? target, bool timeDiverged) = Locate(resource, update, scope, kinds);
        if (target is null)
        {
            return new CalendarApplyResult(IsPresentInSeries(resource, update, kinds) ? CalendarApplyStatus.AlreadyApplied : CalendarApplyStatus.NotFound);
        }

        // 範圍的起點：只有這一次寫入的是 THISANDFUTURE 的例外本身，任何欄位（時間、標題、地點、提醒等）都會帶到之後的發生
        if (scope == CalendarEditScope.ThisOccurrence && EditableResource.StartsRange(target))
        {
            return new CalendarApplyResult(CalendarApplyStatus.ScopeNotAvailable);
        }

        CalendarEventFields current = resource.FieldsOf(target);
        Comparison comparison = Compare(kinds, update.Seen, current, update.Changed, context.Force);
        if (timeDiverged && !context.Force && !comparison.Diverged.Contains(CalendarFieldKind.Time))
        {
            comparison.Write.Remove(CalendarFieldKind.Time);
            comparison.Diverged.Add(CalendarFieldKind.Time);
        }

        if (comparison.Diverged.Count > 0)
        {
            return new CalendarApplyResult(CalendarApplyStatus.Diverged) { DivergedFields = Ordered(comparison.Diverged) };
        }

        if (comparison.Write.Count == 0)
        {
            return new CalendarApplyResult(CalendarApplyStatus.AlreadyApplied);
        }

        if (!CanWriteAlarms(target, current, comparison.Write))
        {
            return new CalendarApplyResult(CalendarApplyStatus.NotAllowed);
        }

        // 以目前的值為基準寫入：沒有強制時寫入的欄位的目前的值就是看到的值；強制覆寫時結果仍是改成的值（例如來賓的差異與時間的位移都從目前的值算起）
        var writer = new EventWriter(resource);
        Apply(writer, target, scope, comparison.Write, current, update.Changed);
        return new CalendarApplyResult(CalendarApplyStatus.Applied, writer.Finish(resource.Role)) { ChangedFields = Ordered(comparison.Write) };
    }

    /// <summary>
    /// 共用的前置檢查：無法展開、唯讀、來賓改提醒與顯示為以外的欄位、改不能表示的規則、改成的值不合法。可以繼續時為 <see langword="null"/>。
    /// </summary>
    public static CalendarApplyStatus? Prepare(EditableResource resource, CalendarEventUpdate update, out List<CalendarFieldKind> kinds)
    {
        kinds = FieldComparison.Differences(update.Seen, update.Changed);
        if (resource.IsRecurring && resource.Slots is null)
        {
            return CalendarApplyStatus.Unreadable;
        }

        if (resource.Role == CalendarEventRole.ReadOnly
            || (resource.Role == CalendarEventRole.Guest && kinds.Any(kind => kind is not (CalendarFieldKind.Alarms or CalendarFieldKind.Transparency)))
            || (kinds.Contains(CalendarFieldKind.Recurrence) && !resource.RuleEditable))
        {
            return CalendarApplyStatus.NotAllowed;
        }

        bool organizerNeeded = kinds.Contains(CalendarFieldKind.Guests) && resource.Context.Organizer is null
            && (resource.Master ?? resource.Exceptions[0]).First("ORGANIZER") is null && update.Changed.Guests.Count > 0;
        return EditValidation.IsValid(update.Changed, kinds, update.Seen, resource.Context) && !organizerNeeded ? null : CalendarApplyStatus.InvalidFields;
    }

    /// <summary>
    /// 要寫入提醒時，目標的提醒都可以表示（有不能表示的提醒時唯讀，那些行逐字保留）；不寫入提醒時不檢查，
    /// 他人之後加入的不能表示的提醒不會讓重新套用失敗。
    /// </summary>
    public static bool CanWriteAlarms(EventTarget target, CalendarEventFields current, IReadOnlyCollection<CalendarFieldKind> write) =>
        !write.Contains(CalendarFieldKind.Alarms) || EventAlarms.Read(target.Source.Block, current.IsAllDay).Editable;

    /// <summary>
    /// 每個改變的欄位：目前的值已是改成的值時不寫入；是看到的值（或強制覆寫）時寫入；兩者都不是時分歧。
    /// 有分歧時已分歧；沒有要寫入的時早已套用；其他是已套用。
    /// </summary>
    public static Comparison Compare(IEnumerable<CalendarFieldKind> kinds, CalendarEventFields seen, CalendarEventFields current, CalendarEventFields changed, bool force)
    {
        List<CalendarFieldKind> write = [];
        List<CalendarFieldKind> diverged = [];
        foreach (CalendarFieldKind kind in kinds)
        {
            if (FieldComparison.Same(kind, current, changed))
            {
                continue;
            }

            if (force || FieldComparison.Same(kind, current, seen))
            {
                write.Add(kind);
            }
            else
            {
                diverged.Add(kind);
            }
        }

        CalendarApplyStatus status = diverged.Count > 0 ? CalendarApplyStatus.Diverged : write.Count == 0 ? CalendarApplyStatus.AlreadyApplied : CalendarApplyStatus.Applied;
        return new Comparison(status, write, diverged);
    }

    /// <summary>
    /// 以「所有的發生」（或分割的剩下的部分）改變重複事件的時間時，系列可以整體移動：沒有 <c>THISANDFUTURE</c> 的例外
    /// （有這種例外的系列根本不分割）；日期改變時規則沒有不能輪轉的部分，時刻改變時規則沒有限定時刻的部分。
    /// 同時改變規則時規則以新的為準，不需要檢查規則。
    /// </summary>
    public static bool CanMove(EditableResource resource, CalendarEventUpdate update, IReadOnlyCollection<CalendarFieldKind> kinds)
    {
        if (!resource.IsRecurring || !kinds.Contains(CalendarFieldKind.Time))
        {
            return true;
        }

        // THISANDFUTURE 的例外帶著自己的時間，那一次之後的發生都依它的位移與長度顯示。移動系列只平移它的識別，它與它涵蓋的發生
        // 留在原處；在那些發生上移動時，目標的時間來自那個例外而不是系列，會回報已套用卻沒有移動。改長度也是同樣的情形。
        // 採保守的做法：這種系列不整體改時間（同時改規則時也一樣），只能修改那一次（範圍的起點本身連那一次也不行）
        if (resource.HasThisAndFuture)
        {
            return false;
        }

        if (kinds.Contains(CalendarFieldKind.Recurrence))
        {
            return true;
        }

        SeriesMove move = Move(resource, update);
        int days = move.DateShift(move.FromWall(resource.MasterTimes!.Start, TimeOnly.FromDateTime(resource.MasterTimes.StartWall)));
        foreach (RuleValue rule in resource.Rules.Select(line => RuleValue.Parse(line.Value ?? string.Empty)))
        {
            if ((days != 0 && (!RecurrenceRules.CanMoveDates(rule) || RecurrenceRules.Rotate(rule, days) is null))
                || (move.ChangesTimeOfDay && RecurrenceRules.BindsTime(rule)))
            {
                return false;
            }
        }

        return days == 0 || !resource.Master!.All("EXRULE").Any();
    }

    /// <summary>看到的開始移到改成的開始的位移；欄位的時區以資料庫與檔內的定義解析。</summary>
    public static SeriesMove Move(EditableResource resource, CalendarEventUpdate update) =>
        SeriesMove.Between(update.Seen, update.Changed, name => Resolve(resource, name));

    /// <summary>
    /// 套用要寫入的欄位：不重複的事件（或只有例外的資源中的一個）寫入它自己；只有這一次寫入那一次的例外（沒有時新增）；
    /// 所有的發生寫入系列並同步到例外。<paramref name="seen"/> 是寫入的基準（目標目前的值）。
    /// </summary>
    public static void Apply(EventWriter writer, EventTarget target, CalendarEditScope scope, IReadOnlyCollection<CalendarFieldKind> write, CalendarEventFields seen, CalendarEventFields changed)
    {
        EditableResource resource = writer.Resource;
        GuestDiff guests = GuestDiff.Between(seen.Guests, changed.Guests);
        CalendarFieldKind[] others = [.. write.Where(kind => kind is not (CalendarFieldKind.Time or CalendarFieldKind.Recurrence))];
        if (!resource.IsRecurring)
        {
            EventComponent own = target.Own!;
            TimeForm form = target.Form;
            if (write.Contains(CalendarFieldKind.Time))
            {
                form = EventWriter.FormFor(changed, seen, target.Form);
                writer.SetSpan(own.Block, form, changed.Start, changed.End);
            }

            if (write.Contains(CalendarFieldKind.Recurrence) && changed.Recurrence is { } rule)
            {
                writer.ReplaceRule(rule, form);
            }

            writer.Fields(own, others, changed, guests, target.Start.Kind == CalendarTimeKind.Date);
            return;
        }

        if (scope == CalendarEditScope.ThisOccurrence)
        {
            EventComponent exception = target.Own ?? writer.CreateException(target, write.Any(FieldComparison.IsVisible));
            if (write.Contains(CalendarFieldKind.Time))
            {
                writer.SetSpan(exception.Block, EventWriter.FormFor(changed, seen, target.Form), changed.Start, changed.End);
            }

            writer.Fields(exception, others, changed, guests, target.Start.Kind == CalendarTimeKind.Date);
            return;
        }

        ApplyToSeries(writer, target, write, others, seen, changed, guests);
    }

    /// <summary>
    /// 以「所有的發生」修改系列：時間平移整個系列、規則取代或去掉、其他欄位寫入系列；例外中與系列原本的值相同的欄位一起改，
    /// 來賓以差異套用到每個例外，目標自己的例外寫入每個改變的欄位。規則改變時去掉不再對應的例外與排除日期。
    /// </summary>
    public static void ApplyToSeries(EventWriter writer, EventTarget target, IReadOnlyCollection<CalendarFieldKind> write, IReadOnlyList<CalendarFieldKind> others, CalendarEventFields seen, CalendarEventFields changed, GuestDiff guests)
    {
        EditableResource resource = writer.Resource;
        EventComponent master = resource.Master!;
        bool allDay = resource.MasterTimes!.Start.Kind == CalendarTimeKind.Date;
        CalendarEventFields before = resource.FieldsOf(new EventTarget { Own = master, Source = master, Form = resource.MasterTimes.Form, Start = resource.MasterTimes.Start, End = resource.MasterTimes.End });

        // 每個元件在這次修改之前是否為全天：移動系列會改寫它們的開始，原有的提醒要以原本的種類判斷
        Dictionary<ICalendar.IcalBlock, bool> allDayBefore = new(ReferenceEqualityComparer.Instance);
        foreach (EventComponent exception in resource.Exceptions)
        {
            allDayBefore[exception.Block] = exception.First("DTSTART")?.Value?.Length == 8;
        }

        TimeForm form = resource.MasterTimes.Form;
        if (write.Contains(CalendarFieldKind.Time))
        {
            form = EventWriter.FormFor(changed, seen, resource.MasterTimes.Form);
            writer.MoveSeries(SeriesMove.Between(seen, changed, name => Resolve(resource, name)), form, seen, changed, target.Own);
        }

        if (write.Contains(CalendarFieldKind.Recurrence))
        {
            if (changed.Recurrence is { } rule)
            {
                writer.ReplaceRule(rule, form);
            }
            else
            {
                writer.MakeSingle(form, changed);
            }
        }

        // 目標顯示的值來自它自己的例外，或涵蓋它的 THISANDFUTURE 例外：那個元件寫入每個改變的欄位，同一筆編輯重新套用時才會是早已套用
        EventComponent? shown = target.Own ?? (ReferenceEquals(target.Source, master) ? null : target.Source);
        writer.Fields(master, others, changed, guests, allDay);
        HashSet<ICalendar.IcalBlock> present = writer.PresentBlocks();
        foreach (EventComponent exception in resource.Exceptions.Where(item => present.Contains(item.Block)))
        {
            bool exceptionAllDay = allDayBefore[exception.Block];
            IEnumerable<CalendarFieldKind> kinds = ReferenceEquals(exception, shown)
                ? others
                : others.Where(kind => kind == CalendarFieldKind.Guests || SameAsSeries(exception, kind, before, exceptionAllDay, allDay));
            writer.Fields(exception, kinds, changed, guests, exceptionAllDay);
        }

        if (write.Contains(CalendarFieldKind.Recurrence) && changed.Recurrence is not null)
        {
            writer.Prune();
        }
    }

    /// <summary>
    /// 找到編輯的目標。以「所有的發生」移動重複事件的某一次時，系列可能已經被這筆編輯移動過（目標的識別也跟著移動），
    /// 以讀出時的系列開始判斷：系列的開始是看到的就是還沒移動；是移動之後的就是已經移動，目標改找移動之後的識別；都不是時時間已分歧。
    /// </summary>
    public static (EventTarget? Target, bool TimeDiverged) Locate(EditableResource resource, CalendarEventUpdate update, CalendarEditScope scope, IReadOnlyCollection<CalendarFieldKind> kinds)
    {
        EventTarget? target = resource.Target(update.Occurrence);
        if (scope != CalendarEditScope.AllOccurrences || !resource.IsRecurring || update.Occurrence is not { } occurrence
            || !kinds.Contains(CalendarFieldKind.Time) || update.SeriesStart is not { } anchor)
        {
            return (target, false);
        }

        ComponentTimes series = resource.MasterTimes!;
        string? zone = series.Form.DisplayZone is { } name ? TimeForm.CanonicalZone(name) ?? name : null;
        if (FieldComparison.SameMoment(series.Start, anchor) && string.Equals(zone, FieldComparison.ZoneKey(update.Seen), StringComparison.Ordinal))
        {
            return (target, false);
        }

        SeriesMove move = Move(resource, update);
        if (FieldComparison.SameMoment(series.Start, move.Map(anchor, TimeOnly.MinValue)) && string.Equals(zone, FieldComparison.ZoneKey(update.Changed), StringComparison.Ordinal))
        {
            return (resource.Target(move.Map(occurrence, TimeOnly.MinValue)), false);
        }

        return (target, true);
    }

    /// <summary>
    /// 目標已不存在時，這筆編輯是否已經完整地在系列中（規則已改成新的、已改成不重複而時間是改成的時間、系列的開始已移到移動之後的位置、
    /// 其他欄位是改成的值）：是時早已套用，否則目標不存在。
    /// </summary>
    public static bool IsPresentInSeries(EditableResource resource, CalendarEventUpdate update, IReadOnlyCollection<CalendarFieldKind> kinds)
    {
        if (resource.Master is not { } master || (update.Scope != CalendarEditScope.AllOccurrences && resource.IsRecurring))
        {
            return false;
        }

        ComponentTimes times = resource.MasterTimes!;
        IEnumerable<CalendarFieldKind> remaining = kinds;
        if (kinds.Contains(CalendarFieldKind.Time) && resource.IsRecurring)
        {
            // 系列的時間就是它的開始與長度：開始在讀出時的開始移動之後的位置、長度是改成的長度時，時間已經寫入
            string? zone = times.Form.DisplayZone is { } name ? TimeForm.CanonicalZone(name) ?? name : null;
            if (update.SeriesStart is not { } anchor
                || !FieldComparison.SameMoment(times.Start, Move(resource, update).Map(anchor, TimeOnly.MinValue))
                || !string.Equals(zone, FieldComparison.ZoneKey(update.Changed), StringComparison.Ordinal)
                || EventLength.Between(times.Start, times.End) != EventLength.Between(update.Changed.Start, update.Changed.End))
            {
                return false;
            }

            remaining = kinds.Where(kind => kind != CalendarFieldKind.Time);
        }

        CalendarEventFields series = resource.FieldsOf(new EventTarget { Own = master, Source = master, Form = times.Form, Start = times.Start, End = times.End });
        return remaining.All(kind => FieldComparison.Same(kind, series, update.Changed));
    }

    /// <summary>欄位依固定的順序。</summary>
    public static IReadOnlyList<CalendarFieldKind> Ordered(IEnumerable<CalendarFieldKind> kinds)
    {
        HashSet<CalendarFieldKind> set = [.. kinds];
        return [.. FieldComparison.All.Where(set.Contains)];
    }

    /// <summary>欄位的時區名稱：資料庫的時區或檔內的定義；沒有名稱或無法辨識時為 <see langword="null"/>。</summary>
    public static DateTimeZone? Resolve(EditableResource resource, string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : TimeZoneNames.FromDatabase(name) ?? resource.Reader.Zones.Resolve(name);

    /// <summary>例外的這個欄位與系列原本的值相同（提醒只在兩者都可以表示時比較）。</summary>
    private static bool SameAsSeries(EventComponent exception, CalendarFieldKind kind, CalendarEventFields series, bool exceptionAllDay, bool seriesAllDay) => kind switch
    {
        CalendarFieldKind.Summary => EventReader.Summary(exception) == series.Summary,
        CalendarFieldKind.Location => EventReader.Location(exception) == series.Location,
        CalendarFieldKind.Description => EventReader.Description(exception) == series.Description,
        CalendarFieldKind.Transparency => EventReader.Transparency(exception) == series.Transparency,
        CalendarFieldKind.Alarms => EventAlarms.Read(exception.Block, exceptionAllDay) is { Editable: true } alarms
            && exceptionAllDay == seriesAllDay
            && FieldComparison.Same(kind, series with { Alarms = alarms.Alarms }, series),
        _ => false,
    };
}
