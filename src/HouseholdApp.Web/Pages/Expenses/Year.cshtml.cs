using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Application.Shared.Time;

namespace HouseholdApp.Web.Pages.Expenses;

public class ExpenseYearModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IYearReviews reviews,
    IExpenseCategories categories,
    IUserQuery users,
    IHouseholdClock householdClock) : ReportPageModel(currentUser, guard, householdClock)
{
    protected override string PageName => "Year";
    protected override ReportGranularity? FixedGranularity => ReportGranularity.Year;

    public YearReview Review { get; private set; } = default!;
    public IReadOnlyDictionary<Guid, ExpenseCategoryDto> Categories { get; private set; } = new Dictionary<Guid, ExpenseCategoryDto>();
    public IReadOnlyDictionary<Guid, string> Names { get; private set; } = new Dictionary<Guid, string>();

    // Names are read here, not cached with the review: renames publish no expense event.
    public async Task OnGetAsync()
    {
        await ResolveAsync();
        Review = await reviews.GetAsync(HouseholdId, CurrentUserId, Period.Start.Year, Perspective);
        Categories = (await categories.ListAsync(HouseholdId, includeArchived: true)).ToDictionary(c => c.Id);
        Names = (await users.GetByIdsAsync(Review.Members.Select(m => m.UserId)))
            .ToDictionary(u => u.Id, u => u.DisplayName);
    }
}
