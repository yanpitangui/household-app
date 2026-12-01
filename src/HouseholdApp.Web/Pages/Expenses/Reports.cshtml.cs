using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Application.Shared.Time;
using HouseholdApp.Web.Shared.Localization;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>
/// Shared by the report pages: granularity, period and perspective from the query string, and links that change one
/// of them while keeping the rest.
/// </summary>
public abstract class ReportPageModel(ICurrentUser currentUser, IHouseholdGuard guard, IHouseholdClock householdClock)
    : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    /// <summary>"month", "quarter" or "year".</summary>
    [BindProperty(SupportsGet = true, Name = "g")]
    public string? GranularityKey { get; set; }

    /// <summary>The period key ("2026-11", "2026-Q4", "2026"); empty means the current one.</summary>
    [BindProperty(SupportsGet = true, Name = "p")]
    public string? PeriodKey { get; set; }

    /// <summary>"household" or "me".</summary>
    [BindProperty(SupportsGet = true, Name = "v")]
    public string? PerspectiveKey { get; set; }

    public ReportPeriod Period { get; private set; } = default!;
    public ReportPeriod Current { get; private set; } = default!;
    public ReportPerspective Perspective { get; private set; }

    /// <summary>Set by pages that only make sense at one granularity, whatever the query string says.</summary>
    protected virtual ReportGranularity? FixedGranularity => null;

    /// <summary>The Razor page these links point at.</summary>
    protected abstract string PageName { get; }

    /// <summary>This page's URL with some of its query values replaced.</summary>
    public string Link(ReportGranularity? granularity = null, ReportPeriod? period = null, ReportPerspective? perspective = null) =>
        LinkTo(PageName, granularity, period, perspective);

    /// <summary>Another report page at the same granularity, period and perspective.</summary>
    public string LinkTo(string page, ReportGranularity? granularity = null, ReportPeriod? period = null, ReportPerspective? perspective = null)
    {
        var g = granularity ?? Period.Granularity;
        // Switching granularity keeps the date in view: November 2026 becomes Q4 2026, then 2026.
        var p = period ?? (granularity is { } changed && changed != Period.Granularity
            ? ReportPeriod.Containing(changed, Period.Start)
            : Period);
        return Url.Page(page, new
        {
            householdId = HouseholdId,
            g = ReportQuery.Key(g),
            p = p.Key,
            v = ReportQuery.Key(perspective ?? Perspective)
        })!;
    }

    protected async Task ResolveAsync()
    {
        var granularity = FixedGranularity ?? ReportQuery.ParseGranularity(GranularityKey);
        Perspective = ReportQuery.ParsePerspective(PerspectiveKey);
        Current = ReportPeriod.Containing(granularity, await householdClock.TodayAsync(HouseholdId));
        Period = ReportPeriod.Parse(granularity, PeriodKey) ?? Current;
    }
}

public class ExpenseReportsModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseReports reports,
    IHouseholdClock householdClock) : ReportPageModel(currentUser, guard, householdClock)
{
    protected override string PageName => "Reports";

    public ExpenseReport Report { get; private set; } = default!;

    public async Task OnGetAsync()
    {
        await ResolveAsync();
        Report = await reports.GetReportAsync(HouseholdId, CurrentUserId, Period, Perspective);
    }

    /// <summary>The drill-down below the charts: the period's expenses in one category, group or type, largest first.</summary>
    public async Task<IActionResult> OnGetExpensesAsync(
        Guid? categoryId, bool uncategorized, Guid? groupId, ExpenseKind? kind, string? title)
    {
        await ResolveAsync();
        var items = await reports.ListExpensesAsync(
            HouseholdId, CurrentUserId, Period, Perspective, new ReportFilter(categoryId, uncategorized, groupId, kind));
        return Partial("_ReportExpenses", new ReportExpensesViewModel(HouseholdId, title ?? "", items, Perspective));
    }

    /// <summary>The period's expenses as CSV, in the viewer's culture (Excel pt-BR expects ";" and decimal commas).</summary>
    public async Task<IActionResult> OnGetCsvAsync()
    {
        await ResolveAsync();
        var rows = await reports.ExportAsync(HouseholdId, CurrentUserId, Period);
        var culture = System.Globalization.CultureInfo.CurrentCulture;
        var separator = culture.TextInfo.ListSeparator;
        string Cell(string? v)
        {
            v ??= "";
            return v.IndexOfAny([separator[0], '"', '\n', '\r']) >= 0 ? $"\"{v.Replace("\"", "\"\"")}\"" : v;
        }
        string Amount(long cents) => (cents / 100m).ToString("0.00", culture);

        var sb = new System.Text.StringBuilder();
        sb.AppendLine(string.Join(separator, new[]
        {
            "Csv.Date", "Csv.Description", "Csv.Category", "Csv.Group", "Csv.Type", "Csv.Total", "Csv.MyShare", "Csv.PaidBy"
        }.Select(k => Cell(Loc["Reports." + k].Value))));
        foreach (var r in rows)
            sb.AppendLine(string.Join(separator, new[]
            {
                r.Date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                r.Description,
                r.Category is { } c ? Loc.CategoryName(c) : "",
                r.GroupName,
                ReportCharts.KindLabel(r.Kind, Loc)[2..].Trim(),
                Amount(r.TotalCents),
                Amount(r.ViewerShareCents),
                r.PaidBy,
            }.Select(Cell)));

        // The byte-order mark makes Excel read the accents as UTF-8.
        var bytes = System.Text.Encoding.UTF8.GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        return File(bytes, "text/csv; charset=utf-8", $"expenses-{Period.Key}.csv");
    }

    public string ExpensesLink(
        Guid? categoryId = null, bool uncategorized = false, Guid? groupId = null, ExpenseKind? kind = null, string? title = null) =>
        Url.Page("Reports", "Expenses", new
        {
            householdId = HouseholdId,
            g = ReportQuery.Key(Period.Granularity),
            p = Period.Key,
            v = ReportQuery.Key(Perspective),
            categoryId,
            uncategorized = uncategorized ? true : (bool?)null,
            groupId,
            kind,
            title
        })!;
}

/// <summary>How report options read in a URL.</summary>
public static class ReportQuery
{
    public static string Key(ReportGranularity g) => g switch
    {
        ReportGranularity.Quarter => "quarter",
        ReportGranularity.Year => "year",
        _ => "month",
    };

    public static string Key(ReportPerspective p) => p == ReportPerspective.Me ? "me" : "household";

    public static ReportGranularity ParseGranularity(string? key) => key?.ToLowerInvariant() switch
    {
        "quarter" => ReportGranularity.Quarter,
        "year" => ReportGranularity.Year,
        _ => ReportGranularity.Month,
    };

    public static ReportPerspective ParsePerspective(string? key) =>
        string.Equals(key, "me", StringComparison.OrdinalIgnoreCase) ? ReportPerspective.Me : ReportPerspective.Household;
}

public sealed record ReportExpensesViewModel(
    Guid HouseholdId, string Title, IReadOnlyList<ReportExpense> Items, ReportPerspective Perspective);
