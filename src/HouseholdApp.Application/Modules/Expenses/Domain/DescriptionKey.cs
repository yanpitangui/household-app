using System.Globalization;
using System.Text;

namespace HouseholdApp.Application.Modules.Expenses.Domain;

/// <summary>
/// The form two expense descriptions are compared in: lowercase, accents and punctuation dropped, spaces collapsed,
/// so "Pão de Açúcar", "pao de acucar" and "Pão-de-Açúcar " share one key.
/// </summary>
public static class DescriptionKey
{
    public static string For(string? description)
    {
        if (string.IsNullOrWhiteSpace(description)) return "";
        var decomposed = description.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        var pendingSpace = false;
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (!char.IsLetterOrDigit(c))
            {
                pendingSpace = sb.Length > 0;
                continue;
            }
            if (pendingSpace) sb.Append(' ');
            pendingSpace = false;
            sb.Append(char.ToLowerInvariant(c));
        }
        return sb.ToString();
    }
}
