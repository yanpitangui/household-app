using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Application.Shared.Time;

namespace HouseholdApp.Web.Pages.Expenses;

public class ExpenseInsightsModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseReports reports,
    IHouseholdClock householdClock) : ReportPageModel(currentUser, guard, householdClock)
{
    protected override string PageName => "Insights";

    public InsightsReport Insights { get; private set; } = default!;

    public async Task OnGetAsync()
    {
        await ResolveAsync();
        Insights = await reports.GetInsightsAsync(HouseholdId, CurrentUserId, Period, Perspective);
    }
}
