using HouseholdApp.Application.Modules.Expenses.Application.Ports;

namespace HouseholdApp.Application.Modules.Home.Application.Ports;

/// <summary>Open tasks for the viewer, and how many of the viewer's or nobody's tasks are past due.</summary>
public sealed record HomeTasks(int Mine, int Overdue);

/// <summary>What the household home shows, as of <see cref="Today"/> in the household's time zone.</summary>
public sealed record HomeDashboard(
    DateOnly Today,
    int PendingItems,
    HomeTasks Tasks,
    IReadOnlyList<MemberBalance> Balances);

public interface IHomeDashboard
{
    Task<HomeDashboard> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default);
}
