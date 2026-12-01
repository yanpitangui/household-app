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
    IExpenseReports reports,
    IHouseholdClock clock) : IHomeDashboard
{
    public async Task<HomeDashboard> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default)
    {
        var today = await clock.TodayAsync(householdId, ct);
        var pending = (await lists.ListAsync(householdId, ct)).Sum(l => l.TotalItems - l.CompletedItems);
        var open = await tasks.ListAsync(householdId, includeCompleted: false, ct);
        var upcoming = await expenses.GetUpcomingAsync(householdId, null, viewerId, ct);

        return new HomeDashboard(
            today,
            (int)pending,
            HomeAgenda.Tasks(open, viewerId, today),
            await expenses.GetBalancesAsync(householdId, viewerId, ct: ct),
            HomeAgenda.Build(open, upcoming.Items, viewerId, today),
            await reports.GetMonthGlanceAsync(householdId, ct));
    }
}
