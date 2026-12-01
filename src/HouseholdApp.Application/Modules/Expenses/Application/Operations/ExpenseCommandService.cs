using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.CompiledQueries;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Shared.Identity;
using Marten;
using Marten.Patching;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

public sealed class ExpenseCommandService(
    IDocumentSession session,
    ICurrentUser currentUser,
    TimeProvider time) : IExpenseCommands
{
    public async Task<Guid> RecordExpenseAsync(
        Guid householdId, Guid expenseGroupId, string description, DateTimeOffset date,
        IReadOnlyList<FundingSourceDto> fundingSources, IReadOnlyList<AllocationDto> allocations,
        Guid? categoryId = null, CancellationToken ct = default)
    {
        await EnsureActiveOwnedGroupAsync(householdId, expenseGroupId, ct);
        await EnsureUsableCategoryAsync(session, householdId, categoryId, keep: null, ct);
        var expense = Expense.Record(
            householdId, expenseGroupId, description, date,
            ToDomain(fundingSources), ToDomain(allocations),
            time.GetUtcNow(), currentUser.Id, categoryId: categoryId);

        session.Events.Append(expense.Id, expense.DomainEvents.ToArray());
        await session.SaveChangesAsync(ct);
        return expense.Id;
    }

    public async Task VoidExpenseAsync(Guid householdId, Guid expenseId, string? reason, CancellationToken ct = default)
    {
        var expense = await session.Events.AggregateStreamAsync<Expense>(expenseId, token: ct);
        if (expense is null || expense.HouseholdId != householdId)
            throw new DomainRuleException("Errors.Expense.NotFound", "Expense not found.");
        await EnsureGroupNotDeletedAsync(expense.ExpenseGroupId, ct);
        expense.Void(reason, time.GetUtcNow(), currentUser.Id);
        session.Events.Append(expenseId, expense.DomainEvents.ToArray());
        await session.SaveChangesAsync(ct);
    }

    public async Task<Guid> EditExpenseAsync(
        Guid householdId, Guid expenseId, string description, DateTimeOffset date,
        IReadOnlyList<FundingSourceDto> fundingSources, IReadOnlyList<AllocationDto> allocations,
        Guid? categoryId = null, CancellationToken ct = default)
    {
        var old = await session.Events.AggregateStreamAsync<Expense>(expenseId, token: ct);
        if (old is null || old.HouseholdId != householdId)
            throw new DomainRuleException("Errors.Expense.NotFound", "Expense not found.");
        await EnsureGroupNotDeletedAsync(old.ExpenseGroupId, ct);
        await EnsureUsableCategoryAsync(session, householdId, categoryId, keep: old.CategoryId, ct);

        var replacementId = Guid.CreateVersion7();
        old.Void("Edited", time.GetUtcNow(), currentUser.Id, correctedByExpenseId: replacementId);
        var replacement = Expense.Record(
            old.HouseholdId, old.ExpenseGroupId, description, date,
            ToDomain(fundingSources), ToDomain(allocations),
            time.GetUtcNow(), currentUser.Id, id: replacementId, correctedFromExpenseId: expenseId,
            recurringExpenseId: old.RecurringExpenseId, installment: old.Installment, categoryId: categoryId);

        session.Events.Append(expenseId, old.DomainEvents.ToArray());
        session.Events.Append(replacement.Id, replacement.DomainEvents.ToArray());
        await session.SaveChangesAsync(ct);

        return replacement.Id;
    }

    public Task<int> CategorizeAsync(
        Guid householdId, IReadOnlyList<Guid> expenseIds, Guid? categoryId, Guid? batchId = null,
        CancellationToken ct = default) =>
        CategorizeManyAsync(householdId, expenseIds.Distinct().ToDictionary(id => id, _ => categoryId), batchId, ct);

    // Decided from ExpenseReadModel, which inline projections keep current, so a bulk change of any size is a few
    // queries and one save.
    public async Task<int> CategorizeManyAsync(
        Guid householdId, IReadOnlyDictionary<Guid, Guid?> categoryByExpense, Guid? batchId = null,
        CancellationToken ct = default)
    {
        if (categoryByExpense.Count == 0) return 0;
        foreach (var categoryId in categoryByExpense.Values.Distinct())
            await EnsureUsableCategoryAsync(session, householdId, categoryId, keep: null, ct);

        var ids = categoryByExpense.Keys.ToList();
        var expenses = await session.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && e.Id.IsOneOf(ids))
            .ToListAsync(ct);
        if (expenses.Count != ids.Count)
            throw new DomainRuleException("Errors.Expense.NotFound", "Expense not found.");
        await EnsureNoDeletedGroupAsync(expenses, ct);

        var now = time.GetUtcNow();
        var changed = 0;
        foreach (var e in expenses)
        {
            var categorized = Expense.Categorize(
                e.Id, householdId, e.CategoryId, e.IsVoided, categoryByExpense[e.Id], now, currentUser.Id, batchId);
            if (categorized is null) continue;
            session.Events.Append(e.Id, categorized);
            changed++;
        }
        if (changed > 0) await session.SaveChangesAsync(ct);
        return changed;
    }

    // The previous category may have been archived since; going back to it is still allowed.
    public async Task<int> UndoCategorizeBatchAsync(Guid householdId, Guid batchId, CancellationToken ct = default)
    {
        var expenses = await session.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && e.CategoryBatchId == batchId && !e.IsVoided)
            .ToListAsync(ct);
        var deletedGroups = await DeletedGroupsAsync(expenses, ct);

        var now = time.GetUtcNow();
        var changed = 0;
        foreach (var e in expenses.Where(e => !deletedGroups.Contains(e.ExpenseGroupId)))
        {
            var categorized = Expense.Categorize(
                e.Id, householdId, e.CategoryId, e.IsVoided, e.PreviousCategoryId, now, currentUser.Id);
            if (categorized is null) continue;
            session.Events.Append(e.Id, categorized);
            changed++;
        }
        if (changed > 0) await session.SaveChangesAsync(ct);
        return changed;
    }

    public async Task<int> RenameAsync(
        Guid householdId, IReadOnlyList<Guid> expenseIds, string description, Guid? batchId = null,
        CancellationToken ct = default)
    {
        var ids = expenseIds.Distinct().ToList();
        if (ids.Count == 0) return 0;
        var expenses = await session.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && e.Id.IsOneOf(ids))
            .ToListAsync(ct);
        if (expenses.Count != ids.Count)
            throw new DomainRuleException("Errors.Expense.NotFound", "Expense not found.");
        await EnsureNoDeletedGroupAsync(expenses, ct);

        var now = time.GetUtcNow();
        var changed = 0;
        foreach (var e in expenses)
        {
            var renamed = Expense.Rename(e.Id, householdId, e.Description, e.IsVoided, description, now, currentUser.Id, batchId);
            if (renamed is null) continue;
            session.Events.Append(e.Id, renamed);
            changed++;
        }
        if (changed > 0) await session.SaveChangesAsync(ct);
        return changed;
    }

    public async Task<int> UndoRenameBatchAsync(Guid householdId, Guid batchId, CancellationToken ct = default)
    {
        var expenses = await session.Query<ExpenseReadModel>()
            .Where(e => e.HouseholdId == householdId && e.RenameBatchId == batchId && !e.IsVoided)
            .ToListAsync(ct);
        var deletedGroups = await DeletedGroupsAsync(expenses, ct);

        var now = time.GetUtcNow();
        var changed = 0;
        foreach (var e in expenses.Where(e => e.PreviousDescription is not null && !deletedGroups.Contains(e.ExpenseGroupId)))
        {
            var renamed = Expense.Rename(e.Id, householdId, e.Description, e.IsVoided, e.PreviousDescription!, now, currentUser.Id);
            if (renamed is null) continue;
            session.Events.Append(e.Id, renamed);
            changed++;
        }
        if (changed > 0) await session.SaveChangesAsync(ct);
        return changed;
    }

    public async Task<Guid> RecordGroupSettlementAsync(
        Guid householdId, Guid groupId, Guid payerId, Guid recipientId, long cents, DateTimeOffset date,
        CancellationToken ct = default)
    {
        var group = await LoadOwnedGroupAsync(householdId, groupId, ct);
        if (group.DeletedAt is not null) throw new DomainRuleException("Expenses.Group.Gone", "Expense group is deleted.");

        var settlementId = Guid.CreateVersion7();
        session.Events.Append(settlementId, new SettlementRecorded(
            Guid.CreateVersion7(), time.GetUtcNow(), settlementId,
            householdId, payerId, recipientId, cents, date, currentUser.Id, ExpenseGroupId: groupId));
        await session.SaveChangesAsync(ct);
        return settlementId;
    }

    public async Task<Guid> RecordHouseholdSettlementAsync(
        Guid householdId, Guid payerId, Guid recipientId, long cents, DateTimeOffset date,
        CancellationToken ct = default)
    {
        var ledger = await session.LoadAsync<HouseholdLedger>(householdId, ct) ?? new HouseholdLedger { Id = householdId };
        var activeGroups = (await session.QueryAsync(new ExpenseGroupsForHousehold { HouseholdId = householdId }, ct))
            .Select(g => g.Id).ToHashSet();
        var split = SettlementSplitter.Split(ledger.DebtsBetween(payerId, recipientId, activeGroups), cents);
        if (split.Error is { } error) throw new SettlementSplitException(error);

        var householdSettlementId = Guid.CreateVersion7();
        var now = time.GetUtcNow();
        var groupIds = split.Legs.Select(l => l.GroupId).ToList();
        for (var i = 0; i < split.Legs.Count; i++)
        {
            var leg = split.Legs[i];
            var isLead = i == 0;
            var settlementId = isLead ? householdSettlementId : Guid.CreateVersion7();
            var (legPayer, legRecipient) = leg.IsOffset ? (recipientId, payerId) : (payerId, recipientId);
            session.Events.Append(settlementId, new SettlementRecorded(
                Guid.CreateVersion7(), now, settlementId, householdId, legPayer, legRecipient, leg.Cents, date,
                currentUser.Id,
                ExpenseGroupId: leg.GroupId,
                HouseholdSettlementId: householdSettlementId,
                IsOffset: leg.IsOffset,
                HouseholdSettlementCents: isLead ? cents : null,
                HouseholdSettlementGroupIds: isLead ? groupIds : null));
        }

        await session.SaveChangesAsync(ct);
        return householdSettlementId;
    }

    public async Task<Guid> CreateExpenseGroupAsync(
        Guid householdId, string name, string? description, string? icon = null, CancellationToken ct = default)
    {
        var group = ExpenseGroup.Create(householdId, name, description, [], time.GetUtcNow());
        var doc = new ExpenseGroupDocument
        {
            Id = group.Id, HouseholdId = group.HouseholdId, Name = group.Name, Description = group.Description,
            Icon = icon is null ? GroupIcons.Default : GroupIcons.Normalize(icon)
        };
        session.Store(doc);
        await session.SaveChangesAsync(ct);
        return group.Id;
    }

    public async Task UpdateExpenseGroupAsync(
        Guid householdId, Guid groupId, string name, string? description, string icon, CancellationToken ct = default)
    {
        var newName = ExpenseGroup.NormalizeName(name);
        var newDescription = ExpenseGroup.NormalizeDescription(description);
        var newIcon = GroupIcons.Normalize(icon);

        var group = await LoadOwnedGroupAsync(householdId, groupId, ct);
        if (group.DeletedAt is not null)
            throw new DomainRuleException("Expenses.Group.Gone", "Expense group is deleted.");

        var oldName = group.Name.Trim();
        var oldDescription = ExpenseGroup.NormalizeDescription(group.Description);
        var oldIcon = GroupIcons.Display(group.Icon);
        if (newName == oldName && newDescription == oldDescription && newIcon == oldIcon) return;

        var updated = new ExpenseGroupUpdated(
            Guid.CreateVersion7(), time.GetUtcNow(), groupId, householdId,
            oldName, newName, oldDescription, newDescription, oldIcon, newIcon, currentUser.Id);
        // Patching only the edited fields leaves a concurrent delete's DeletedAt intact.
        session.Patch<ExpenseGroupDocument>(groupId)
            .Set(x => x.Name, newName)
            .Set(x => x.Description, newDescription)
            .Set(x => x.Icon, newIcon);
        session.Events.Append(groupId, updated);
        await session.SaveChangesAsync(ct);
    }

    public async Task DeleteExpenseGroupAsync(Guid householdId, Guid groupId, CancellationToken ct = default)
    {
        var group = await LoadOwnedGroupAsync(householdId, groupId, ct);
        if (group.DeletedAt is not null) return;

        var now = time.GetUtcNow();
        group.DeletedAt = now;
        session.Store(group);
        session.Events.Append(groupId, new ExpenseGroupDeleted(
            Guid.CreateVersion7(), now, groupId, householdId, group.Name, currentUser.Id));
        await session.SaveChangesAsync(ct);
    }

    public async Task RestoreExpenseGroupAsync(Guid householdId, Guid groupId, CancellationToken ct = default)
    {
        var group = await LoadOwnedGroupAsync(householdId, groupId, ct);
        if (group.DeletedAt is null) return;

        group.DeletedAt = null;
        session.Store(group);
        session.Events.Append(groupId, new ExpenseGroupRestored(
            Guid.CreateVersion7(), time.GetUtcNow(), groupId, householdId, group.Name, currentUser.Id));
        await session.SaveChangesAsync(ct);
    }

    private async Task<ExpenseGroupDocument> LoadOwnedGroupAsync(Guid householdId, Guid groupId, CancellationToken ct)
    {
        var group = await session.LoadAsync<ExpenseGroupDocument>(groupId, ct);
        return group is not null && group.HouseholdId == householdId
            ? group
            : throw new DomainRuleException("Errors.Group.NotFound", "Expense group not found.");
    }

    private async Task EnsureActiveOwnedGroupAsync(Guid householdId, Guid groupId, CancellationToken ct)
    {
        var group = await LoadOwnedGroupAsync(householdId, groupId, ct);
        if (group.DeletedAt is not null)
            throw new DomainRuleException("Expenses.Group.Gone", "Expense group is deleted.");
    }

    // A deleted group is read-only; a missing document passes because the expense's group was validated when it was recorded.
    private async Task EnsureGroupNotDeletedAsync(Guid groupId, CancellationToken ct)
    {
        var group = await session.LoadAsync<ExpenseGroupDocument>(groupId, ct);
        if (group?.DeletedAt is not null)
            throw new DomainRuleException("Expenses.Group.Gone", "Expense group is deleted.");
    }

    /// <summary>
    /// A category set on an expense or template must belong to the household and be active; <paramref name="keep"/>
    /// (the current one) stays allowed even when archived since then.
    /// </summary>
    internal static async Task EnsureUsableCategoryAsync(
        IQuerySession session, Guid householdId, Guid? categoryId, Guid? keep, CancellationToken ct)
    {
        if (categoryId is not { } id) return;
        var category = await session.LoadAsync<ExpenseCategoryDocument>(id, ct);
        if (category is null || category.HouseholdId != householdId)
            throw new DomainRuleException("Errors.Category.NotFound", "Category not found.");
        if (category.ArchivedAt is not null && id != keep)
            throw new DomainRuleException("Errors.Category.Archived", "This category is archived.");
    }

    private async Task<HashSet<Guid>> DeletedGroupsAsync(IReadOnlyList<ExpenseReadModel> expenses, CancellationToken ct)
    {
        if (expenses.Count == 0) return [];
        var groupIds = expenses.Select(e => e.ExpenseGroupId).Distinct().ToList();
        return (await session.Query<ExpenseGroupDocument>()
            .Where(g => g.Id.IsOneOf(groupIds) && g.DeletedAt != null)
            .Select(g => g.Id)
            .ToListAsync(ct)).ToHashSet();
    }

    private async Task EnsureNoDeletedGroupAsync(IReadOnlyList<ExpenseReadModel> expenses, CancellationToken ct)
    {
        if ((await DeletedGroupsAsync(expenses, ct)).Count > 0)
            throw new DomainRuleException("Expenses.Group.Gone", "Expense group is deleted.");
    }

    private static List<FundingSource> ToDomain(IReadOnlyList<FundingSourceDto> dtos) =>
        dtos.Select(f => new FundingSource(f.UserId, f.Cents)).ToList();

    private static List<Allocation> ToDomain(IReadOnlyList<AllocationDto> dtos) =>
        dtos.Select(a => new Allocation(a.UserId, a.Cents)).ToList();
}
