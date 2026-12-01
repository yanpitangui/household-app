namespace HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;

/// <summary>
/// A household's Expense Category. Seeded defaults carry a Key and no Name, so their label follows the viewer's
/// language until someone renames them. Never deleted: past events keep pointing at the id.
/// </summary>
public sealed class ExpenseCategoryDocument
{
    public Guid Id { get; set; }
    public Guid HouseholdId { get; set; }
    public string? Key { get; set; }
    public string? Name { get; set; }
    public string Icon { get; set; } = default!;
    public DateTimeOffset? ArchivedAt { get; set; }
}
