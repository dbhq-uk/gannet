using System.Globalization;

namespace Gannet.Web.Components;

/// <summary>Dates as the UI writes them: the day with its ordinal, then the full month, then the year.</summary>
public static class UiDates
{
    /// <summary>"19th October 2026".</summary>
    public static string Long(DateTimeOffset date) =>
        string.Create(CultureInfo.InvariantCulture, $"{date.Day}{Suffix(date.Day)} {date:MMMM yyyy}");

    private static string Suffix(int day) => day switch
    {
        11 or 12 or 13 => "th",
        _ => (day % 10) switch { 1 => "st", 2 => "nd", 3 => "rd", _ => "th" },
    };
}
