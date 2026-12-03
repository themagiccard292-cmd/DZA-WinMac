namespace DZA.Core.Calendar;

/// <summary>One cell of a month grid.</summary>
public readonly record struct CalendarDay(DateOnly Date, bool InMonth, bool IsToday, bool IsWeekend);

/// <summary>A six-week month grid (always 42 cells so the widget never changes height) starting on the user's first day of the week.</summary>
public static class CalendarMonth
{
    public static IReadOnlyList<CalendarDay> Build(int year, int month, DateOnly today, DayOfWeek firstDay)
    {
        var first = new DateOnly(year, month, 1);
        var offset = ((int)first.DayOfWeek - (int)firstDay + 7) % 7;
        var start = first.AddDays(-offset);
        var days = new List<CalendarDay>(42);
        for (var i = 0; i < 42; i++)
        {
            var d = start.AddDays(i);
            days.Add(new CalendarDay(d, d.Month == month && d.Year == year, d == today, d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday));
        }
        return days;
    }

    /// <summary>Single-letter weekday headers in display order.</summary>
    public static IReadOnlyList<DayOfWeek> WeekdayOrder(DayOfWeek firstDay) =>
        [.. Enumerable.Range(0, 7).Select(i => (DayOfWeek)(((int)firstDay + i) % 7))];

    public static (int Year, int Month) Shift(int year, int month, int delta)
    {
        var d = new DateOnly(year, month, 1).AddMonths(delta);
        return (d.Year, d.Month);
    }
}
