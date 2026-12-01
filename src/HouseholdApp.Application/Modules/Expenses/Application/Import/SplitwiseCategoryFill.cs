using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Import;

/// <summary>An expense of the imported group as the fill sees it (voided ones included, to follow corrections).</summary>
public sealed record FillCandidate(
    Guid Id, DateTimeOffset Date, DateTimeOffset RecordedAt, string Description, long TotalCents,
    bool IsVoided, Guid? CategoryId, Guid? CorrectedFromExpenseId);

/// <summary>A CSV row whose expense was found; ExpenseId is the current one (after any edits).</summary>
public sealed record FillMatch(int LineNumber, Guid ExpenseId, string SplitwiseCategory);

public sealed record FillUnmatched(int LineNumber, DateOnly Date, string Description, long CostCents);

public sealed record CategoryFillPlan(
    IReadOnlyList<FillMatch> Matched,
    IReadOnlyList<FillUnmatched> Unmatched,
    int AlreadyCategorized,
    int Voided)
{
    /// <summary>Splitwise categories among the matched rows, most used first.</summary>
    public IReadOnlyList<(string Category, int Count)> Categories =>
        Matched.GroupBy(m => m.SplitwiseCategory)
            .Select(g => (g.Key, g.Count()))
            .OrderByDescending(c => c.Item2).ThenBy(c => c.Key, StringComparer.CurrentCulture)
            .ToList();
}

/// <summary>
/// Finds the expenses an earlier Splitwise import created, so their categories can be filled in without importing
/// again. The import stamped each expense's RecordedAt as the row date at 12:00 UTC plus the CSV line number in
/// milliseconds (see ExpenseImportService); that line, checked against date, description and cost, points at exactly
/// one row.
/// </summary>
public static class SplitwiseCategoryFillPlanner
{
    public static CategoryFillPlan Build(ParsedSplitwiseFile file, IReadOnlyList<FillCandidate> groupExpenses)
    {
        var byLine = new Dictionary<int, FillCandidate>();
        foreach (var e in groupExpenses)
            if (ImportLine(e) is { } line) byLine.TryAdd(line, e);
        var correctedBy = groupExpenses
            .Where(e => e.CorrectedFromExpenseId is not null)
            .GroupBy(e => e.CorrectedFromExpenseId!.Value)
            .ToDictionary(g => g.Key, g => g.First());

        var matched = new List<FillMatch>();
        var unmatched = new List<FillUnmatched>();
        var alreadyCategorized = 0;
        var voided = 0;

        foreach (var row in file.Rows.Where(r => r.Kind == SplitwiseRowKind.Expense))
        {
            if (!byLine.TryGetValue(row.LineNumber, out var original)
                || DateOnly.FromDateTime(original.Date.UtcDateTime) != row.Date
                || original.Description.Trim() != row.Description
                || original.TotalCents != row.CostCents)
            {
                unmatched.Add(new FillUnmatched(row.LineNumber, row.Date, row.Description, row.CostCents));
                continue;
            }

            var current = Follow(original, correctedBy);
            if (current.IsVoided) voided++;
            else if (current.CategoryId is not null) alreadyCategorized++;
            else matched.Add(new FillMatch(row.LineNumber, current.Id, row.Category));
        }

        return new CategoryFillPlan(matched, unmatched, alreadyCategorized, voided);
    }

    /// <summary>The CSV line an imported expense came from, or null for expenses recorded any other way.</summary>
    public static int? ImportLine(FillCandidate e)
    {
        var noon = new DateTimeOffset(DateOnly.FromDateTime(e.Date.UtcDateTime), new TimeOnly(12, 0), TimeSpan.Zero);
        var offset = e.RecordedAt.ToUniversalTime() - noon;
        if (offset <= TimeSpan.Zero || offset >= TimeSpan.FromSeconds(1)) return null;
        var ms = offset.TotalMilliseconds;
        return ms == Math.Floor(ms) ? (int)ms : null;
    }

    // An edited expense lives on in its replacement; the chain ends at the latest version.
    private static FillCandidate Follow(FillCandidate e, Dictionary<Guid, FillCandidate> correctedBy)
    {
        var seen = new HashSet<Guid>();
        while (e.IsVoided && correctedBy.TryGetValue(e.Id, out var next) && seen.Add(e.Id)) e = next;
        return e;
    }
}

/// <summary>What a Splitwise category maps to by default in the fill and import previews.</summary>
public abstract record CategoryTarget
{
    public sealed record Existing(Guid CategoryId) : CategoryTarget;
    public sealed record Create(string Name) : CategoryTarget;
    public sealed record None : CategoryTarget;
}

public static class SplitwiseCategoryDefaults
{
    // Splitwise's catch-alls carry no meaning, so they stay uncategorized.
    private static readonly HashSet<string> CatchAll = ["general", "geral", "other", "outros", "outro", "sem categoria", "uncategorized"];

    // Keys compared with DescriptionKey; Splitwise names in English and Portuguese, best effort.
    private static readonly Dictionary<string, string> ByName = new()
    {
        ["groceries"] = "groceries", ["supermercado"] = "groceries", ["mercado"] = "groceries", ["compras de supermercado"] = "groceries",
        ["dining out"] = "restaurants", ["jantar fora"] = "restaurants", ["comer fora"] = "restaurants", ["restaurantes"] = "restaurants",
        ["restaurante"] = "restaurants", ["liquor"] = "restaurants", ["bebidas"] = "restaurants", ["bebidas alcoolicas"] = "restaurants",
        ["food and drink"] = "restaurants", ["comida e bebida"] = "restaurants",
        ["car"] = "transport", ["carro"] = "transport", ["gas fuel"] = "transport", ["gasolina"] = "transport",
        ["combustivel"] = "transport", ["gasolina combustivel"] = "transport", ["parking"] = "transport", ["estacionamento"] = "transport",
        ["taxi"] = "transport", ["bus train"] = "transport", ["onibus trem"] = "transport", ["bicycle"] = "transport",
        ["bicicleta"] = "transport", ["transportation"] = "transport", ["transporte"] = "transport",
        ["hotel"] = "travel", ["plane"] = "travel", ["aviao"] = "travel", ["viagem"] = "travel",
        ["electricity"] = "bills", ["eletricidade"] = "bills", ["energia"] = "bills", ["water"] = "bills", ["agua"] = "bills",
        ["heat gas"] = "bills", ["gas"] = "bills", ["tv phone internet"] = "bills", ["tv telefone internet"] = "bills",
        ["trash"] = "bills", ["lixo"] = "bills", ["utilities"] = "bills", ["contas"] = "bills",
        ["rent"] = "housing", ["aluguel"] = "housing", ["mortgage"] = "housing", ["hipoteca"] = "housing",
        ["maintenance"] = "housing", ["manutencao"] = "housing", ["furniture"] = "housing", ["moveis"] = "housing",
        ["household supplies"] = "housing", ["utilidades domesticas"] = "housing", ["cleaning"] = "housing", ["limpeza"] = "housing",
        ["produtos de limpeza"] = "housing", ["insurance"] = "bills", ["seguro"] = "bills",
        ["services"] = "housing", ["servicos"] = "housing", ["home"] = "housing", ["casa"] = "housing",
        ["medical expenses"] = "health", ["despesas medicas"] = "health", ["saude"] = "health", ["medico"] = "health",
        ["games"] = "leisure", ["jogos"] = "leisure", ["movies"] = "leisure", ["filmes"] = "leisure", ["cinema"] = "leisure",
        ["music"] = "leisure", ["musica"] = "leisure", ["sports"] = "leisure", ["esportes"] = "leisure",
        ["entertainment"] = "leisure", ["entretenimento"] = "leisure", ["lazer"] = "leisure",
        ["clothing"] = "shopping", ["roupas"] = "shopping", ["electronics"] = "shopping", ["eletronicos"] = "shopping",
        ["pets"] = "pets", ["animais de estimacao"] = "pets",
        ["education"] = "education", ["educacao"] = "education",
        ["gifts"] = "gifts", ["presentes"] = "gifts",
        // This app's own default names in English, so its exports come back into the same categories.
        ["restaurants"] = "restaurants", ["transport"] = "transport", ["bills"] = "bills", ["health"] = "health",
        ["leisure"] = "leisure", ["shopping"] = "shopping", ["travel"] = "travel", ["personal care"] = "personal",
    };

    /// <summary>
    /// The default target for a Splitwise category: a household category with that default key or the same name, no
    /// category for catch-alls and blanks, otherwise a new category named after it.
    /// </summary>
    public static CategoryTarget For(
        string splitwiseCategory, IReadOnlyList<(Guid Id, string? Key, string? Name, bool IsArchived)> household)
    {
        var key = DescriptionKey.For(splitwiseCategory);
        if (key.Length == 0 || CatchAll.Contains(key)) return new CategoryTarget.None();
        var active = household.Where(c => !c.IsArchived).ToList();
        var byName = active.FirstOrDefault(c => c.Name is not null && DescriptionKey.For(c.Name) == key);
        if (byName.Id != Guid.Empty) return new CategoryTarget.Existing(byName.Id);
        if (ByName.TryGetValue(key, out var defaultKey))
        {
            var byKey = active.FirstOrDefault(c => c.Key == defaultKey);
            if (byKey.Id != Guid.Empty) return new CategoryTarget.Existing(byKey.Id);
        }
        return new CategoryTarget.Create(splitwiseCategory.Trim());
    }
}
