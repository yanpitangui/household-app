using HouseholdApp.Application.Modules.Expenses.Application.Ports;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>One page of activity; PreviousMonth (yyyy-MM) is the last month the page before ended on, so its header is not repeated.</summary>
public sealed record ActivityListViewModel(IReadOnlyList<ActivityFeedItem> Items, string? NextCursor, string? PreviousMonth);

/// <summary>Body of the expense sheet; Sheet is null when the expense is gone. ReturnUrl is where a void lands.</summary>
public sealed record ExpenseSheetViewModel(Guid HouseholdId, ExpenseSheet? Sheet, string ReturnUrl);

/// <summary>
/// The category line of an expense row or sheet. With <see cref="Choices"/> it shows the picker, which saves on pick;
/// <see cref="Context"/> keeps ids unique when a row and a sheet show the same expense.
/// </summary>
public sealed record CategoryFieldViewModel(
    Guid HouseholdId, Guid ExpenseId, ExpenseCategoryDto? Category, string Context,
    IReadOnlyList<ExpenseCategoryDto>? Choices = null, string? Error = null)
{
    public string Id => $"cat-{Context}-{ExpenseId:N}";
}
