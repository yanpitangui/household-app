using HouseholdApp.Application.Modules.Expenses.Application.Import;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Shared.Domain;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

public sealed class CategoryFillService(
    IQuerySession querySession,
    IExpenseCommands expenseCommands,
    IExpenseCategories categories) : ICategoryFill
{
    public async Task<CategoryFillPreview> PreviewAsync(
        Guid householdId, Guid groupId, string csv, CancellationToken ct = default)
    {
        var (plan, errors) = await PlanAsync(householdId, groupId, csv, ct);
        if (plan is null) return new CategoryFillPreview(null, [], errors);

        var household = (await categories.ListAsync(householdId, includeArchived: true, ct))
            .Select(c => (c.Id, c.Key, c.Name, c.IsArchived)).ToList();
        var rows = plan.Categories
            .Select(c => new FillCategoryRow(c.Category, c.Count, SplitwiseCategoryDefaults.For(c.Category, household)))
            .ToList();
        return new CategoryFillPreview(plan, rows, []);
    }

    public async Task<CategoryFillResult> ApplyAsync(
        Guid householdId, Guid groupId, string csv, IReadOnlyDictionary<string, CategoryTarget> mapping,
        CancellationToken ct = default)
    {
        var (plan, errors) = await PlanAsync(householdId, groupId, csv, ct);
        if (plan is null)
            throw new DomainRuleException("Errors.CategoryFill.BadFile", errors.FirstOrDefault()?.Code ?? "The file can't be read.");

        // One new category per name, however many Splitwise categories point at it.
        var created = 0;
        var createdByName = new Dictionary<string, Guid>();
        var resolved = new Dictionary<string, Guid>();
        foreach (var (splitwise, target) in mapping)
        {
            switch (target)
            {
                case CategoryTarget.Existing existing:
                    resolved[splitwise] = existing.CategoryId;
                    break;
                case CategoryTarget.Create create:
                    var key = DescriptionKey.For(create.Name);
                    if (!createdByName.TryGetValue(key, out var id))
                    {
                        (id, var isNew) = await CreateOrFindAsync(householdId, create.Name, ct);
                        createdByName[key] = id;
                        if (isNew) created++;
                    }
                    resolved[splitwise] = id;
                    break;
            }
        }

        var byExpense = plan.Matched
            .Where(m => resolved.ContainsKey(m.SplitwiseCategory))
            .ToDictionary(m => m.ExpenseId, m => (Guid?)resolved[m.SplitwiseCategory]);
        var batchId = Guid.CreateVersion7();
        var categorized = await expenseCommands.CategorizeManyAsync(householdId, byExpense, batchId, ct);
        return new CategoryFillResult(batchId, categorized, created);
    }

    public async Task<int> UndoAsync(Guid householdId, Guid batchId, CancellationToken ct = default)
    {
        var ids = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && e.CategoryBatchId == batchId && !e.IsVoided)
            .Select(e => e.Id)
            .ToListAsync(ct);
        return await expenseCommands.CategorizeAsync(householdId, ids.ToList(), categoryId: null, ct: ct);
    }

    private async Task<(CategoryFillPlan? Plan, IReadOnlyList<ImportError> Errors)> PlanAsync(
        Guid householdId, Guid groupId, string csv, CancellationToken ct)
    {
        var group = await querySession.LoadAsync<ExpenseGroupDocument>(groupId, ct);
        if (group is null || group.HouseholdId != householdId || group.DeletedAt is not null)
            throw new DomainRuleException("Errors.Group.NotFound", "Expense group not found.");

        var parsed = SplitwiseCsvParser.Parse(csv);
        if (parsed.File is null) return (null, parsed.Errors);

        var expenses = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && e.ExpenseGroupId == groupId)
            .ToListAsync(ct);
        var candidates = expenses.Select(e => new FillCandidate(
            e.Id, e.Date, e.RecordedAt, e.Description, e.TotalCents, e.IsVoided, e.CategoryId, e.CorrectedFromExpenseId))
            .ToList();
        return (SplitwiseCategoryFillPlanner.Build(parsed.File, candidates), []);
    }

    // A name taken meanwhile (or by an archived category's restore) resolves to that category instead of failing.
    private async Task<(Guid Id, bool IsNew)> CreateOrFindAsync(Guid householdId, string name, CancellationToken ct)
    {
        var key = DescriptionKey.For(name);
        var existing = (await categories.ListAsync(householdId, ct: ct))
            .FirstOrDefault(c => c.Name is not null && DescriptionKey.For(c.Name) == key);
        return existing is not null
            ? (existing.Id, false)
            : (await categories.CreateAsync(householdId, name, "🏷️", ct), true);
    }
}
