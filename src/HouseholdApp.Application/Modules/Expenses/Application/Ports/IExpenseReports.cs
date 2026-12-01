using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Shared.Domain;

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
public sealed record ReportFilter(
    Guid? CategoryId = null, bool Uncategorized = false, Guid? GroupId = null, ExpenseKind? Kind = null);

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

    Task<InsightsReport> GetInsightsAsync(
        Guid householdId, Guid viewerId, ReportPeriod period, ReportPerspective perspective, CancellationToken ct = default);

    /// <summary>Every expense of the period, oldest first, for a CSV download.</summary>
    Task<IReadOnlyList<ExportRow>> ExportAsync(Guid householdId, Guid viewerId, ReportPeriod period, CancellationToken ct = default);

    /// <summary>The household's current month so far against the usual month on the same day, and its top category.</summary>
    Task<MonthGlance> GetMonthGlanceAsync(Guid householdId, CancellationToken ct = default);

    /// <summary>What active plans and recurring templates of live groups will create over the next 12 months.</summary>
    Task<CommitmentsReport> GetCommitmentsAsync(
        Guid householdId, Guid viewerId, ReportPerspective perspective, CancellationToken ct = default);
}

/// <summary>One calendar month ahead; amounts are in the requested perspective.</summary>
public sealed record CommitmentMonth(DateOnly Month, long InstallmentCents, long RecurringCents, IReadOnlyList<CommittedItem> Items)
{
    public long TotalCents => InstallmentCents + RecurringCents;
}

/// <summary>An active installment plan: Done of Count installments recorded, the next one's amount and what remains.</summary>
public sealed record PlanProgress(
    Guid PlanId, string Description, string GroupIcon, int Done, int Count, long NextCents, long RemainingCents, DateOnly EndDate);

/// <summary>A recurring template's cost per occurrence, per month and per year; paused ones are shown but never counted.</summary>
public sealed record RecurringCost(
    Guid Id, string Description, string GroupIcon, RecurrenceFrequency Frequency, long AmountCents, long MonthlyCents,
    long YearlyCents, bool IsPaused);

public sealed record CommitmentsReport(
    ReportPerspective Perspective,
    long MonthlyFixedCents,
    IReadOnlyList<CommitmentMonth> Months,
    IReadOnlyList<PlanProgress> Plans,
    IReadOnlyList<RecurringCost> Recurring)
{
    public long NextTwelveMonthsCents => Months.Sum(m => m.TotalCents);
    public long YearlyRecurringCents => Recurring.Where(r => !r.IsPaused).Sum(r => r.YearlyCents);
}

public sealed record InsightsReport(
    InsightsTotals Totals,
    IReadOnlyDictionary<Guid, ExpenseCategoryDto> Categories,
    YearToDate Ytd,
    IReadOnlyList<PriceTrend> PriceTrends,
    IReadOnlyList<RecurringPriceChange> RecurringChanges,
    IReadOnlyList<TreeBranch> Tree,
    IReadOnlyList<PayerFlow> Flows,
    IReadOnlyList<BalancePoint> Balance,
    IReadOnlyList<SettlementMonth> Settlements,
    IReadOnlyDictionary<Guid, string> MemberNames);

/// <summary>A recurring template whose amount was edited; amounts are the template's full cost.</summary>
public sealed record RecurringPriceChange(Guid TemplateId, string Description, DateOnly Date, long OldCents, long NewCents);

/// <summary>One CSV line: the expense's full cost, the viewer's share and who paid.</summary>
public sealed record ExportRow(
    DateOnly Date, string Description, ExpenseCategoryDto? Category, string GroupName, ExpenseKind Kind,
    long TotalCents, long ViewerShareCents, string PaidBy);

/// <summary>
/// The month in progress for the whole household: spent through today against the average of earlier months on the
/// same day (ComparisonMonths is 0 before there is any history), and the category it spent most on.
/// </summary>
public sealed record MonthGlance(
    DateOnly Month, DateOnly Today, long SoFarCents, long UsualCents, int ComparisonMonths,
    ExpenseCategoryDto? TopCategory, long TopCategoryCents, bool TopIsUncategorized)
{
    public bool HasSpending => SoFarCents > 0;
    public decimal? Change => ComparisonMonths == 0 || UsualCents == 0 ? null : (SoFarCents - UsualCents) / (decimal)UsualCents;
}
