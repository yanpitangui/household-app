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
    IExpenseHomeSummary expenses,
    IHouseholdClock clock) : IHomeDashboard
{
    public async Task<HomeDashboard> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default)
    {
        var today = await clock.TodayAsync(householdId, ct);

        // Lists and tasks each open their own pooled connection, so they run alongside the expense reads.
        var listsTask = lists.ListAsync(householdId, ct);
        var tasksTask = tasks.ListAsync(householdId, includeCompleted: false, ct);
        var summary = await expenses.GetAsync(householdId, viewerId, ct);

        var pending = (await listsTask).Sum(l => l.TotalItems - l.CompletedItems);
        var open = await tasksTask;

        return new HomeDashboard(
            today,
            (int)pending,
            HomeAgenda.Tasks(open, viewerId, today),
            summary.Balances,
            HomeAgenda.Build(open, summary.Upcoming.Items, viewerId, today),
            summary.Month);
    }
}
