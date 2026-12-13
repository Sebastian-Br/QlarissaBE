namespace Qlarissa.Application.Updates;

public static class UpdateSchedule
{
    /// <summary>Fixed UTC reference from which interval slots are counted, so slots never depend on process start time.</summary>
    public static readonly DateTime Epoch = new(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>The first slot (Epoch + n * interval + delay) strictly after <paramref name="nowUtc"/>. Missed slots are never returned.</summary>
    public static DateTime NextSlot(DateTime nowUtc, TimeSpan interval, TimeSpan delay)
    {
        if (interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval));
        if (delay < TimeSpan.Zero || delay >= interval)
            throw new ArgumentOutOfRangeException(nameof(delay));
        if (nowUtc.Kind != DateTimeKind.Utc || nowUtc < Epoch)
            throw new ArgumentOutOfRangeException(nameof(nowUtc), "Must be a UTC time not before the schedule epoch.");

        var elapsedTicks = (nowUtc - Epoch - delay).Ticks;
        var slotsDone = elapsedTicks < 0 ? -1 : elapsedTicks / interval.Ticks;
        return Epoch + TimeSpan.FromTicks((slotsDone + 1) * interval.Ticks) + delay;
    }
}
