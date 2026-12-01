using System.Globalization;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

public enum ReportGranularity { Month, Quarter, Year }

/// <summary>Whose money a report counts: the full cost of each expense, or only the viewer's share of it.</summary>
public enum ReportPerspective { Household, Me }

/// <summary>A calendar month, quarter or year; <see cref="Start"/> is always its first day.</summary>
public sealed record ReportPeriod
{
    public ReportGranularity Granularity { get; }
    public DateOnly Start { get; }

    private ReportPeriod(ReportGranularity granularity, DateOnly start)
    {
        Granularity = granularity;
        Start = start;
    }

    public static ReportPeriod Containing(ReportGranularity granularity, DateOnly date) => granularity switch
    {
        ReportGranularity.Month => new(granularity, new DateOnly(date.Year, date.Month, 1)),
        ReportGranularity.Quarter => new(granularity, new DateOnly(date.Year, (date.Month - 1) / 3 * 3 + 1, 1)),
        _ => new(granularity, new DateOnly(date.Year, 1, 1)),
    };

    /// <summary>First day after the period.</summary>
    public DateOnly End => Granularity switch
    {
        ReportGranularity.Month => Start.AddMonths(1),
        ReportGranularity.Quarter => Start.AddMonths(3),
        _ => Start.AddYears(1),
    };

    public int Months => Granularity switch
    {
        ReportGranularity.Month => 1,
        ReportGranularity.Quarter => 3,
        _ => 12,
    };

    /// <summary>How many periods the trend chart shows, the selected one last.</summary>
    public int TrendLength => Granularity switch
    {
        ReportGranularity.Month => 12,
        ReportGranularity.Quarter => 8,
        _ => 5,
    };

    public int Quarter => (Start.Month - 1) / 3 + 1;

    public ReportPeriod Shift(int periods) => new(Granularity, Start.AddMonths(periods * Months));

    public ReportPeriod Previous => Shift(-1);
    public ReportPeriod Next => Shift(1);
    public ReportPeriod SameLastYear => new(Granularity, Start.AddYears(-1));

    public bool Contains(DateOnly date) => date >= Start && date < End;

    /// <summary>The trend window, oldest first, ending with this period.</summary>
    public IReadOnlyList<ReportPeriod> Trend() =>
        Enumerable.Range(0, TrendLength).Select(i => Shift(i - TrendLength + 1)).ToList();

    /// <summary>Months of the period up to and including <paramref name="today"/>'s month (all of them once it is over).</summary>
    public int MonthsElapsed(DateOnly today)
    {
        if (today >= End) return Months;
        if (today < Start) return 0;
        return (today.Year - Start.Year) * 12 + today.Month - Start.Month + 1;
    }

    /// <summary>"2026-11", "2026-Q4" or "2026": the period in a URL.</summary>
    public string Key => Granularity switch
    {
        ReportGranularity.Month => Start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
        ReportGranularity.Quarter => $"{Start.Year}-Q{Quarter}",
        _ => Start.Year.ToString(CultureInfo.InvariantCulture),
    };

    public static ReportPeriod? Parse(ReportGranularity granularity, string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return null;
        key = key.Trim();
        switch (granularity)
        {
            case ReportGranularity.Month
                when DateOnly.TryParseExact(key + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month):
                return Containing(granularity, month);
            case ReportGranularity.Quarter:
                var parts = key.Split("-Q", StringSplitOptions.None);
                if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var qYear)
                    && int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var q)
                    && q is >= 1 and <= 4 && qYear is >= 1 and <= 9999)
                    return new(granularity, new DateOnly(qYear, (q - 1) * 3 + 1, 1));
                return null;
            case ReportGranularity.Year
                when int.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var year) && year is >= 1 and <= 9999:
                return new(granularity, new DateOnly(year, 1, 1));
            default:
                return null;
        }
    }
}
