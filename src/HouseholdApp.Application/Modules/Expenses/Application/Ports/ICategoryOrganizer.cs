using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public enum ClusterScope { Uncategorized, Category, All }

/// <summary>
/// Which clusters to show: those with at least one expense in <see cref="Scope"/> (with <see cref="ClusterScope.Category"/>,
/// in <see cref="CategoryId"/>) and, with <see cref="Text"/>, at least one description containing it.
/// <see cref="GroupId"/> narrows every cluster to that group's expenses and templates.
/// </summary>
public sealed record CategoryClusterFilter(
    ClusterScope Scope = ClusterScope.Uncategorized, Guid? CategoryId = null, Guid? GroupId = null, string? Text = null);

/// <summary>
/// Non-voided expenses of non-deleted groups whose descriptions share a <see cref="DescriptionStem"/>, with the
/// recurring templates and installment plans still running under the same stem. Label is the most used spelling.
/// </summary>
public sealed record CategoryCluster(
    string Stem, string Label, int Count, long TotalCents, DateTimeOffset FirstDate, DateTimeOffset LastDate,
    IReadOnlyList<CategoryShare> Categories, IReadOnlyList<ClusterExpense> Expenses, IReadOnlyList<ClusterTemplate> Templates);

/// <summary>How many of a cluster's expenses are in a category (null: uncategorized), most first.</summary>
public sealed record CategoryShare(Guid? CategoryId, int Count);

public sealed record ClusterExpense(
    Guid Id, string Description, DateTimeOffset Date, long TotalCents, string GroupIcon, Guid? CategoryId);

public enum TemplateKind { Recurring, Installments }

public sealed record ClusterTemplate(TemplateKind Kind, Guid Id, string Description, Guid? CategoryId);

public sealed record TemplateRef(TemplateKind Kind, Guid Id);

/// <summary>A template a move changed and the category it had before, for undoing the move.</summary>
public sealed record TemplatePrior(TemplateKind Kind, Guid Id, Guid? CategoryId);

public sealed record CategoryMoveResult(Guid BatchId, int Moved, IReadOnlyList<TemplatePrior> Templates);

/// <summary>Recategorizes expenses with similar descriptions together, past ones and the templates that make new ones.</summary>
public interface ICategoryOrganizer
{
    Task<IReadOnlyList<CategoryCluster>> ListClustersAsync(
        Guid householdId, CategoryClusterFilter filter, CancellationToken ct = default);

    /// <summary>Moves the expenses (as one undoable batch) and the templates to <paramref name="categoryId"/>.</summary>
    Task<CategoryMoveResult> MoveAsync(
        Guid householdId, IReadOnlyList<Guid> expenseIds, IReadOnlyList<TemplateRef> templates, Guid categoryId,
        CancellationToken ct = default);

    /// <summary>
    /// Puts the batch's expenses back where they were, and each template in <paramref name="templates"/> that is
    /// still in <paramref name="movedTo"/> back to its prior category. Returns how many expenses changed.
    /// </summary>
    Task<int> UndoAsync(
        Guid householdId, Guid batchId, Guid movedTo, IReadOnlyList<TemplatePrior> templates,
        CancellationToken ct = default);
}
