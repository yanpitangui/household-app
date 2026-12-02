using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Modules.Lists.Application.Ports;
using HouseholdApp.Application.Modules.Tasks.Application.Ports;
using HouseholdApp.Application.Shared.Time;

namespace HouseholdApp.Application.Modules.Home.Application.Operations;

/// <summary>Composes the household home from each module's own query ports.</summary>
internal sealed class HomeDashboardService(
    IListQueries lists,
    ITaskQueries tasks,
    IExpenseQueries expenses,
    IHouseholdClock clock) : IHomeDashboard
{
    public async Task<HomeDashboard> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default)
    {
        var today = await clock.TodayAsync(householdId, ct);

        // Lists and tasks each open their own pooled connection, so they run alongside the balance read.
        var listsTask = lists.ListAsync(householdId, ct);
        var tasksTask = tasks.ListAsync(householdId, includeCompleted: false, ct);
        var balances = await expenses.GetBalancesAsync(householdId, viewerId, ct: ct);

        var pending = (await listsTask).Sum(l => l.TotalItems - l.CompletedItems);

        return new HomeDashboard(
            today,
            (int)pending,
            HomeTaskCounts.Count(await tasksTask, viewerId, today),
            balances);
    }
}
