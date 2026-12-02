namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>One installment still to be created, its amount already in the requested perspective.</summary>
public sealed record PayoffSlot(Guid PlanId, string Description, DateOnly DueDate, long Cents);

/// <summary>What installments cost in one month ahead.</summary>
public sealed record PayoffStep(DateOnly Month, long Cents);

/// <summary>A plan's last installment is behind: from <see cref="Month"/> on, its monthly amount is gone.</summary>
public sealed record PayoffMilestone(DateOnly Month, Guid PlanId, string Description, long DropCents);

public sealed record Payoff(IReadOnlyList<PayoffStep> Steps, IReadOnlyList<PayoffMilestone> Milestones)
{
    /// <summary>The first month with no installment left; null when there is none ahead.</summary>
    public DateOnly? FreeFrom => Milestones.Count == 0 ? null : Milestones.Max(m => m.Month);
}

/// <summary>
/// How the monthly installment cost steps down until the last plan ends. Pure, so the steps are tested without a
/// database; an overdue installment the sweep has not created yet counts in the current month.
/// </summary>
public static class PayoffBuilder
{
    public static Payoff Build(IReadOnlyList<PayoffSlot> slots, DateOnly today)
    {
        var firstMonth = new DateOnly(today.Year, today.Month, 1);
        DateOnly MonthOf(DateOnly d) => d < firstMonth ? firstMonth : new DateOnly(d.Year, d.Month, 1);

        var counted = slots.Where(s => s.Cents > 0).Select(s => s with { DueDate = MonthOf(s.DueDate) }).ToList();
        if (counted.Count == 0) return new Payoff([], []);

        var end = counted.Max(s => s.DueDate).AddMonths(1);
        var steps = new List<PayoffStep>();
        for (var m = firstMonth; m <= end; m = m.AddMonths(1))
            steps.Add(new PayoffStep(m, counted.Where(s => s.DueDate == m).Sum(s => s.Cents)));

        var milestones = counted
            .GroupBy(s => s.PlanId)
            .Select(g =>
            {
                var last = g.Max(s => s.DueDate);
                return new PayoffMilestone(
                    last.AddMonths(1), g.Key, g.First().Description, g.Where(s => s.DueDate == last).Sum(s => s.Cents));
            })
            .OrderBy(m => m.Month).ThenBy(m => m.Description)
            .ToList();
        return new Payoff(steps, milestones);
    }
}
