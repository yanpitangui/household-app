using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Shared.Events;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.Application.Modules.Expenses.Infrastructure;

/// <summary>Clears the household's cached expense summaries on every event that changes an expense, a settlement or a group's life.</summary>
internal sealed class ExpenseSummaryCacheInvalidationHandler(IFusionCache cache)
    : IEventHandler<ExpenseRecorded>,
      IEventHandler<ExpenseVoided>,
      IEventHandler<ExpenseCategorized>,
      IEventHandler<ExpenseRenamed>,
      IEventHandler<ExpenseGroupDeleted>,
      IEventHandler<ExpenseGroupRestored>,
      IEventHandler<SettlementRecorded>
{
    private ValueTask Clear(Guid householdId, CancellationToken ct) =>
        cache.RemoveByTagAsync(ExpenseSummaryCacheKeys.Household(householdId), token: ct);

    public async Task HandleAsync(ExpenseRecorded e, CancellationToken ct = default) => await Clear(e.HouseholdId, ct);
    public async Task HandleAsync(ExpenseVoided e, CancellationToken ct = default) => await Clear(e.HouseholdId, ct);
    public async Task HandleAsync(ExpenseCategorized e, CancellationToken ct = default) => await Clear(e.HouseholdId, ct);
    public async Task HandleAsync(ExpenseRenamed e, CancellationToken ct = default) => await Clear(e.HouseholdId, ct);
    public async Task HandleAsync(ExpenseGroupDeleted e, CancellationToken ct = default) => await Clear(e.HouseholdId, ct);
    public async Task HandleAsync(ExpenseGroupRestored e, CancellationToken ct = default) => await Clear(e.HouseholdId, ct);
    public async Task HandleAsync(SettlementRecorded e, CancellationToken ct = default) => await Clear(e.HouseholdId, ct);
}
