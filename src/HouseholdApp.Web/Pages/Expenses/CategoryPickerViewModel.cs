using HouseholdApp.Application.Modules.Expenses.Application.Ports;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>A category select posting <see cref="FieldName"/>; with <see cref="ShowNone"/> the first option means "no category".</summary>
public sealed record CategoryPickerViewModel(
    IReadOnlyList<ExpenseCategoryDto> Categories, Guid? Selected, string FieldName = "CategoryId", string? IdPrefix = null,
    bool ShowNone = true)
{
    public string Prefix => IdPrefix ?? FieldName;
}
