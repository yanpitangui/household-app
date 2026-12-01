using HouseholdApp.Application.Modules.Expenses.Application.Reports;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public sealed record CategorySlice(ExpenseCategoryDto? Category, long Cents, int Count);

public sealed record GroupSlice(Guid GroupId, string Name, string Icon, long Cents, int Count);

public sealed record MemberSpendRow(Guid UserId, string DisplayName, long PaidCents, long ShareCents);

public sealed record ExpenseReport(
    ReportTotals Totals,
    IReadOnlyList<CategorySlice> ByCategory,
    IReadOnlyList<GroupSlice> ByGroup,
    IReadOnlyList<MemberSpendRow> Members);

/// <summary>What the drill-down lists: one category (null CategoryId with Uncategorized = no category) or one group.</summary>
public sealed record ReportFilter(Guid? CategoryId = null, bool Uncategorized = false, Guid? GroupId = null);

/// <summary>An expense in a drill-down; Cents is what it counts for in the perspective, TotalCents its full cost.</summary>
public sealed record ReportExpense(
    Guid Id, string Description, DateOnly Date, long Cents, long TotalCents,
    string GroupName, string GroupIcon, ExpenseCategoryDto? Category);

public interface IExpenseReports
{
    Task<ExpenseReport> GetReportAsync(
        Guid householdId, Guid viewerId, ReportPeriod period, ReportPerspective perspective, CancellationToken ct = default);

    /// <summary>The period's expenses matching <paramref name="filter"/>, largest first.</summary>
    Task<IReadOnlyList<ReportExpense>> ListExpensesAsync(
        Guid householdId, Guid viewerId, ReportPeriod period, ReportPerspective perspective, ReportFilter filter,
        CancellationToken ct = default);
}
