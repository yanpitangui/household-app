using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Modules.Tasks.Application.Ports;

namespace HouseholdApp.Application.Modules.Home.Application;

/// <summary>The week ahead and the task counts; pure, so the date rules are tested without a database.</summary>
public static class HomeAgenda
{
    public const int Days = 7;
    public const int MaxItems = 8;

    // Task due dates are calendar dates stored at midnight UTC.
    private static DateOnly? Due(TaskSummary t) => t.DueDate is { } d ? DateOnly.FromDateTime(d.UtcDateTime) : null;

    private static bool Concerns(TaskSummary t, Guid viewerId) => t.AssignedTo is null || t.AssignedTo == viewerId;

    public static HomeTasks Tasks(IReadOnlyList<TaskSummary> open, Guid viewerId, DateOnly today) =>
        new(
            open.Count(t => t.AssignedTo == viewerId),
            open.Count(t => Concerns(t, viewerId) && Due(t) < today));

    public static IReadOnlyList<AgendaItem> Build(
        IReadOnlyList<TaskSummary> open, IReadOnlyList<UpcomingItem> upcoming, Guid viewerId, DateOnly today)
    {
        var end = today.AddDays(Days);
        var tasks = open
            .Where(t => Concerns(t, viewerId) && Due(t) is { } d && d >= today && d < end)
            .Select(t => new AgendaItem(Due(t)!.Value, AgendaKind.Task, t.Title, IsMine: t.AssignedTo == viewerId));
        var expenses = upcoming
            .Where(u => u.FirstDate >= today && u.FirstDate < end)
            .Select(u => new AgendaItem(
                u.FirstDate, u.Source == UpcomingSource.Installment ? AgendaKind.Installment : AgendaKind.Recurring,
                u.Description, Cents: u.TotalCents / Math.Max(u.Occurrences, 1), Number: u.Number, Count: u.Count));
        return tasks.Concat(expenses)
            .OrderBy(i => i.Date).ThenBy(i => i.Kind).ThenBy(i => i.Title)
            .Take(MaxItems)
            .ToList();
    }
}
