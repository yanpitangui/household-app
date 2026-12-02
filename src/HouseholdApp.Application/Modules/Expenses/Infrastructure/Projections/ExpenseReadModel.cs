using HouseholdApp.Application.Modules.Expenses.Domain;
using Marten.Events.Aggregation;

namespace HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;

public sealed class ExpenseReadModel
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public Guid ExpenseGroupId { get; set; }
    public string Description { get; set; } = default!;
    public string DescriptionKey { get; set; } = "";
    public string DescriptionStem { get; set; } = "";
    public DateTimeOffset Date { get; set; }
    public long TotalCents { get; set; }
    public bool IsVoided { get; set; }
    public string? VoidReason { get; set; }
    public IReadOnlyList<FundingSource> FundingSources { get; set; } = [];
    public IReadOnlyList<Allocation> Allocations { get; set; } = [];
    public DateTimeOffset RecordedAt { get; set; }
    public Guid? CorrectedFromExpenseId { get; set; }
    // Flat copy of Installment.PlanId so plan lookups use a plain indexed column.
    public Guid? InstallmentPlanId { get; set; }
    public InstallmentLink? Installment { get; set; }
    public Guid? RecurringExpenseId { get; set; }
    public Guid? CategoryId { get; set; }
    // Batch of the latest categorization, so undoing a fill clears only what that fill still decides.
    public Guid? CategoryBatchId { get; set; }
    // Category before the latest categorization, where undoing its batch puts the expense back.
    public Guid? PreviousCategoryId { get; set; }
    // Batch of the latest rename and the description before it, for undoing a bulk rename.
    public Guid? RenameBatchId { get; set; }
    public string? PreviousDescription { get; set; }
}

public partial class ExpenseReadModelProjection : SingleStreamProjection<ExpenseReadModel, Guid>
{
    public void Apply(ExpenseRecorded e, ExpenseReadModel model)
    {
        model.Id = e.ExpenseId;
        model.HouseholdId = e.HouseholdId;
        model.ExpenseGroupId = e.ExpenseGroupId;
        Describe(model, e.Description);
        model.Date = e.Date;
        model.TotalCents = e.FundingSources.Sum(f => f.Cents);
        model.FundingSources = e.FundingSources;
        model.Allocations = e.Allocations;
        model.RecordedAt = e.OccurredAt;
        model.CorrectedFromExpenseId = e.CorrectedFromExpenseId;
        model.Installment = e.Installment;
        model.InstallmentPlanId = e.Installment?.PlanId;
        model.RecurringExpenseId = e.RecurringExpenseId;
        model.CategoryId = e.CategoryId;
    }

    public void Apply(ExpenseCategorized e, ExpenseReadModel model)
    {
        model.CategoryId = e.CategoryId;
        model.CategoryBatchId = e.BatchId;
        model.PreviousCategoryId = e.PreviousCategoryId;
    }

    public void Apply(ExpenseRenamed e, ExpenseReadModel model)
    {
        Describe(model, e.Description);
        model.RenameBatchId = e.BatchId;
        model.PreviousDescription = e.PreviousDescription;
    }

    public void Apply(ExpenseVoided e, ExpenseReadModel model)
    {
        model.IsVoided = true;
        model.VoidReason = e.Reason;
    }

    private static void Describe(ExpenseReadModel model, string description)
    {
        model.Description = description;
        model.DescriptionKey = DescriptionKey.For(description);
        model.DescriptionStem = DescriptionStem.For(description);
    }
}
