using Urras.Core.Localization;

namespace Urras.Core.Settings;

// "3 days ago", "last month": how long ago something happened, the way GitHub Desktop says it
public static class RelativeTime
{
    // Below this, "just now"; above it, the seconds are counted
    private const int JUST_NOW_SECONDS = 10;
    private const int MINUTE = 60;
    private const int HOUR = 60 * MINUTE;
    private const int DAY = 24 * HOUR;
    private const int MONTH_DAYS = 30;
    private const int YEAR_DAYS = 365;

    public static string Describe(DateTimeOffset when, DateTimeOffset now)
    {
        double seconds = (now - when).TotalSeconds;
        if (seconds < JUST_NOW_SECONDS)
            return Tr.T("TIME.JUST_NOW");
        if (seconds < MINUTE)
            return Tr.Count("TIME.SECONDS_AGO", (int)seconds);
        if (seconds < HOUR)
            return Tr.Count("TIME.MINUTES_AGO", (int)(seconds / MINUTE));
        if (seconds < DAY)
            return Tr.Count("TIME.HOURS_AGO", (int)(seconds / HOUR));

        int days = (int)(seconds / DAY);
        if (days == 1)
            return Tr.T("TIME.YESTERDAY");
        if (days < MONTH_DAYS)
            return Tr.Count("TIME.DAYS_AGO", days);
        if (days < YEAR_DAYS)
        {
            int months = days / MONTH_DAYS;
            return months == 1 ? Tr.T("TIME.LAST_MONTH") : Tr.Count("TIME.MONTHS_AGO", months);
        }

        int years = days / YEAR_DAYS;
        return years == 1 ? Tr.T("TIME.LAST_YEAR") : Tr.Count("TIME.YEARS_AGO", years);
    }
}
