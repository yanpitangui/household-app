using HouseholdApp.Application.Modules.Expenses.Application.Ports;

namespace HouseholdApp.Application.Modules.Home.Application.Ports;

/// <summary>Open tasks for the viewer, and how many of the viewer's or nobody's tasks are past due.</summary>
public sealed record HomeTasks(int Mine, int Overdue);

public enum AgendaKind { Task, Installment, Recurring }

/// <summary>One thing due in the next week: a task (yours or nobody's) or an expense a plan or template will create.</summary>
public sealed record AgendaItem(
    DateOnly Date, AgendaKind Kind, string Title, bool IsMine = false, long Cents = 0, int? Number = null, int? Count = null);

/// <summary>What the household home shows, as of <see cref="Today"/> in the household's time zone.</summary>
public sealed record HomeDashboard(
    DateOnly Today,
    int PendingItems,
    HomeTasks Tasks,
    IReadOnlyList<MemberBalance> Balances,
    IReadOnlyList<AgendaItem> Agenda,
    MonthGlance Month);

public interface IHomeDashboard
{
    Task<HomeDashboard> GetAsync(Guid householdId, Guid viewerId, CancellationToken ct = default);
}
