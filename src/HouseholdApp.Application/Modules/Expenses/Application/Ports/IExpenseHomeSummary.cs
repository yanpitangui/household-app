namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

/// <summary>What the household home shows of Expenses, for one viewer.</summary>
public sealed record ExpenseHomeSummary(
    UpcomingSummary Upcoming,
    IReadOnlyList<MemberBalance> Balances,
    MonthGlance Month);

public interface IExpenseHomeSummary
{
    /// <summary>
    /// The household-wide upcoming items and the viewer's balances, as <see cref="IExpenseQueries.GetExpensesIndexAsync"/>
    /// and <see cref="IExpenseQueries.GetBalancesAsync"/> give them, plus the month at a glance.
    /// </summary>
    Task<ExpenseHomeSummary> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default);
}
