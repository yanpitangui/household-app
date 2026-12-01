using HouseholdApp.Application.Shared.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Domain;

public sealed class Expense : AggregateRoot
{
    public Guid Id { get; private set; }
    public Guid HouseholdId { get; private set; }
    public Guid ExpenseGroupId { get; private set; }
    public string Description { get; private set; } = default!;
    public DateTimeOffset Date { get; private set; }
    public IReadOnlyList<FundingSource> FundingSources { get; private set; } = [];
    public IReadOnlyList<Allocation> Allocations { get; private set; } = [];
    public bool IsVoided { get; private set; }
    public InstallmentLink? Installment { get; private set; }
    public Guid? RecurringExpenseId { get; private set; }
    public Guid? CategoryId { get; private set; }

    private Expense() { }

    public static Expense Record(
        Guid householdId,
        Guid expenseGroupId,
        string description,
        DateTimeOffset date,
        IReadOnlyList<FundingSource> fundingSources,
        IReadOnlyList<Allocation> allocations,
        DateTimeOffset now,
        Guid performedByUserId,
        Guid? id = null,
        Guid? recurringExpenseId = null,
        Guid? correctedFromExpenseId = null,
        InstallmentLink? installment = null,
        bool coveredByPlanEvent = false,
        Guid? categoryId = null)
    {
        Validate(fundingSources, allocations);

        var expense = new Expense
        {
            Id = id ?? Guid.CreateVersion7(),
            HouseholdId = householdId,
            ExpenseGroupId = expenseGroupId,
            Description = description,
            Date = date,
            FundingSources = fundingSources,
            Allocations = allocations,
            Installment = installment,
            RecurringExpenseId = recurringExpenseId,
            CategoryId = categoryId
        };

        expense.Raise(new ExpenseRecorded(
            Guid.CreateVersion7(), now, expense.Id, householdId, expenseGroupId,
            description, date, fundingSources, allocations, performedByUserId,
            recurringExpenseId, correctedFromExpenseId, installment, coveredByPlanEvent, categoryId));

        return expense;
    }

    public void Void(
        string? reason, DateTimeOffset now, Guid performedByUserId, Guid? correctedByExpenseId = null,
        bool coveredByPlanEvent = false)
    {
        if (IsVoided) throw new DomainRuleException("Errors.Expense.AlreadyVoided", "Expense is already voided.");
        IsVoided = true;
        Raise(new ExpenseVoided(
            Guid.CreateVersion7(), now, Id, HouseholdId, reason, FundingSources, Allocations,
            performedByUserId, Description, correctedByExpenseId, ExpenseGroupId, Installment, coveredByPlanEvent));
    }

    /// <summary>
    /// The event that moves an expense to <paramref name="categoryId"/>, or null when it is already there. Static so
    /// bulk changes can decide from the read model (current category, voided) without replaying each stream.
    /// </summary>
    public static ExpenseCategorized? Categorize(
        Guid expenseId, Guid householdId, Guid? currentCategoryId, bool isVoided, Guid? categoryId,
        DateTimeOffset now, Guid performedByUserId, Guid? batchId = null)
    {
        if (isVoided) throw new DomainRuleException("Errors.Expense.Voided", "A voided expense can't be changed.");
        if (currentCategoryId == categoryId) return null;
        return new ExpenseCategorized(
            Guid.CreateVersion7(), now, expenseId, householdId, categoryId, performedByUserId, batchId, currentCategoryId);
    }

    /// <summary>
    /// The event that renames an expense to <paramref name="description"/> (trimmed), or null when it already has it.
    /// Static for the same reason as <see cref="Categorize"/>.
    /// </summary>
    public static ExpenseRenamed? Rename(
        Guid expenseId, Guid householdId, string currentDescription, bool isVoided, string description,
        DateTimeOffset now, Guid performedByUserId, Guid? batchId = null)
    {
        if (isVoided) throw new DomainRuleException("Errors.Expense.Voided", "A voided expense can't be changed.");
        var trimmed = description.Trim();
        if (trimmed.Length == 0)
            throw new DomainRuleException("Errors.Expense.DescriptionRequired", "A description is required.");
        if (trimmed == currentDescription) return null;
        return new ExpenseRenamed(
            Guid.CreateVersion7(), now, expenseId, householdId, trimmed, currentDescription, performedByUserId, batchId);
    }

    public static Expense Create(ExpenseRecorded e) => new()
    {
        Id = e.ExpenseId,
        HouseholdId = e.HouseholdId,
        ExpenseGroupId = e.ExpenseGroupId,
        Description = e.Description,
        Date = e.Date,
        FundingSources = e.FundingSources,
        Allocations = e.Allocations,
        Installment = e.Installment,
        RecurringExpenseId = e.RecurringExpenseId,
        CategoryId = e.CategoryId
    };

    public void Apply(ExpenseVoided e) => IsVoided = true;
    public void Apply(ExpenseCategorized e) => CategoryId = e.CategoryId;
    public void Apply(ExpenseRenamed e) => Description = e.Description;

    private static void Validate(IReadOnlyList<FundingSource> funding, IReadOnlyList<Allocation> allocations)
    {
        var totalFunded = funding.Sum(f => f.Cents);
        var totalAllocated = allocations.Sum(a => a.Cents);
        if (totalFunded != totalAllocated)
            throw new DomainRuleException("Errors.SumMismatch",
                $"Sum of funding sources ({totalFunded}) must equal sum of allocations ({totalAllocated}).");
        if (totalFunded <= 0)
            throw new DomainRuleException("Errors.Expense.AmountPositive", "Expense amount must be positive.");
    }
}
