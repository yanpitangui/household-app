using HouseholdApp.Application.Modules.Expenses.Application.Import;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

/// <summary>One Splitwise category of the file, how many matched rows carry it and where it goes by default.</summary>
public sealed record FillCategoryRow(string SplitwiseCategory, int Count, CategoryTarget Default);

public sealed record CategoryFillPreview(
    CategoryFillPlan? Plan, IReadOnlyList<FillCategoryRow> Categories, IReadOnlyList<ImportError> Errors);

public sealed record CategoryFillResult(Guid BatchId, int Categorized, int CategoriesCreated);

/// <summary>
/// Fills in the categories of expenses an earlier Splitwise import created, from the same CSV, without importing
/// again: only uncategorized expenses get a category, and money never changes.
/// </summary>
public interface ICategoryFill
{
    Task<CategoryFillPreview> PreviewAsync(Guid householdId, Guid groupId, string csv, CancellationToken ct = default);

    /// <summary>
    /// Recomputes the matches from the file and applies <paramref name="mapping"/> (Splitwise category → target;
    /// missing ones stay uncategorized) as one batch.
    /// </summary>
    Task<CategoryFillResult> ApplyAsync(
        Guid householdId, Guid groupId, string csv, IReadOnlyDictionary<string, CategoryTarget> mapping,
        CancellationToken ct = default);

    /// <summary>Clears the category of every expense whose latest categorization is still this batch's.</summary>
    Task<int> UndoAsync(Guid householdId, Guid batchId, CancellationToken ct = default);
}
