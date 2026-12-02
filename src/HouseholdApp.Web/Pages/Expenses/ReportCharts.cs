using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Web.Shared.Localization;
using Microsoft.Extensions.Localization;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>
/// What a <c>[data-chart]</c> element carries for charts.js: a plain ECharts option (no functions), tooltip text per
/// series and data index, and the URL each data index opens. Money is formatted here so it reads in the viewer's culture.
/// </summary>
public sealed record ChartSpec(
    object Option,
    IReadOnlyList<IReadOnlyList<string>> Tooltips,
    IReadOnlyList<string?>? Clicks = null,
    string? ClickTarget = null,
    bool MoneyAxis = false,
    bool NameValueTooltip = false)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJson() => JsonSerializer.Serialize(this, Json);
}

/// <summary>Builds the report's charts. Colors are the validated dark categorical slots 1 and 2 (blue, orange).</summary>
public static class ReportCharts
{
    public const string Blue = "#3987e5";
    public const string Orange = "#d95926";
    public const string PriorYear = "#8a7b6d";

    // Same shape as money elsewhere in the app: the culture's symbol, then the amount.
    public static string Money(long cents) =>
        $"{CultureInfo.CurrentCulture.NumberFormat.CurrencySymbol} {(cents / 100m).ToString("N2", CultureInfo.CurrentCulture)}";

    /// <summary>"nov", "T4 26" / "Q4 26", "2026": short enough for an axis.</summary>
    public static string ShortLabel(ReportPeriod p, IStringLocalizer l) => p.Granularity switch
    {
        ReportGranularity.Month => p.Start.ToString("MMM", CultureInfo.CurrentCulture).TrimEnd('.'),
        ReportGranularity.Quarter => l["Reports.QuarterShort", p.Quarter, p.Start.ToString("yy", CultureInfo.InvariantCulture)].Value,
        _ => p.Start.Year.ToString(CultureInfo.InvariantCulture),
    };

    /// <summary>"novembro de 2026", "4º trimestre de 2026", "2026".</summary>
    public static string LongLabel(ReportPeriod p, IStringLocalizer l) => p.Granularity switch
    {
        ReportGranularity.Month => p.Start.ToString("Y", CultureInfo.CurrentCulture),
        ReportGranularity.Quarter => l["Reports.QuarterLong", p.Quarter, p.Start.Year].Value,
        _ => p.Start.Year.ToString(CultureInfo.InvariantCulture),
    };

    public static ChartSpec Trend(ExpenseReport report, IStringLocalizer l, Func<ReportPeriod, string> linkFor)
    {
        var trend = report.Totals.Trend;
        var labels = trend.Select(t => ShortLabel(t.Period, l)).ToList();
        var thisName = l["Reports.Trend.Spent"].Value;
        var priorName = l["Reports.Trend.PriorYear"].Value;
        var selected = trend.Count - 1;
        // A year of history earlier than the data adds only a flat line at zero.
        var showPrior = trend.Any(t => t.PriorYearCents > 0);

        var option = new
        {
            grid = new { left = 8, right = 8, top = showPrior ? 36 : 12, bottom = 4, containLabel = true },
            legend = showPrior ? new { top = 0, left = 0, data = new[] { thisName, priorName } } : null,
            tooltip = new { trigger = "axis" },
            xAxis = new { type = "category", data = labels },
            yAxis = new { type = "value" },
            series = new object?[]
            {
                new
                {
                    name = thisName, type = "bar", barMaxWidth = 28,
                    data = trend.Select((t, i) => new
                    {
                        value = t.Cents / 100m,
                        // The selected period is solid; the others step back so the eye lands on it.
                        itemStyle = new { color = Blue, opacity = i == selected ? 1 : 0.55, borderRadius = new[] { 4, 4, 0, 0 } }
                    }).ToList(),
                },
                showPrior
                    ? new
                    {
                        name = priorName, type = "line", symbol = "circle", symbolSize = 8,
                        lineStyle = new { color = PriorYear, width = 2, type = "dashed" },
                        itemStyle = new { color = PriorYear },
                        data = trend.Select(t => t.PriorYearCents / 100m).ToList(),
                    }
                    : null,
            }.Where(x => x is not null).ToArray(),
        };

        return new ChartSpec(
            option,
            [
                trend.Select(t => $"{LongLabel(t.Period, l)}: {Money(t.Cents)}").ToList(),
                trend.Select(t => $"{LongLabel(t.Period.SameLastYear, l)}: {Money(t.PriorYearCents)}").ToList(),
            ],
            Clicks: trend.Select(t => (string?)linkFor(t.Period)).ToList(),
            MoneyAxis: true);
    }

    public static ChartSpec Breakdown(
        IReadOnlyList<(string Label, long Cents, int Count, string Link)> rows, long totalCents, IStringLocalizer l)
    {
        string Share(long cents) => totalCents == 0 ? "" : (cents / (decimal)totalCents).ToString("P0", CultureInfo.CurrentCulture);
        var option = new
        {
            // containLabel covers axis labels only; the right margin holds the value labels.
            grid = new { left = 8, right = 132, top = 4, bottom = 4, containLabel = true },
            tooltip = new { trigger = "item" },
            xAxis = new { type = "value", show = false },
            // Largest on top: the category axis draws its first item at the bottom unless inverted.
            yAxis = new { type = "category", inverse = true, data = rows.Select(r => r.Label).ToList(), axisTick = new { show = false } },
            series = new object[]
            {
                new
                {
                    type = "bar", barMaxWidth = 18, cursor = "pointer",
                    itemStyle = new { color = Blue, borderRadius = new[] { 0, 4, 4, 0 } },
                    label = new { show = true, position = "right", color = "#ede8e3", fontSize = 12, textBorderWidth = 0 },
                    data = rows.Select(r => new
                    {
                        value = r.Cents / 100m,
                        // A literal formatter: braces would be read as template variables.
                        label = new { formatter = $"{Money(r.Cents)} · {Share(r.Cents)}".Replace("{", "(").Replace("}", ")") }
                    }).ToList(),
                },
            },
        };
        return new ChartSpec(
            option,
            [rows.Select(r => $"{r.Label}: {Money(r.Cents)} · {l["Reports.ExpenseCount", r.Count]}").ToList()],
            Clicks: rows.Select(r => (string?)r.Link).ToList(),
            ClickTarget: "#report-drill");
    }

    public static ChartSpec PaidVsShare(ExpenseReport report, IStringLocalizer l)
    {
        var members = report.Members;
        var paid = l["Reports.Paid"].Value;
        var share = l["Reports.Share"].Value;
        var option = new
        {
            grid = new { left = 8, right = 8, top = 36, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, data = new[] { paid, share } },
            tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
            xAxis = new { type = "value" },
            yAxis = new { type = "category", inverse = true, data = members.Select(m => m.DisplayName).ToList(), axisTick = new { show = false } },
            series = new object[]
            {
                new { name = paid, type = "bar", barMaxWidth = 14, barGap = "20%", itemStyle = new { color = Blue, borderRadius = new[] { 0, 4, 4, 0 } }, data = members.Select(m => m.PaidCents / 100m).ToList() },
                new { name = share, type = "bar", barMaxWidth = 14, itemStyle = new { color = Orange, borderRadius = new[] { 0, 4, 4, 0 } }, data = members.Select(m => m.ShareCents / 100m).ToList() },
            },
        };
        return new ChartSpec(
            option,
            [
                members.Select(m => $"{paid}: {Money(m.PaidCents)}").ToList(),
                members.Select(m => $"{share}: {Money(m.ShareCents)}").ToList(),
            ],
            MoneyAxis: true);
    }

    /// <summary>The next 12 months, each bar split into installments and recurring; clicking selects nothing.</summary>
    public static ChartSpec Commitments(CommitmentsReport report, IStringLocalizer l)
    {
        var months = report.Months;
        var installments = l["Reports.Kind.Installment"].Value;
        var recurring = l["Reports.Kind.Recurring"].Value;
        string Month(DateOnly m) => m.ToString("MMM yy", CultureInfo.CurrentCulture).Replace(".", "");
        // Stacked segments: a 2px surface-colored border separates the two fills.
        object Bar(string name, string color, Func<CommitmentMonth, long> cents, bool top) => new
        {
            name, type = "bar", stack = "total", barMaxWidth = 28,
            itemStyle = new { color, borderColor = "#18130f", borderWidth = 1, borderRadius = top ? new[] { 4, 4, 0, 0 } : new[] { 0, 0, 0, 0 } },
            // An empty month draws no segment, so its border doesn't leave a mark on the baseline.
            data = months.Select(m => cents(m) == 0 ? (decimal?)null : cents(m) / 100m).ToList(),
        };
        var option = new
        {
            grid = new { left = 8, right = 8, top = 36, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, data = new[] { installments, recurring } },
            tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
            xAxis = new { type = "category", data = months.Select(m => Month(m.Month)).ToList() },
            yAxis = new { type = "value" },
            series = new[]
            {
                Bar(installments, Blue, m => m.InstallmentCents, top: false),
                Bar(recurring, Orange, m => m.RecurringCents, top: true),
            },
        };
        return new ChartSpec(
            option,
            [
                months.Select(m => $"{m.Month.ToString("Y", CultureInfo.CurrentCulture)} · {installments}: {Money(m.InstallmentCents)}").ToList(),
                months.Select(m => $"{recurring}: {Money(m.RecurringCents)} · {l["Reports.Commitments.MonthTotal", Money(m.TotalCents)]}").ToList(),
            ],
            MoneyAxis: true);
    }

    /// <summary>The monthly installment cost stepping down until the last plan ends.</summary>
    public static ChartSpec Payoff(Payoff payoff, IStringLocalizer l)
    {
        var name = l["Reports.Kind.Installment"].Value;
        var steps = payoff.Steps;
        string Month(DateOnly m) => m.ToString("MMM yy", CultureInfo.CurrentCulture).Replace(".", "");
        var option = new
        {
            grid = new { left = 8, right = 8, top = 12, bottom = 4, containLabel = true },
            tooltip = new { trigger = "axis" },
            xAxis = new { type = "category", data = steps.Select(s => Month(s.Month)).ToList() },
            yAxis = new { type = "value" },
            series = new[]
            {
                new { name, type = "line", step = "end", symbol = "none", lineStyle = new { color = Blue, width = 2 }, itemStyle = new { color = Blue }, areaStyle = new { color = Blue, opacity = 0.12 }, data = steps.Select(s => s.Cents / 100m).ToList() },
            },
        };
        return new ChartSpec(
            option,
            [steps.Select(s => $"{s.Month.ToString("Y", CultureInfo.CurrentCulture)} · {name}: {Money(s.Cents)}").ToList()],
            MoneyAxis: true);
    }

    /// <summary>Each month split into recurring, installments and one-off; a bar opens that month's report.</summary>
    public static ChartSpec FixedVsVariable(IReadOnlyList<KindMonth> months, IStringLocalizer l, Func<DateOnly, string> monthLink)
    {
        var recurring = l["Reports.Kind.Recurring"].Value;
        var installments = l["Reports.Kind.Installment"].Value;
        var oneOff = l["Reports.Kind.OneOff"].Value;
        string Month(DateOnly m) => m.ToString("MMM yy", CultureInfo.CurrentCulture).Replace(".", "");
        string Header(KindMonth m) =>
            m.FixedPercent is { } p
                ? $"{m.Month.ToString("Y", CultureInfo.CurrentCulture)} · {l["Reports.Commitments.FixedPercent", p]}"
                : m.Month.ToString("Y", CultureInfo.CurrentCulture);
        object Bar(string name, string color, Func<KindMonth, long> cents, bool top) => new
        {
            name, type = "bar", stack = "total", barMaxWidth = 28, cursor = "pointer",
            itemStyle = new { color, borderColor = "#18130f", borderWidth = 1, borderRadius = top ? new[] { 4, 4, 0, 0 } : new[] { 0, 0, 0, 0 } },
            data = months.Select(m => cents(m) == 0 ? (decimal?)null : cents(m) / 100m).ToList(),
        };
        var option = new
        {
            grid = new { left = 8, right = 8, top = 36, bottom = 4, containLabel = true },
            legend = new { top = 0, left = 0, data = new[] { recurring, installments, oneOff } },
            tooltip = new { trigger = "axis", axisPointer = new { type = "shadow" } },
            xAxis = new { type = "category", data = months.Select(m => Month(m.Month)).ToList() },
            yAxis = new { type = "value" },
            series = new[]
            {
                Bar(recurring, Orange, m => m.RecurringCents, top: false),
                Bar(installments, Blue, m => m.InstallmentCents, top: false),
                Bar(oneOff, PriorYear, m => m.OneOffCents, top: true),
            },
        };
        return new ChartSpec(
            option,
            [
                months.Select(m => $"{Header(m)} · {recurring}: {Money(m.RecurringCents)}").ToList(),
                months.Select(m => $"{installments}: {Money(m.InstallmentCents)}").ToList(),
                months.Select(m => $"{oneOff}: {Money(m.OneOffCents)}").ToList(),
            ],
            Clicks: months.Select(m => (string?)monthLink(m.Month)).ToList(),
            MoneyAxis: true);
    }

    public static string KindLabel(ExpenseKind kind, IStringLocalizer l) => kind switch
    {
        ExpenseKind.Recurring => "🔁 " + l["Reports.Kind.Recurring"].Value,
        ExpenseKind.Installment => "📆 " + l["Reports.Kind.Installment"].Value,
        _ => "✋ " + l["Reports.Kind.OneOff"].Value,
    };

    public static string CategoryLabel(CategorySlice s, IStringLocalizer l) =>
        s.Category is { } c ? $"{c.Icon} {l.CategoryName(c)}" : l["Expenses.Category.None"].Value;
}
