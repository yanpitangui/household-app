using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Modules.Tasks.Application.Ports;

namespace HouseholdApp.Application.Modules.Home.Application;

/// <summary>The task counts the home shows; pure, so the date rules are tested without a database.</summary>
public static class HomeTaskCounts
{
    // Task due dates are calendar dates stored at midnight UTC.
    private static DateOnly? Due(TaskSummary t) => t.DueDate is { } d ? DateOnly.FromDateTime(d.UtcDateTime) : null;

    private static bool Concerns(TaskSummary t, Guid viewerId) => t.AssignedTo is null || t.AssignedTo == viewerId;

    public static HomeTasks Count(IReadOnlyList<TaskSummary> open, Guid viewerId, DateOnly today) =>
        new(
            open.Count(t => t.AssignedTo == viewerId),
            open.Count(t => Concerns(t, viewerId) && Due(t) < today));
}
