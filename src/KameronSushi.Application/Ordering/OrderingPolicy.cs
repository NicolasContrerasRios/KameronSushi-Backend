namespace KameronSushi.Application.Ordering;

public sealed record OrderingDay(int Day, bool Enabled, TimeOnly Opens, TimeOnly Closes);
public sealed record OrderingSchedule(bool Enabled, int CutoffMinutes, IReadOnlyList<OrderingDay> Days);
public sealed record OrderingOverride(long? ShiftId, bool Paused, DateTimeOffset? ExtendedUntil);
public sealed record OrderingShift(long Id, DateTimeOffset OpenedAt, int? WaitMin, int? WaitMax);
public sealed record OrderingStatus(bool IsOpen, string Reason, DateTimeOffset? AcceptingUntil,
    DateTimeOffset? ClosesAt, bool StaleShift, bool Paused, int? EstimatedWaitMinMinutes, int? EstimatedWaitMaxMinutes);
public sealed record OrderingConfiguration(OrderingSchedule Schedule, OrderingStatus Status);
public sealed record OrderingControl(string Action, int Minutes = 30);

public static class OrderingPolicy
{
    public static readonly TimeZoneInfo Chile = TimeZoneInfo.FindSystemTimeZoneById("America/Santiago");
    public static OrderingSchedule Default => new(false, 30,
        Enumerable.Range(0, 7).Select(day => new OrderingDay(day, false, new(18, 0), new(0, 0))).ToArray());

    public static void Validate(OrderingSchedule schedule)
    {
        if (schedule.Days is null || schedule.Days.Count != 7 ||
            schedule.Days.Select(x => x.Day).Distinct().Count() != 7 || schedule.Days.Any(x => x.Day is < 0 or > 6))
            throw new ArgumentException("Configura los siete días, una vez cada uno.");
        if (schedule.CutoffMinutes is < 0 or > 240)
            throw new ArgumentException("El corte anticipado debe estar entre 0 y 240 minutos.");
        var intervals = new List<(int Start, int End)>();
        foreach (var day in schedule.Days.Where(x => x.Enabled))
        {
            if (day.Opens == day.Closes) throw new ArgumentException("Apertura y cierre deben ser diferentes.");
            var start = day.Day * 1440 + day.Opens.Hour * 60 + day.Opens.Minute;
            var end = day.Day * 1440 + day.Closes.Hour * 60 + day.Closes.Minute;
            if (end <= start) end += 1440;
            if (end - start <= schedule.CutoffMinutes)
                throw new ArgumentException("El corte anticipado debe ser menor que la duración del horario.");
            intervals.Add((start, end));
        }
        if (schedule.Enabled && intervals.Count == 0) throw new ArgumentException("Habilita al menos un día de atención.");
        foreach (var a in intervals)
        foreach (var b in intervals)
        foreach (var offset in new[] { -10080, 0, 10080 })
            if (!(a == b && offset == 0) && a.Start < b.End + offset && b.Start + offset < a.End)
                throw new ArgumentException("Los horarios de días consecutivos no pueden superponerse.");
    }

    // A repeated Chilean clock hour opens at its first occurrence and closes at its last.
    public static DateTimeOffset At(DateOnly date, TimeOnly time, bool closing)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        while (Chile.IsInvalidTime(local)) local = local.AddMinutes(1);
        var offsets = Chile.IsAmbiguousTime(local) ? Chile.GetAmbiguousTimeOffsets(local) : [Chile.GetUtcOffset(local)];
        return new DateTimeOffset(local, closing ? offsets.Min() : offsets.Max()).ToUniversalTime();
    }

    private static DateOnly BusinessDate(OrderingSchedule schedule, DateTimeOffset openedAt)
    {
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(openedAt, Chile).DateTime);
        var previous = localDate.AddDays(-1);
        var day = schedule.Days.Single(x => x.Day == (int)previous.DayOfWeek);
        if (day.Enabled && day.Closes < day.Opens && openedAt < At(localDate, day.Closes, true)) return previous;
        return localDate;
    }

    public static OrderingStatus Evaluate(OrderingSchedule schedule, OrderingOverride control,
        OrderingShift? shift, DateTimeOffset now)
    {
        OrderingStatus Closed(string reason, bool stale = false) => new(false, reason, null, null, stale, false, null, null);
        if (shift is null) return Closed("No hay un turno de caja abierto.");
        if (!schedule.Enabled)
        {
            var paused = control.ShiftId == shift.Id && control.Paused;
            return new(!paused, paused ? "Recepción de pedidos pausada." : "Recepción manual: configura el horario automático.",
                null, null, false, paused, shift.WaitMin, shift.WaitMax);
        }
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, Chile).DateTime);
        var shiftDate = BusinessDate(schedule, shift.OpenedAt);
        foreach (var date in new[] { today.AddDays(-1), today })
        {
            var day = schedule.Days.Single(x => x.Day == (int)date.DayOfWeek);
            if (!day.Enabled) continue;
            var opens = At(date, day.Opens, false);
            var closes = At(day.Closes <= day.Opens ? date.AddDays(1) : date, day.Closes, true);
            var cutoff = closes.AddMinutes(-schedule.CutoffMinutes);
            var sameShift = shiftDate == date && control.ShiftId == shift.Id;
            var extended = sameShift && control.ExtendedUntil > cutoff ? control.ExtendedUntil : null;
            var until = extended is not null && extended <= closes.AddHours(2) ? extended.Value : cutoff;
            if (now < opens || now >= (until > closes ? until : closes)) continue;
            if (shiftDate != date) return Closed("Quedó un turno anterior abierto. Realiza su arqueo y abre el turno de hoy.", true);
            var paused = sameShift && control.Paused;
            return new(!paused && now < until,
                paused ? "Recepción de pedidos pausada." : now >= until ? "Finalizó la recepción de pedidos de este horario." : "Recibiendo pedidos.",
                until, closes, false, paused, shift.WaitMin, shift.WaitMax);
        }
        return Closed("Fuera del horario de recepción de pedidos.", shiftDate < today);
    }
}
