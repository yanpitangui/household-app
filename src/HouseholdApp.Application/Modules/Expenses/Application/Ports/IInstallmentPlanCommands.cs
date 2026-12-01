namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public interface IInstallmentPlanCommands
{
    /// <summary>Creates the plan and, in the same transaction, every installment already due (catch-up).</summary>
    Task<Guid> CreateAsync(
        Guid householdId, Guid groupId, string description, Guid payerId, long totalCents, long downPaymentCents,
        int count,
        DateOnly purchaseDate, DateOnly firstDate, IReadOnlyList<AllocationDto> allocations,
        Guid? categoryId = null, CancellationToken ct = default);

    /// <summary>Description, payer, split and category for the installments not created yet.</summary>
    Task UpdateAsync(
        Guid householdId, Guid planId, string description, Guid payerId, IReadOnlyList<AllocationDto> allocations,
        Guid? categoryId, CancellationToken ct = default);

    /// <summary>Early Payoff; returns the payoff Expense id.</summary>
    /// <summary>Sets only the category; installments already created keep theirs.</summary>
    Task CategorizeAsync(Guid householdId, Guid planId, Guid? categoryId, CancellationToken ct = default);

    Task<Guid> PayRemainingEarlyAsync(
        Guid householdId, Guid planId, long payoffCents, string payoffDescription, CancellationToken ct = default);

    Task CancelAsync(Guid householdId, Guid planId, bool voidCreated, CancellationToken ct = default);

    /// <summary>Creates every due installment that does not exist yet, for every active plan, with "today" in each plan's Household Time Zone. Safe to rerun.</summary>
    Task RunSweepAsync(CancellationToken ct = default);
}
