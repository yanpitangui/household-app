using System.Globalization;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Web.Shared.Localization;
using Microsoft.Extensions.Localization;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>Charts of the Insights page; money is formatted here, colors are the validated dark categorical slots.</summary>
public static class InsightCharts
{
    // Dark-mode categorical slots in validated order (blue, orange, aqua, yellow, magenta, green, violet, red).
    public static readonly string[] Palette = ["#3987e5", "#d95926", "#199e70", "#c98500", "#d55181", "#0ca30c", "#9085e9", "#e66767"];
    public const string Neutral = "#8a7b6d";
    public const string Others = "#5c4f44";

    /// <summary>
    /// A color per category that never depends on rank: each category keeps its slot (by creation order) wherever it
    /// appears; a clash inside one chart moves the later one to the next free slot.
    /// </summary>
    public static IReadOnlyDictionary<Guid, string> CategoryColors(
        IEnumerable<Guid> shown, IReadOnlyDictionary<Guid, ExpenseCategoryDto> all)
    {
        var stable = all.Values.OrderBy(c => c.Key is null).ThenBy(c => c.Key).ThenBy(c => c.Id).Select(c => c.Id).ToList();
        var used = new HashSet<int>();
        var colors = new Dictionary<Guid, string>();
        foreach (var id in shown)
        {
            var slot = Math.Max(stable.IndexOf(id), 0) % Palette.Length;
            for (var i = 0; i < Palette.Length && used.Contains(slot); i++) slot = (slot + 1) % Palette.Length;
            used.Add(slot);
            colors[id] = Palette[slot];
        }
        return colors;
    }

    public static ChartSpec Pace(PaceSeries pace, ReportPeriod month, IStringLocalizer l)
    {
        var actualName = l["Insights.Pace.ThisMonth"].Value;
        var averageName = l["Insights.Pace.Average", pace.ComparisonMonths].Value;
        var days = pace.Average.Count;
        var labels = Enumerable.Range(1, days).Select(d => d.ToString(CultureInfo.CurrentCulture)).ToList();
        var option = new
        {
            grid = new { left = 8, right = 8, top = 36, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, data = new[] { actualName, averageName } },
            tooltip = new { trigger = "axis" },
            xAxis = new { type = "category", data = labels, boundaryGap = false },
            yAxis = new { type = "value" },
            series = new object[]
            {
                new { name = averageName, type = "line", symbol = "none", lineStyle = new { color = Neutral, width = 2, type = "dashed" }, itemStyle = new { color = Neutral }, data = pace.Average.Select(c => c / 100m).ToList() },
                new { name = actualName, type = "line", symbol = "none", lineStyle = new { color = Palette[0], width = 2 }, itemStyle = new { color = Palette[0] }, areaStyle = new { color = Palette[0], opacity = 0.12 }, data = pace.Actual.Select(c => c is { } v ? v / 100m : (decimal?)null).ToList() },
            },
        };
        string Day(int d) => month.Start.AddDays(d).ToString("d MMM", CultureInfo.CurrentCulture);
        return new ChartSpec(option,
        [
            pace.Average.Select((c, d) => $"{Day(d)} · {averageName}: {ReportCharts.Money(c)}").ToList(),
            pace.Actual.Select((c, d) => c is { } v ? $"{actualName}: {ReportCharts.Money(v)}" : "").ToList(),
        ], MoneyAxis: true);
    }

    public static ChartSpec OverTime(
        CategoriesOverTime overTime, IReadOnlyDictionary<Guid, ExpenseCategoryDto> categories, IStringLocalizer l)
    {
        var colors = CategoryColors(overTime.Series.Where(s => s.CategoryId is not null).Select(s => s.CategoryId!.Value), categories);
        string Name(CategorySeriesKey s) =>
            s.IsOthers ? l["Insights.Others"].Value
            : s.CategoryId is { } id && categories.GetValueOrDefault(id) is { } c ? $"{c.Icon} {l.CategoryName(c)}"
            : l["Expenses.Category.None"].Value;
        string Color(CategorySeriesKey s) =>
            s.IsOthers ? Others : s.CategoryId is { } id ? colors[id] : Neutral;

        var names = overTime.Series.Select(Name).ToList();
        var option = new
        {
            grid = new { left = 8, right = 8, top = 64, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, type = "scroll", data = names },
            tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
            xAxis = new { type = "category", data = overTime.Periods.Select(p => ReportCharts.ShortLabel(p, l)).ToList() },
            yAxis = new { type = "value" },
            series = overTime.Series.Select((s, i) => new
            {
                name = names[i], type = "bar", stack = "total", barMaxWidth = 28,
                // A surface-colored border keeps a gap between stacked segments.
                itemStyle = new { color = Color(s), borderColor = "#18130f", borderWidth = 1 },
                data = overTime.Cents.Select(p => p[i] == 0 ? (decimal?)null : p[i] / 100m).ToList(),
            }).ToList(),
        };
        return new ChartSpec(option,
            overTime.Series.Select((s, i) => (IReadOnlyList<string>)overTime.Cents.Select((p, j) =>
                $"{(i == 0 ? ReportCharts.LongLabel(overTime.Periods[j], l) + " · " : "")}{names[i]}: {ReportCharts.Money(p[i])}").ToList()).ToList(),
            MoneyAxis: true);
    }

    public static ChartSpec Weekdays(IReadOnlyList<WeekdaySpend> days, IStringLocalizer l)
    {
        var culture = CultureInfo.CurrentCulture.DateTimeFormat;
        var option = new
        {
            grid = new { left = 8, right = 8, top = 12, bottom = 4, containLabel = true },
            tooltip = new { trigger = "item" },
            xAxis = new { type = "category", data = days.Select(d => culture.GetAbbreviatedDayName(d.Day)).ToList() },
            yAxis = new { type = "value" },
            series = new object[]
            {
                new { type = "bar", barMaxWidth = 28, itemStyle = new { color = Palette[0], borderRadius = new[] { 4, 4, 0, 0 } }, data = days.Select(d => d.Cents / 100m).ToList() },
            },
        };
        return new ChartSpec(option,
            [days.Select(d => $"{culture.GetDayName(d.Day)}: {ReportCharts.Money(d.Cents)} · {l["Reports.ExpenseCount", d.Count]}").ToList()],
            MoneyAxis: true);
    }

    /// <summary>One square per day of the period, darker to brighter blue with the amount.</summary>
    public static ChartSpec Calendar(IReadOnlyList<DaySpend> days, ReportPeriod period, IStringLocalizer l)
    {
        var max = Math.Max(days.Max(d => d.Cents), 1) / 100m;
        // A year reads as a strip of weeks; a month or quarter as a wall calendar, weekdays across.
        var year = period.Granularity == ReportGranularity.Year;
        var option = new
        {
            tooltip = new { trigger = "item" },
            visualMap = new
            {
                show = false, min = 0, max,
                // One hue, light to dark: the step from the surface carries "nothing spent".
                inRange = new { color = new[] { "#221a14", "#1d3a63", "#2f6fc0", "#3987e5", "#9cc4f5" } },
            },
            calendar = new
            {
                range = new[] { period.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), period.End.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) },
                left = year ? 32 : 48, right = 8, top = year ? 24 : 28, bottom = 4,
                cellSize = new object[] { "auto", year ? 13 : period.Granularity == ReportGranularity.Quarter ? 18 : 28 },
                orient = year ? "horizontal" : "vertical",
                splitLine = new { show = false },
                itemStyle = new { borderColor = "#18130f", borderWidth = 2, color = "#221a14" },
                // Names from the viewer's culture; ECharts wants the days Sunday first.
                dayLabel = new { firstDay = 1, nameMap = CultureInfo.CurrentCulture.DateTimeFormat.ShortestDayNames, color = "#b8a898" },
                monthLabel = new { nameMap = CultureInfo.CurrentCulture.DateTimeFormat.AbbreviatedMonthNames.Take(12).Select(m => m.TrimEnd('.')).ToArray(), color = "#b8a898" },
                yearLabel = new { show = false },
            },
            series = new object[]
            {
                new
                {
                    type = "heatmap", coordinateSystem = "calendar",
                    data = days.Select(d => new object[] { d.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), d.Cents / 100m }).ToList(),
                },
            },
        };
        return new ChartSpec(option,
            [days.Select(d => $"{d.Date.ToString("ddd, d MMM", CultureInfo.CurrentCulture)}: {ReportCharts.Money(d.Cents)}").ToList()]);
    }

    public static int CalendarHeight(ReportPeriod period) => period.Granularity switch
    {
        ReportGranularity.Year => 150,
        ReportGranularity.Quarter => 14 * 18 + 40,
        _ => 6 * 28 + 40,
    };
}
