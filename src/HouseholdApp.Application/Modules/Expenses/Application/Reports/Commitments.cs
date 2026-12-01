using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Shared.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>Where an expense came from: a recurring template, an installment plan (payoffs included) or typed by hand.</summary>
public enum ExpenseKind { OneOff, Recurring, Installment }

/// <summary>An expense that does not exist yet but will: an installment not created or a recurring occurrence ahead.</summary>
public sealed record CommittedItem(
    DateOnly Date, ExpenseKind Kind, Guid SourceId, string Description, long TotalCents, long ViewerShareCents);

/// <summary>A template as the projector reads it.</summary>
public sealed record CommitmentTemplate(
    Guid Id, string Description, RecurrenceSchedule Schedule, long TotalCents, IReadOnlyList<Allocation> Allocations);

/// <summary>
/// What active plans and templates will create between now and <c>until</c>. It reads templates with the schedule the
/// sweep fires and plans with their own terms, the same way Upcoming does, so the months ahead match what will be
/// recorded. Never part of a balance.
/// </summary>
public static class CommitmentProjector
{
    public static IReadOnlyList<CommittedItem> Project(
        IReadOnlyList<(InstallmentPlanDocument Plan, IReadOnlySet<int> CreatedNumbers)> plans,
        IReadOnlyList<CommitmentTemplate> templates,
        DateTimeOffset now, DateOnly today, DateOnly until, TimeZoneInfo zone, Guid viewerId)
    {
        var items = new List<CommittedItem>();

        foreach (var (plan, created) in plans)
        {
            var terms = plan.ToTerms();
            foreach (var n in terms.Numbers.Where(n => !created.Contains(n)))
            {
                var due = terms.DueDate(n);
                // An installment already due is the sweep's to create today; it still belongs to what is owed ahead.
                if (due >= until) continue;
                var share = terms.Allocations(plan.Segments, n).FirstOrDefault(a => a.UserId == viewerId)?.Cents ?? 0;
                items.Add(new CommittedItem(
                    due < today ? today : due, ExpenseKind.Installment, plan.Id, plan.Description, terms.Amount(n), share));
            }
        }

        // The window closes at the start of the day after it, on the household's wall clock.
        var endInstant = new RecurrenceSchedule(RecurrenceFrequency.Daily, until, TimeOnly.MinValue).In(zone).At(0);
        foreach (var t in templates)
        {
            var zoned = t.Schedule.In(zone);
            var share = t.Allocations.FirstOrDefault(a => a.UserId == viewerId)?.Cents ?? 0;
            foreach (var at in zoned.Between(now, endInstant))
                items.Add(new CommittedItem(zoned.DateOf(at), ExpenseKind.Recurring, t.Id, t.Description, t.TotalCents, share));
        }

        return items.OrderBy(i => i.Date).ThenBy(i => i.Description).ToList();
    }

    /// <summary>A recurring amount as a monthly cost: weekly ×52/12, biweekly ×26/12, daily ×365/12, yearly ÷12.</summary>
    public static long MonthlyCost(RecurrenceFrequency frequency, long cents) => frequency switch
    {
        RecurrenceFrequency.Daily => cents * 365 / 12,
        RecurrenceFrequency.Weekly => cents * 52 / 12,
        RecurrenceFrequency.Biweekly => cents * 26 / 12,
        RecurrenceFrequency.Annually => cents / 12,
        _ => cents,
    };

    public static long YearlyCost(RecurrenceFrequency frequency, long cents) => frequency switch
    {
        RecurrenceFrequency.Daily => cents * 365,
        RecurrenceFrequency.Weekly => cents * 52,
        RecurrenceFrequency.Biweekly => cents * 26,
        RecurrenceFrequency.Annually => cents,
        _ => cents * 12,
    };

    public static ExpenseKind KindOf(Guid? recurringExpenseId, Guid? installmentPlanId) =>
        recurringExpenseId is not null ? ExpenseKind.Recurring
        : installmentPlanId is not null ? ExpenseKind.Installment
        : ExpenseKind.OneOff;
}
