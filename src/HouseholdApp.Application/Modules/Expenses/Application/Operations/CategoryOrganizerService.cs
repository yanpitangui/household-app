using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

public sealed class CategoryOrganizerService(
    IQuerySession querySession,
    IExpenseCommands expenseCommands,
    IRecurringExpenseCommands recurringCommands,
    IInstallmentPlanCommands planCommands) : ICategoryOrganizer
{
    public async Task<IReadOnlyList<CategoryCluster>> ListClustersAsync(
        Guid householdId, CategoryClusterFilter filter, CancellationToken ct = default)
    {
        var groups = (await querySession.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct))
            .Where(g => filter.GroupId is null || g.Id == filter.GroupId)
            .ToDictionary(g => g.Id);
        var groupIds = groups.Keys.ToList();
        if (groupIds.Count == 0) return [];

        // Stems are computed in memory: a household's whole history is a few thousand rows at most.
        var expenses = await querySession.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && !e.IsVoided && e.ExpenseGroupId.IsOneOf(groupIds))
            .OrderByDescending(e => e.Date).ThenByDescending(e => e.RecordedAt)
            .ToListAsync(ct);
        var templates = await RunningTemplatesAsync(householdId, groupIds, ct);
        var text = DescriptionKey.For(filter.Text);

        return expenses
            .GroupBy(e => DescriptionStem.For(e.Description))
            .Where(g => g.Any(e => InScope(e.CategoryId, filter)))
            .Where(g => text.Length == 0 || g.Any(e => DescriptionKey.For(e.Description).Contains(text, StringComparison.Ordinal)))
            .Select(g => new CategoryCluster(
                g.Key,
                Label(g),
                g.Count(),
                g.Sum(e => e.TotalCents),
                g.Min(e => e.Date),
                g.Max(e => e.Date),
                g.GroupBy(e => e.CategoryId)
                    .Select(c => new CategoryShare(c.Key, c.Count()))
                    .OrderByDescending(c => c.Count).ToList(),
                g.Select(e => new ClusterExpense(
                    e.Id, e.Description, e.Date, e.TotalCents, GroupIcons.Display(groups[e.ExpenseGroupId].Icon), e.CategoryId))
                    .ToList(),
                templates.TryGetValue(g.Key, out var t) ? t : []))
            .OrderByDescending(c => c.Count).ThenByDescending(c => c.LastDate)
            .ToList();
    }

    public async Task<CategoryMoveResult> MoveAsync(
        Guid householdId, IReadOnlyList<Guid> expenseIds, IReadOnlyList<TemplateRef> templates, Guid categoryId,
        CancellationToken ct = default)
    {
        var batchId = Guid.CreateVersion7();
        var moved = await expenseCommands.CategorizeAsync(householdId, expenseIds, categoryId, batchId, ct);

        var priors = new List<TemplatePrior>();
        foreach (var template in templates.Distinct())
        {
            var current = await CurrentCategoryAsync(householdId, template, ct);
            if (current == categoryId) continue;
            await CategorizeTemplateAsync(householdId, template, categoryId, ct);
            priors.Add(new TemplatePrior(template.Kind, template.Id, current));
        }
        return new CategoryMoveResult(batchId, moved, priors);
    }

    public async Task<int> UndoAsync(
        Guid householdId, Guid batchId, Guid movedTo, IReadOnlyList<TemplatePrior> templates,
        CancellationToken ct = default)
    {
        var restored = await expenseCommands.UndoCategorizeBatchAsync(householdId, batchId, ct);
        foreach (var prior in templates)
        {
            var template = new TemplateRef(prior.Kind, prior.Id);
            // A template changed again since the move belongs to whoever changed it.
            if (await CurrentCategoryAsync(householdId, template, ct) != movedTo) continue;
            await CategorizeTemplateAsync(householdId, template, prior.CategoryId, ct);
        }
        return restored;
    }

    private static bool InScope(Guid? categoryId, CategoryClusterFilter filter) => filter.Scope switch
    {
        ClusterScope.Uncategorized => categoryId is null,
        ClusterScope.Category => categoryId == filter.CategoryId,
        _ => true
    };

    // The spelling used most, the most recent one on a tie (expenses arrive newest first).
    private static string Label(IEnumerable<ExpenseReadModel> expenses) =>
        expenses.Select((e, i) => (e.Description, i))
            .GroupBy(x => x.Description)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Min(x => x.i))
            .First().Key;

    private async Task<Dictionary<string, List<ClusterTemplate>>> RunningTemplatesAsync(
        Guid householdId, List<Guid> groupIds, CancellationToken ct)
    {
        var recurring = await querySession.Query<RecurringExpenseDocument>()
            .Where(r => r.HouseholdId == householdId && r.Status != RecurringExpenseStatus.Ended
                && r.ExpenseGroupId.IsOneOf(groupIds))
            .ToListAsync(ct);
        var plans = await querySession.Query<InstallmentPlanDocument>()
            .Where(p => p.HouseholdId == householdId && p.Status == InstallmentPlanStatus.Active
                && p.ExpenseGroupId.IsOneOf(groupIds))
            .ToListAsync(ct);
        return recurring.Select(r => new ClusterTemplate(TemplateKind.Recurring, r.Id, r.Description, r.CategoryId))
            .Concat(plans.Select(p => new ClusterTemplate(TemplateKind.Installments, p.Id, p.Description, p.CategoryId)))
            .GroupBy(t => DescriptionStem.For(t.Description))
            .ToDictionary(g => g.Key, g => g.ToList());
    }

    private async Task<Guid?> CurrentCategoryAsync(Guid householdId, TemplateRef template, CancellationToken ct) =>
        template.Kind switch
        {
            TemplateKind.Recurring => (await querySession.LoadAsync<RecurringExpenseDocument>(template.Id, ct)) is { } r
                && r.HouseholdId == householdId ? r.CategoryId : null,
            _ => (await querySession.LoadAsync<InstallmentPlanDocument>(template.Id, ct)) is { } p
                && p.HouseholdId == householdId ? p.CategoryId : null
        };

    private Task CategorizeTemplateAsync(Guid householdId, TemplateRef template, Guid? categoryId, CancellationToken ct) =>
        template.Kind == TemplateKind.Recurring
            ? recurringCommands.CategorizeAsync(householdId, template.Id, categoryId, ct)
            : planCommands.CategorizeAsync(householdId, template.Id, categoryId, ct);
}
