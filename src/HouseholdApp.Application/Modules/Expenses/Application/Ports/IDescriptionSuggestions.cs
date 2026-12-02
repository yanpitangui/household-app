using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public interface IDescriptionSuggestions
{
    /// <summary>
    /// The category of the latest non-voided expense with the same description, else with the same
    /// <see cref="DescriptionStem"/>. It may since be archived: the caller applies it only while its own list of live
    /// categories holds it.
    /// </summary>
    Task<Guid?> SuggestCategoryAsync(Guid householdId, string description, CancellationToken ct = default);

    /// <summary>
    /// Descriptions the household enters by hand, one per <see cref="DescriptionStem"/>, most used and most recent
    /// first. Empty text returns the favourites; otherwise the description typed exactly comes first, then those that
    /// start with the text, then those with a later word that does. Each carries the category last used for it, which
    /// may since be archived: the caller offers it only while its own list of live categories holds it.
    /// </summary>
    Task<IReadOnlyList<DescriptionSuggestion>> SuggestAsync(
        Guid householdId, string? text, int limit, CancellationToken ct = default);
}

public sealed record DescriptionSuggestion(string Description, Guid? CategoryId);
