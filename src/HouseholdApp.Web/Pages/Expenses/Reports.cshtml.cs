using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Application.Shared.Time;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

public class ExpenseReportsModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseReports reports,
    IHouseholdClock householdClock) : HouseholdPageModel(currentUser, guard)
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
    public ExpenseReport Report { get; private set; } = default!;

    public async Task OnGetAsync()
    {
        await ResolveAsync();
        Report = await reports.GetReportAsync(HouseholdId, CurrentUserId, Period, Perspective);
    }

    /// <summary>The drill-down below the charts: the period's expenses in one category or group, largest first.</summary>
    public async Task<IActionResult> OnGetExpensesAsync(
        Guid? categoryId, bool uncategorized, Guid? groupId, ExpenseKind? kind, string? title)
    {
        await ResolveAsync();
        var items = await reports.ListExpensesAsync(
            HouseholdId, CurrentUserId, Period, Perspective, new ReportFilter(categoryId, uncategorized, groupId, kind));
        return Partial("_ReportExpenses", new ReportExpensesViewModel(HouseholdId, title ?? "", items, Perspective));
    }

    /// <summary>This page's URL with some of its query values replaced.</summary>
    public string Link(ReportGranularity? granularity = null, ReportPeriod? period = null, ReportPerspective? perspective = null)
    {
        var g = granularity ?? Period.Granularity;
        // Switching granularity keeps the date in view: November 2026 becomes Q4 2026, then 2026.
        var p = period ?? (granularity is { } changed && changed != Period.Granularity
            ? ReportPeriod.Containing(changed, Period.Start)
            : Period);
        return Url.Page("Reports", new
        {
            householdId = HouseholdId,
            g = ReportQuery.Key(g),
            p = p.Key,
            v = ReportQuery.Key(perspective ?? Perspective)
        })!;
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

    private async Task ResolveAsync()
    {
        var granularity = ReportQuery.ParseGranularity(GranularityKey);
        Perspective = ReportQuery.ParsePerspective(PerspectiveKey);
        Current = ReportPeriod.Containing(granularity, await householdClock.TodayAsync(HouseholdId));
        Period = ReportPeriod.Parse(granularity, PeriodKey) ?? Current;
    }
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
