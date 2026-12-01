using System.Security.Cryptography;
using System.Text;
using HouseholdApp.Application.Shared.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Domain;

/// <summary>A seeded category: its key names the localized label ("ExpenseCategory.Default.{Key}").</summary>
public sealed record DefaultExpenseCategory(string Key, string Icon);

/// <summary>
/// What an Expense was for (groceries, restaurant), as opposed to its Expense Group, which partitions balances.
/// Every household starts with <see cref="Defaults"/>; their names come from the viewer's language until renamed.
/// </summary>
public static class ExpenseCategory
{
    public const int MaxNameLength = 40;

    public static readonly IReadOnlyList<DefaultExpenseCategory> Defaults =
    [
        new("groceries", "🛒"),
        new("restaurants", "🍽️"),
        new("transport", "🚗"),
        new("bills", "💡"),
        new("housing", "🏠"),
        new("health", "💊"),
        new("leisure", "🎉"),
        new("shopping", "🛍️"),
        new("travel", "✈️"),
        new("pets", "🐶"),
        new("education", "🎓"),
        new("gifts", "🎁"),
        new("personal_care", "💇"),
    ];

    private static readonly Guid IdNamespace = new("0b7f3c1e-5d2a-4e8b-9c61-3f4a2d7e8b90");

    /// <summary>
    /// Stable id of a household's default category (UUID version 8, SHA-256 of the household id and the key), so
    /// seeding twice, or from two requests at once, writes the same documents.
    /// </summary>
    public static Guid DefaultId(Guid householdId, string key)
    {
        var keyBytes = Encoding.UTF8.GetBytes(key);
        var input = new byte[32 + keyBytes.Length];
        IdNamespace.TryWriteBytes(input.AsSpan(0, 16), bigEndian: true, out _);
        householdId.TryWriteBytes(input.AsSpan(16, 16), bigEndian: true, out _);
        keyBytes.CopyTo(input, 32);
        var hash = SHA256.HashData(input);
        hash[6] = (byte)((hash[6] & 0x0F) | 0x80);
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true);
    }

    public static string NormalizeName(string? name)
    {
        var trimmed = name?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new DomainRuleException("Errors.Category.NameRequired", "A category needs a name.");
        if (trimmed.Length > MaxNameLength)
            throw new DomainRuleException("Errors.Category.NameTooLong",
                $"A category name can have at most {MaxNameLength} characters.", MaxNameLength);
        return trimmed;
    }

    public static string NormalizeIcon(string? icon) =>
        GroupIcons.IsValid(icon)
            ? icon!.Trim()
            : throw new DomainRuleException("Errors.Category.Icon", "The icon must be a single emoji.");
}
