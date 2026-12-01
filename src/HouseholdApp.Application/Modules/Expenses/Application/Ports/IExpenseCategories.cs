namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

/// <summary>
/// A household's Expense Category. Defaults carry <see cref="Key"/> and no <see cref="Name"/>: the Web layer shows
/// them in the viewer's language ("ExpenseCategory.Default.{Key}") until renamed.
/// </summary>
public sealed record ExpenseCategoryDto(Guid Id, string? Key, string? Name, string Icon, bool IsArchived);

public interface IExpenseCategories
{
    /// <summary>The household's categories, seeding the defaults first when it has none yet.</summary>
    Task<IReadOnlyList<ExpenseCategoryDto>> ListAsync(
        Guid householdId, bool includeArchived = false, CancellationToken ct = default);

    /// <summary>Writes the default categories; safe to repeat (stable ids).</summary>
    Task SeedDefaultsAsync(Guid householdId, CancellationToken ct = default);

    Task<Guid> CreateAsync(Guid householdId, string name, string icon, CancellationToken ct = default);

    /// <summary>A null <paramref name="name"/> keeps the current one, so a default keeps following the viewer's language.</summary>
    Task UpdateAsync(Guid householdId, Guid categoryId, string? name, string icon, CancellationToken ct = default);

    Task ArchiveAsync(Guid householdId, Guid categoryId, CancellationToken ct = default);

    Task RestoreAsync(Guid householdId, Guid categoryId, CancellationToken ct = default);
}
