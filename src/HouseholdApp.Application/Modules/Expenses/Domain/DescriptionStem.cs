namespace HouseholdApp.Application.Modules.Expenses.Domain;

/// <summary>
/// The looser form two descriptions are grouped by: the <see cref="DescriptionKey"/> with dates, numbers, month names
/// (full or abbreviated) and installment words dropped and spaces removed, so "EDP Abril 24", "Edp fevereiro" and "edp" share "edp", and
/// "Pet Love" and "Petlove" share "petlove".
/// </summary>
public static class DescriptionStem
{
    private static readonly HashSet<string> Dropped =
    [
        "janeiro", "fevereiro", "marco", "abril", "maio", "junho",
        "julho", "agosto", "setembro", "outubro", "novembro", "dezembro",
        "january", "february", "march", "april", "may", "june",
        "july", "august", "september", "october", "november", "december",
        "jan", "fev", "mar", "abr", "mai", "jun", "jul", "ago", "set", "out", "nov", "dez",
        "feb", "apr", "aug", "sep", "sept", "oct", "dec",
        "parcela", "parcelas", "installment", "installments"
    ];

    public static string For(string? description)
    {
        var key = DescriptionKey.For(description);
        if (key.Length == 0) return "";
        var kept = key.Split(' ').Where(t => !IsNoise(t));
        var stem = string.Concat(kept);
        return stem.Length > 0 ? stem : key.Replace(" ", "");
    }

    // Digits with an optional ordinal mark ("2ª", "3º") are dates, years, counts or installment numbers.
    private static bool IsNoise(string token) =>
        Dropped.Contains(token) || token.TrimEnd('ª', 'º').All(char.IsAsciiDigit);
}
