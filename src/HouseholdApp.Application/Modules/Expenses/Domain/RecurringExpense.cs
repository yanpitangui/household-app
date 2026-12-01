using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Time;

namespace HouseholdApp.Application.Modules.Expenses.Domain;

// Stored as integers in the projection document, so new members take new numbers.
public enum RecurringExpenseStatus { Active = 0, Ended = 1, Paused = 2 }

/// <summary>
/// A template that creates one Expense per occurrence of its schedule, read on the household's wall clock (the zone
/// every operation receives). Event-sourced: each operation builds its event,
/// applies it and raises it, so replaying the stream (Create + Apply) rebuilds the same state.
/// </summary>
public sealed class RecurringExpense : AggregateRoot
{
    public const int MaxCatchUp = 100;

    public Guid Id { get; private set; }
    public Guid HouseholdId { get; private set; }
    public Guid ExpenseGroupId { get; private set; }
    public string Description { get; private set; } = default!;
    public IReadOnlyList<FundingSource> FundingSources { get; private set; } = [];
    public IReadOnlyList<Allocation> Allocations { get; private set; } = [];
    public RecurrenceSchedule Schedule { get; private set; } = default!;
    public DateTimeOffset NextOccurrenceAt { get; private set; }
    public RecurringExpenseStatus Status { get; private set; }
    public Guid? CategoryId { get; private set; }

    private RecurringExpense() { }

    public static RecurringExpense Create(
        Guid householdId, Guid expenseGroupId, string description,
        IReadOnlyList<FundingSource> fundingSources, IReadOnlyList<Allocation> allocations,
        RecurrenceSchedule schedule, TimeZoneInfo zone, bool catchUp, DateTimeOffset now, Guid performedByUserId,
        Guid? id = null, Guid? categoryId = null)
    {
        Validate(fundingSources, allocations);

        var zoned = schedule.In(zone);
        var startsInThePast = schedule.FirstDate < HouseholdTime.Today(zone, now);
        if (startsInThePast && catchUp && zoned.CountThrough(now) > MaxCatchUp)
            throw new DomainRuleException("Errors.Recurring.CatchUpLimit", $"A catch-up can create at most {MaxCatchUp} expenses.", MaxCatchUp);

        var next = startsInThePast && !catchUp ? zoned.NextAfter(now) : zoned.At(0);
        var created = new RecurringExpenseCreated(
            Guid.CreateVersion7(), now, id ?? Guid.CreateVersion7(), householdId, expenseGroupId, description,
            fundingSources, allocations, schedule, next, performedByUserId, LocalTime: true, CategoryId: categoryId);

        var template = Create(created);
        template.Raise(created);
        return template;
    }

    /// <summary>Dates due at <paramref name="now"/>, oldest first. Empty unless the template is active.</summary>
    public IReadOnlyList<DateOnly> DueOccurrences(DateTimeOffset now, TimeZoneInfo zone)
    {
        if (Status != RecurringExpenseStatus.Active) return [];
        var zoned = Schedule.In(zone);
        var due = new List<DateOnly>();
        for (var at = NextOccurrenceAt; at <= now; at = zoned.NextAfterDateOf(at))
            due.Add(zoned.DateOf(at));
        return due;
    }

    public Expense BuildExpense(DateOnly date, DateTimeOffset now, bool coveredByCreatedEvent) =>
        Expense.Record(
            HouseholdId, ExpenseGroupId, Description, new DateTimeOffset(date, TimeOnly.MinValue, TimeSpan.Zero),
            FundingSources, Allocations, now, performedByUserId: FundingSources[0].UserId,
            id: RecurrenceSchedule.OccurrenceId(Id, date), recurringExpenseId: Id,
            coveredByPlanEvent: coveredByCreatedEvent, categoryId: CategoryId);

    public void MarkOccurred(DateOnly date, DateTimeOffset now, TimeZoneInfo zone, bool skipped = false)
    {
        var zoned = Schedule.In(zone);
        var next = zoned.NextAfter(zoned.AtDate(date));
        var occurred = new RecurringExpenseOccurred(Guid.CreateVersion7(), now, Id, HouseholdId, date, next, skipped);
        Apply(occurred);
        Raise(occurred);
    }

    public void Update(
        string description, IReadOnlyList<FundingSource> fundingSources, IReadOnlyList<Allocation> allocations,
        RecurrenceSchedule schedule, TimeZoneInfo zone, DateTimeOffset now, Guid performedByUserId,
        Guid? categoryId)
    {
        EnsureNotEnded();
        Validate(fundingSources, allocations);
        if (schedule.FirstDate != Schedule.FirstDate && schedule.FirstDate < HouseholdTime.Today(zone, now))
            throw new DomainRuleException("Errors.Recurring.FirstDatePast", "A changed first date must be today or later.");

        var unchanged = schedule == Schedule;
        var next = unchanged ? NextOccurrenceAt : schedule.In(zone).NextAfter(now);
        var updated = new RecurringExpenseUpdated(
            Guid.CreateVersion7(), now, Id, HouseholdId, ExpenseGroupId, description, fundingSources, allocations,
            schedule, next, FundingSources.Sum(f => f.Cents), performedByUserId, LocalTime: true, CategoryId: categoryId);
        Apply(updated);
        Raise(updated);
    }

    /// <summary>Moves the template (and the occurrences it records from now on) to <paramref name="categoryId"/>.</summary>
    public void Categorize(Guid? categoryId, DateTimeOffset now, Guid performedByUserId)
    {
        EnsureNotEnded();
        if (CategoryId == categoryId) return;
        var categorized = new RecurringExpenseCategorized(
            Guid.CreateVersion7(), now, Id, HouseholdId, categoryId, performedByUserId);
        Apply(categorized);
        Raise(categorized);
    }

    public void End(DateTimeOffset now, Guid performedByUserId)
    {
        EnsureNotEnded();
        var ended = new RecurringExpenseEnded(
            Guid.CreateVersion7(), now, Id, HouseholdId, ExpenseGroupId, Description, performedByUserId);
        Apply(ended);
        Raise(ended);
    }

    /// <summary>Applies <see cref="MemberRemoval"/>; false when the template is ended or the member has no part in it.</summary>
    public bool RemoveMember(Guid userId, DateTimeOffset now, TimeZoneInfo zone, Guid performedByUserId)
    {
        if (Status == RecurringExpenseStatus.Ended) return false;
        switch (MemberRemoval.For(FundingSources, Allocations, userId))
        {
            case MemberRemoval.Ended:
                End(now, performedByUserId);
                return true;
            case MemberRemoval.Redistributed r:
                Update(Description, FundingSources, r.Allocations, Schedule, zone, now, performedByUserId, CategoryId);
                return true;
            default:
                return false;
        }
    }

    public void Pause(DateTimeOffset now, Guid performedByUserId)
    {
        if (Status != RecurringExpenseStatus.Active)
            throw Status == RecurringExpenseStatus.Ended
                ? new DomainRuleException("Expenses.Recurring.AlreadyEnded", "This recurring expense has ended.")
                : new DomainRuleException("Expenses.Recurring.AlreadyPaused", "This recurring expense is not active.");
        var paused = new RecurringExpensePaused(
            Guid.CreateVersion7(), now, Id, HouseholdId, ExpenseGroupId, Description, performedByUserId);
        Apply(paused);
        Raise(paused);
    }

    public void Resume(DateTimeOffset now, TimeZoneInfo zone, Guid performedByUserId)
    {
        if (Status != RecurringExpenseStatus.Paused)
            throw Status == RecurringExpenseStatus.Ended
                ? new DomainRuleException("Expenses.Recurring.AlreadyEnded", "This recurring expense has ended.")
                : new DomainRuleException("Expenses.Recurring.AlreadyActive", "This recurring expense is not paused.");
        var resumed = new RecurringExpenseResumed(
            Guid.CreateVersion7(), now, Id, HouseholdId, ExpenseGroupId, Description, Schedule.In(zone).NextAfter(now),
            performedByUserId);
        Apply(resumed);
        Raise(resumed);
    }

    public static RecurringExpense Create(RecurringExpenseCreated e) => new()
    {
        Id = e.RecurringExpenseId,
        HouseholdId = e.HouseholdId,
        ExpenseGroupId = e.ExpenseGroupId,
        Description = e.Description,
        FundingSources = e.FundingSources,
        Allocations = e.Allocations,
        Schedule = e.Schedule,
        NextOccurrenceAt = e.NextOccurrenceAt,
        Status = RecurringExpenseStatus.Active,
        CategoryId = e.CategoryId
    };

    public void Apply(RecurringExpenseUpdated e)
    {
        Description = e.Description;
        FundingSources = e.FundingSources;
        Allocations = e.Allocations;
        Schedule = e.Schedule;
        NextOccurrenceAt = e.NextOccurrenceAt;
        CategoryId = e.CategoryId;
    }

    public void Apply(RecurringExpenseCategorized e) => CategoryId = e.CategoryId;

    public void Apply(RecurringExpenseScheduleLocalized e) => Schedule = e.Schedule;

    public void Apply(RecurringExpenseOccurred e) => NextOccurrenceAt = e.NextOccurrenceAt;
    public void Apply(RecurringExpenseEnded e) => Status = RecurringExpenseStatus.Ended;

    public void Apply(RecurringExpensePaused e) => Status = RecurringExpenseStatus.Paused;

    public void Apply(RecurringExpenseResumed e)
    {
        Status = RecurringExpenseStatus.Active;
        NextOccurrenceAt = e.NextOccurrenceAt;
    }

    private void EnsureNotEnded()
    {
        if (Status == RecurringExpenseStatus.Ended)
            throw new DomainRuleException("Expenses.Recurring.AlreadyEnded", "This recurring expense has ended.");
    }

    private static void Validate(IReadOnlyList<FundingSource> fundingSources, IReadOnlyList<Allocation> allocations)
    {
        if (fundingSources.Count == 0 || allocations.Count == 0)
            throw new DomainRuleException("Errors.Recurring.NeedsMembers", "A recurring expense needs a payer and at least one member.");
        if (fundingSources.Sum(f => f.Cents) <= 0)
            throw new DomainRuleException("Errors.Recurring.AmountPositive", "A recurring expense needs an amount above zero.");
        if (fundingSources.Sum(f => f.Cents) != allocations.Sum(a => a.Cents))
            throw new DomainRuleException("Errors.SumMismatch", "Funding sources must equal allocations.");
    }
}
