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
        var forecastName = l["Insights.Pace.Forecast"].Value;
        var days = pace.Average.Count;
        var labels = Enumerable.Range(1, days).Select(d => d.ToString(CultureInfo.CurrentCulture)).ToList();
        var series = new List<object>
        {
            new { name = averageName, type = "line", symbol = "none", lineStyle = new { color = Neutral, width = 2, type = "dashed" }, itemStyle = new { color = Neutral }, data = pace.Average.Select(c => c / 100m).ToList() },
            new { name = actualName, type = "line", symbol = "none", lineStyle = new { color = Palette[0], width = 2 }, itemStyle = new { color = Palette[0] }, areaStyle = new { color = Palette[0], opacity = 0.12 }, data = pace.Actual.Select(c => c is { } v ? v / 100m : (decimal?)null).ToList() },
        };
        string Day(int d) => month.Start.AddDays(d).ToString("d MMM", CultureInfo.CurrentCulture);
        var tooltips = new List<IReadOnlyList<string>>
        {
            pace.Average.Select((c, d) => $"{Day(d)} · {averageName}: {ReportCharts.Money(c)}").ToList(),
            pace.Actual.Select((c, d) => c is { } v ? $"{actualName}: {ReportCharts.Money(v)}" : "").ToList(),
        };
        var legend = new List<string> { actualName, averageName };
        if (pace.Forecast is { } forecast)
        {
            // Same hue as this month, dotted: it continues the actual line from today.
            series.Add(new { name = forecastName, type = "line", symbol = "none", lineStyle = new { color = Palette[0], width = 2, type = "dotted" }, itemStyle = new { color = Palette[0] }, data = forecast.Select(c => c is { } v ? v / 100m : (decimal?)null).ToList() });
            tooltips.Add(forecast.Select(c => c is { } v ? $"{forecastName}: {ReportCharts.Money(v)}" : "").ToList());
            legend.Add(forecastName);
        }
        var option = new
        {
            grid = new { left = 8, right = 8, top = 36, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, data = legend },
            tooltip = new { trigger = "axis" },
            xAxis = new { type = "category", data = labels, boundaryGap = false },
            yAxis = new { type = "value" },
            series,
        };
        return new ChartSpec(option, tooltips, MoneyAxis: true);
    }

    /// <summary>Usual one-off spending per day of the month; the peak stretch in the accent color.</summary>
    public static ChartSpec DayOfMonth(DayOfMonthSpend rhythm, IStringLocalizer l)
    {
        var days = Enumerable.Range(1, rhythm.AverageCents.Count).ToList();
        bool Peak(int day) => day >= rhythm.PeakStart && day <= rhythm.PeakEnd;
        var option = new
        {
            grid = new { left = 8, right = 8, top = 12, bottom = 4, containLabel = true },
            tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
            xAxis = new { type = "category", data = days.Select(d => d.ToString(CultureInfo.CurrentCulture)).ToList() },
            yAxis = new { type = "value" },
            series = new[]
            {
                new
                {
                    type = "bar", barMaxWidth = 12,
                    data = days.Select(d => new
                    {
                        value = rhythm.AverageCents[d - 1] / 100m,
                        itemStyle = new { color = Peak(d) ? Palette[1] : Palette[0], borderRadius = new[] { 3, 3, 0, 0 } },
                    }).ToList(),
                },
            },
        };
        return new ChartSpec(option,
            [days.Select(d => l["Insights.Rhythm.Day", d, ReportCharts.Money(rhythm.AverageCents[d - 1])].Value).ToList()],
            MoneyAxis: true);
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

    /// <summary>The year's twelve months; the most expensive one in the second hue, so it reads without a legend.</summary>
    public static ChartSpec YearMonths(IReadOnlyList<long> months, int topMonth)
    {
        var culture = CultureInfo.CurrentCulture.DateTimeFormat;
        var option = new
        {
            grid = new { left = 8, right = 8, top = 12, bottom = 4, containLabel = true },
            tooltip = new { trigger = "item" },
            xAxis = new { type = "category", data = Enumerable.Range(1, 12).Select(m => culture.GetAbbreviatedMonthName(m)).ToList() },
            yAxis = new { type = "value" },
            series = new object[]
            {
                new
                {
                    type = "bar", barMaxWidth = 24,
                    data = months.Select((c, i) => (object)new
                    {
                        value = c / 100m,
                        itemStyle = new { color = i == topMonth && c > 0 ? Palette[1] : Palette[0], borderRadius = new[] { 4, 4, 0, 0 } },
                    }).ToList(),
                },
            },
        };
        return new ChartSpec(option,
            [months.Select((c, i) => $"{culture.GetMonthName(i + 1)}: {ReportCharts.Money(c)}").ToList()],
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

    public static ChartSpec Ytd(YearToDate ytd, IStringLocalizer l)
    {
        var thisName = ytd.Year.ToString(CultureInfo.InvariantCulture);
        var lastName = (ytd.Year - 1).ToString(CultureInfo.InvariantCulture);
        var start = new DateOnly(ytd.Year, 1, 1);
        var days = Math.Max(ytd.ThisYear.Count, ytd.LastYear.Count);
        string Day(int d) => start.AddDays(d).ToString("d MMM", CultureInfo.CurrentCulture);
        var option = new
        {
            grid = new { left = 8, right = 8, top = 36, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, data = new[] { thisName, lastName } },
            tooltip = new { trigger = "axis" },
            xAxis = new { type = "category", boundaryGap = false, data = Enumerable.Range(0, days).Select(Day).ToList(), axisLabel = new { interval = 30 } },

            yAxis = new { type = "value" },
            series = new object[]
            {
                new { name = lastName, type = "line", symbol = "none", lineStyle = new { color = Neutral, width = 2, type = "dashed" }, itemStyle = new { color = Neutral }, data = ytd.LastYear.Select(c => c / 100m).ToList() },
                new { name = thisName, type = "line", symbol = "none", lineStyle = new { color = Palette[0], width = 2 }, itemStyle = new { color = Palette[0] }, data = ytd.ThisYear.Select(c => c is { } v ? v / 100m : (decimal?)null).ToList() },
            },
        };
        return new ChartSpec(option,
        [
            Enumerable.Range(0, days).Select(d => $"{Day(d)} · {lastName}: {ReportCharts.Money(d < ytd.LastYear.Count ? ytd.LastYear[d] : 0)}").ToList(),
            Enumerable.Range(0, days).Select(d => d < ytd.ThisYear.Count && ytd.ThisYear[d] is { } v ? $"{thisName}: {ReportCharts.Money(v)}" : "").ToList(),
        ], MoneyAxis: true);
    }

    public static ChartSpec Tree(
        IReadOnlyList<TreeBranch> tree, IReadOnlyDictionary<Guid, ExpenseCategoryDto> categories, IStringLocalizer l)
    {
        var colors = CategoryColors(tree.Where(b => b.CategoryId is not null).Select(b => b.CategoryId!.Value), categories);
        string Name(Guid? id) => id is { } c && categories.GetValueOrDefault(c) is { } cat ? $"{cat.Icon} {l.CategoryName(cat)}" : l["Expenses.Category.None"].Value;
        var option = new
        {
            tooltip = new { trigger = "item" },
            series = new object[]
            {
                new
                {
                    type = "treemap", roam = false, nodeClick = "zoomToNode", leafDepth = 1,
                    left = 0, right = 0, top = 0, bottom = 28,
                    breadcrumb = new { show = true, bottom = 0, itemStyle = new { color = "#2a2019", borderColor = "#3d2f24", textStyle = new { color = "#ede8e3" } } },
                    label = new { show = true, color = "#ffffff", fontSize = 12 },
                    upperLabel = new { show = false },
                    itemStyle = new { borderColor = "#18130f", borderWidth = 2, gapWidth = 2 },
                    data = tree.Select(b => new
                    {
                        name = Name(b.CategoryId),
                        value = b.Cents / 100m,
                        itemStyle = new { color = b.CategoryId is { } id ? colors[id] : Neutral },
                        children = b.Leaves.Select(d => new { name = d.Description, value = d.Cents / 100m }).ToList(),
                    }).ToList(),
                },
            },
        };
        return new ChartSpec(option, [], NameValueTooltip: true);
    }

    public static ChartSpec Sankey(
        IReadOnlyList<PayerFlow> flows, IReadOnlyDictionary<Guid, ExpenseCategoryDto> categories,
        IReadOnlyDictionary<Guid, string> names, IStringLocalizer l)
    {
        var categoryIds = flows.Where(f => f.CategoryId is not null).Select(f => f.CategoryId!.Value).Distinct();
        var colors = CategoryColors(categoryIds, categories);
        // Category names get a thin space so a member and a category with the same name stay separate nodes.
        string Cat(Guid? id) => (id is { } c && categories.GetValueOrDefault(c) is { } cat ? $"{cat.Icon} {l.CategoryName(cat)}" : l["Expenses.Category.None"].Value) + "\u2009";
        string Payer(Guid id) => names.GetValueOrDefault(id) ?? "?";
        var payers = flows.Select(f => f.PayerId).Distinct().ToList();
        var nodes = payers.Select((p, i) => new { name = Payer(p), itemStyle = new { color = Palette[(i + 1) % Palette.Length] } })
            .Concat(flows.Select(f => f.CategoryId).Distinct().Select(c => new { name = Cat(c), itemStyle = new { color = c is { } id ? colors[id] : Neutral } }))
            .ToList();
        var option = new
        {
            tooltip = new { trigger = "item" },
            series = new object[]
            {
                new
                {
                    type = "sankey", left = 0, right = 0, top = 8, bottom = 8, nodeWidth = 10, nodeGap = 10,
                    emphasis = new { focus = "adjacency" },
                    label = new { color = "#ede8e3", fontSize = 12 },
                    // Payers on the left label to their right, categories on the right label to their left: both stay inside.
                    levels = new object[]
                    {
                        new { depth = 0, label = new { position = "right" } },
                        new { depth = 1, label = new { position = "left" } },
                    },
                    lineStyle = new { color = "gradient", opacity = 0.35 },
                    data = nodes,
                    links = flows.Select(f => new { source = Payer(f.PayerId), target = Cat(f.CategoryId), value = f.Cents / 100m }).ToList(),
                },
            },
        };
        return new ChartSpec(option, [], NameValueTooltip: true);
    }

    public static ChartSpec Balance(IReadOnlyList<BalancePoint> points, IStringLocalizer l)
    {
        string Label(BalancePoint p) => p.Cents switch
        {
            > 0 => l["Insights.Balance.Owed", ReportCharts.Money(p.Cents)].Value,
            < 0 => l["Insights.Balance.Owe", ReportCharts.Money(-p.Cents)].Value,
            _ => l["Insights.Balance.Even"].Value,
        };
        var option = new
        {
            // The last month's label is centered on the edge without a boundary gap, so the grid leaves room for it.
            grid = new { left = 8, right = 24, top = 12, bottom = 4, containLabel = true },
            tooltip = new { trigger = "axis" },
            xAxis = new { type = "category", boundaryGap = false, data = points.Select(p => p.Month.ToString("MMM yy", CultureInfo.CurrentCulture).Replace(".", "")).ToList() },
            yAxis = new { type = "value" },
            series = new object[]
            {
                new
                {
                    type = "line", symbol = "circle", symbolSize = 8, lineStyle = new { color = Palette[0], width = 2 }, itemStyle = new { color = Palette[0] },
                    areaStyle = new { color = Palette[0], opacity = 0.10 },
                    markLine = new { silent = true, symbol = "none", lineStyle = new { color = Neutral, type = "solid", width = 1 }, label = new { show = false }, data = new[] { new { yAxis = 0 } } },
                    data = points.Select(p => p.Cents / 100m).ToList(),
                },
            },
        };
        return new ChartSpec(option,
            [points.Select(p => $"{p.Month.ToString("Y", CultureInfo.CurrentCulture)}: {Label(p)}").ToList()], MoneyAxis: true);
    }

    public static ChartSpec Settlements(IReadOnlyList<SettlementMonth> months, IStringLocalizer l)
    {
        var paid = l["Insights.Settlements.Paid"].Value;
        var received = l["Insights.Settlements.Received"].Value;
        var option = new
        {
            grid = new { left = 8, right = 8, top = 36, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, data = new[] { paid, received } },
            tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
            xAxis = new { type = "category", data = months.Select(m => m.Month.ToString("MMM yy", CultureInfo.CurrentCulture).Replace(".", "")).ToList() },
            yAxis = new { type = "value" },
            series = new object[]
            {
                new { name = paid, type = "bar", barMaxWidth = 14, barGap = "20%", itemStyle = new { color = Palette[0], borderRadius = new[] { 4, 4, 0, 0 } }, data = months.Select(m => m.PaidCents / 100m).ToList() },
                new { name = received, type = "bar", barMaxWidth = 14, itemStyle = new { color = Palette[1], borderRadius = new[] { 4, 4, 0, 0 } }, data = months.Select(m => m.ReceivedCents / 100m).ToList() },
            },
        };
        return new ChartSpec(option,
        [
            months.Select(m => $"{m.Month.ToString("Y", CultureInfo.CurrentCulture)} · {paid}: {ReportCharts.Money(m.PaidCents)}").ToList(),
            months.Select(m => $"{received}: {ReportCharts.Money(m.ReceivedCents)}").ToList(),
        ], MoneyAxis: true);
    }
}
