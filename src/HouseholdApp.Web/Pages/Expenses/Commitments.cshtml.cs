using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>Money already committed: installments and recurring expenses over the next 12 months.</summary>
public class ExpenseCommitmentsModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseReports reports) : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    [BindProperty(SupportsGet = true, Name = "v")]
    public string? PerspectiveKey { get; set; }

    public ReportPerspective Perspective { get; private set; }
    public CommitmentsReport Report { get; private set; } = default!;

    public async Task OnGetAsync()
    {
        Perspective = ReportQuery.ParsePerspective(PerspectiveKey);
        Report = await reports.GetCommitmentsAsync(HouseholdId, CurrentUserId, Perspective);
    }
}
