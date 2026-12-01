using HouseholdApp.Application.Modules.Expenses.Application.Reports;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public interface IGroupSummaries
{
    /// <summary>Every live expense of the group; null when the group is missing, deleted or in another household.</summary>
    Task<GroupSummary?> GetAsync(Guid householdId, Guid groupId, CancellationToken ct = default);
}
