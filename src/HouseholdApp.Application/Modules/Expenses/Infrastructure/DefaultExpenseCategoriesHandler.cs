using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Households.Domain;
using HouseholdApp.Application.Shared.Events;

namespace HouseholdApp.Application.Modules.Expenses.Infrastructure;

public sealed class DefaultExpenseCategoriesHandler(IExpenseCategories categories) : IEventHandler<HouseholdCreated>
{
    public Task HandleAsync(HouseholdCreated evt, CancellationToken ct) =>
        categories.SeedDefaultsAsync(evt.HouseholdId, ct);
}
