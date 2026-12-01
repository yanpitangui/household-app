using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Shared.Domain;
using Marten;

namespace HouseholdApp.Application.Modules.Expenses.Application.Operations;

public sealed class ExpenseCategoryService(IDocumentSession session, TimeProvider time) : IExpenseCategories
{
    public async Task<IReadOnlyList<ExpenseCategoryDto>> ListAsync(
        Guid householdId, bool includeArchived = false, CancellationToken ct = default)
    {
        var docs = await LoadAllAsync(householdId, ct);
        if (docs.Count == 0)
        {
            await SeedDefaultsAsync(householdId, ct);
            docs = await LoadAllAsync(householdId, ct);
        }
        return docs.Where(d => includeArchived || d.ArchivedAt is null).Select(ToDto).ToList();
    }

    // Households that existed before categories get theirs here, on first use; seeding only an empty household keeps
    // renamed or archived defaults as they are.
    public async Task SeedDefaultsAsync(Guid householdId, CancellationToken ct = default)
    {
        var any = await session.Query<ExpenseCategoryDocument>().AnyAsync(c => c.HouseholdId == householdId, ct);
        if (any) return;
        foreach (var d in ExpenseCategory.Defaults)
            session.Store(new ExpenseCategoryDocument
            {
                Id = ExpenseCategory.DefaultId(householdId, d.Key), HouseholdId = householdId, Key = d.Key, Icon = d.Icon
            });
        await session.SaveChangesAsync(ct);
    }

    public async Task<Guid> CreateAsync(Guid householdId, string name, string icon, CancellationToken ct = default)
    {
        var normalized = ExpenseCategory.NormalizeName(name);
        var normalizedIcon = ExpenseCategory.NormalizeIcon(icon);
        await EnsureNameFreeAsync(householdId, normalized, exceptId: null, ct);

        var doc = new ExpenseCategoryDocument
        {
            Id = Guid.CreateVersion7(), HouseholdId = householdId, Name = normalized, Icon = normalizedIcon
        };
        session.Store(doc);
        await session.SaveChangesAsync(ct);
        return doc.Id;
    }

    public async Task UpdateAsync(
        Guid householdId, Guid categoryId, string? name, string icon, CancellationToken ct = default)
    {
        var doc = await LoadOwnedAsync(householdId, categoryId, ct);
        if (name is not null)
        {
            var normalized = ExpenseCategory.NormalizeName(name);
            await EnsureNameFreeAsync(householdId, normalized, exceptId: categoryId, ct);
            doc.Name = normalized;
        }
        doc.Icon = ExpenseCategory.NormalizeIcon(icon);
        session.Store(doc);
        await session.SaveChangesAsync(ct);
    }

    public async Task ArchiveAsync(Guid householdId, Guid categoryId, CancellationToken ct = default)
    {
        var doc = await LoadOwnedAsync(householdId, categoryId, ct);
        if (doc.ArchivedAt is not null) return;
        doc.ArchivedAt = time.GetUtcNow();
        session.Store(doc);
        await session.SaveChangesAsync(ct);
    }

    public async Task RestoreAsync(Guid householdId, Guid categoryId, CancellationToken ct = default)
    {
        var doc = await LoadOwnedAsync(householdId, categoryId, ct);
        if (doc.ArchivedAt is null) return;
        if (doc.Name is not null) await EnsureNameFreeAsync(householdId, doc.Name, exceptId: categoryId, ct);
        doc.ArchivedAt = null;
        session.Store(doc);
        await session.SaveChangesAsync(ct);
    }

    internal static ExpenseCategoryDto ToDto(ExpenseCategoryDocument d) =>
        new(d.Id, d.Key, d.Name, d.Icon, d.ArchivedAt is not null);

    private async Task<List<ExpenseCategoryDocument>> LoadAllAsync(Guid householdId, CancellationToken ct) =>
        (await session.Query<ExpenseCategoryDocument>().Where(c => c.HouseholdId == householdId).ToListAsync(ct))
        .ToList();

    private async Task<ExpenseCategoryDocument> LoadOwnedAsync(Guid householdId, Guid categoryId, CancellationToken ct)
    {
        var doc = await session.LoadAsync<ExpenseCategoryDocument>(categoryId, ct);
        return doc is not null && doc.HouseholdId == householdId
            ? doc
            : throw new DomainRuleException("Errors.Category.NotFound", "Category not found.");
    }

    // Compares names people typed; a default's label depends on the viewer's language, so only renamed ones count.
    private async Task EnsureNameFreeAsync(Guid householdId, string name, Guid? exceptId, CancellationToken ct)
    {
        var key = DescriptionKey.For(name);
        var taken = (await LoadAllAsync(householdId, ct))
            .Any(c => c.Id != exceptId && c.ArchivedAt is null && c.Name is not null && DescriptionKey.For(c.Name) == key);
        if (taken) throw new DomainRuleException("Errors.Category.NameTaken", "A category with this name already exists.");
    }
}
