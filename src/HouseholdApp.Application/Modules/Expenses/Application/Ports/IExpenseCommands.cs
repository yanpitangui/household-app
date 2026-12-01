using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public sealed record FundingSourceDto(Guid UserId, long Cents);
public sealed record AllocationDto(Guid UserId, long Cents);

public interface IExpenseCommands
{
    Task<Guid> RecordExpenseAsync(
        Guid householdId, Guid expenseGroupId, string description, DateTimeOffset date,
        IReadOnlyList<FundingSourceDto> fundingSources, IReadOnlyList<AllocationDto> allocations,
        Guid? categoryId = null, CancellationToken ct = default);

    Task VoidExpenseAsync(Guid householdId, Guid expenseId, string? reason, CancellationToken ct = default);

    Task<Guid> EditExpenseAsync(
        Guid householdId, Guid expenseId, string description, DateTimeOffset date,
        IReadOnlyList<FundingSourceDto> fundingSources, IReadOnlyList<AllocationDto> allocations,
        Guid? categoryId = null, CancellationToken ct = default);

    /// <summary>
    /// Sets the category of each expense (null: uncategorized) without touching money; expenses already in it are
    /// left alone. Returns how many changed. <paramref name="batchId"/> groups a bulk change so it can be undone.
    /// </summary>
    Task<int> CategorizeAsync(
        Guid householdId, IReadOnlyList<Guid> expenseIds, Guid? categoryId, Guid? batchId = null,
        CancellationToken ct = default);

    /// <summary>Like <see cref="CategorizeAsync"/> with a category per expense, saved together.</summary>
    Task<int> CategorizeManyAsync(
        Guid householdId, IReadOnlyDictionary<Guid, Guid?> categoryByExpense, Guid? batchId = null,
        CancellationToken ct = default);

    /// <summary>
    /// Puts every expense whose latest categorization is still <paramref name="batchId"/>'s back in the category it
    /// had before. Expenses changed since, voided or in a deleted group are left alone. Returns how many changed.
    /// </summary>
    Task<int> UndoCategorizeBatchAsync(Guid householdId, Guid batchId, CancellationToken ct = default);

    /// <summary>
    /// Renames each expense to <paramref name="description"/> without touching money or ids; expenses already
    /// named so are left alone. Returns how many changed. <paramref name="batchId"/> groups it for undo.
    /// </summary>
    Task<int> RenameAsync(
        Guid householdId, IReadOnlyList<Guid> expenseIds, string description, Guid? batchId = null,
        CancellationToken ct = default);

    /// <summary>Gives every expense whose latest rename is still <paramref name="batchId"/>'s its previous description back.</summary>
    Task<int> UndoRenameBatchAsync(Guid householdId, Guid batchId, CancellationToken ct = default);

    Task<Guid> RecordGroupSettlementAsync(
        Guid householdId, Guid groupId, Guid payerId, Guid recipientId, long cents, DateTimeOffset date,
        CancellationToken ct = default);

    /// <summary>
    /// Splits the payment across the pair's groups (see SettlementSplitter) and returns the household settlement
    /// id. Throws <see cref="SettlementSplitException"/> when the amount cannot be split.
    /// </summary>
    Task<Guid> RecordHouseholdSettlementAsync(
        Guid householdId, Guid payerId, Guid recipientId, long cents, DateTimeOffset date,
        CancellationToken ct = default);

    Task<Guid> CreateExpenseGroupAsync(
        Guid householdId, string name, string? description, string? icon = null,
        CancellationToken ct = default);

    Task UpdateExpenseGroupAsync(
        Guid householdId, Guid groupId, string name, string? description, string icon,
        CancellationToken ct = default);

    Task DeleteExpenseGroupAsync(Guid householdId, Guid groupId, CancellationToken ct = default);

    Task RestoreExpenseGroupAsync(Guid householdId, Guid groupId, CancellationToken ct = default);
}
