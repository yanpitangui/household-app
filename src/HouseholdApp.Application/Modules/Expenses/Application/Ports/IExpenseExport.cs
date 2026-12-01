using HouseholdApp.Application.Modules.Expenses.Application.Export;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public interface IExpenseExport
{
    /// <summary>
    /// Live groups (one when <paramref name="groupId"/> is set) with their live expenses and settlements. Category names
    /// come from <paramref name="categoryName"/>, so the caller picks the language.
    /// </summary>
    Task<IReadOnlyList<GroupExport>> GroupsAsync(
        Guid householdId, Guid? groupId, Func<ExpenseCategoryDto, string> categoryName, CancellationToken ct = default);

    /// <summary>Recurring expenses and installment plans of live groups that are still running.</summary>
    Task<IReadOnlyList<CommitmentExportRow>> CommitmentsAsync(Guid householdId, CancellationToken ct = default);
}
