using System.Globalization;
using System.Text;

namespace HouseholdApp.Application.Modules.Expenses.Application.Export;

public sealed record ExportMember(Guid UserId, string Name);

/// <summary>
/// One line of a group export. Nets hold, per member, what they paid minus their share (for a payment: the payer
/// gets the amount, the recipient its negative), so every line sums to zero.
/// </summary>
public sealed record ExportEntry(
    DateOnly Date, DateTimeOffset RecordedAt, string Description, string Category, long CostCents,
    IReadOnlyDictionary<Guid, long> Nets);

public sealed record GroupExport(string GroupName, IReadOnlyList<ExportMember> Members, IReadOnlyList<ExportEntry> Entries);

/// <summary>
/// Writes a group in Splitwise's "Export as spreadsheet" layout (English): Date, Description, Category, Cost,
/// Currency, one net column per member, payments in the "Payment" category and a closing "Total balance" line.
/// </summary>
public static class SplitwiseCsvWriter
{
    public const string PaymentCategory = "Payment";
    public const string TotalDescription = "Total balance";
    public const string Currency = "BRL";

    public static string Write(GroupExport group)
    {
        var sb = new StringBuilder();
        void Line(IEnumerable<string> cells) => sb.Append(string.Join(',', cells.Select(Cell))).Append('\n');

        Line(new[] { "Date", "Description", "Category", "Cost", "Currency" }.Concat(group.Members.Select(m => m.Name)));
        sb.Append('\n');
        foreach (var e in group.Entries.OrderBy(e => e.Date).ThenBy(e => e.RecordedAt))
            Line(new[]
            {
                e.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), e.Description, e.Category, Amount(e.CostCents), Currency,
            }.Concat(group.Members.Select(m => Amount(e.Nets.GetValueOrDefault(m.UserId)))));
        sb.Append('\n');
        Line(new[] { "", TotalDescription, "", "", Currency }
            .Concat(group.Members.Select(m => Amount(group.Entries.Sum(e => e.Nets.GetValueOrDefault(m.UserId))))));
        return sb.ToString();
    }

    public static string Amount(long cents) => (cents / 100m).ToString("0.00", CultureInfo.InvariantCulture);

    public static string Cell(string value) =>
        value.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? $"\"{value.Replace("\"", "\"\"")}\"" : value;

    /// <summary>A file name from a group name: path and reserved characters become dashes.</summary>
    public static string FileName(string groupName, ISet<string> taken)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new string(groupName.Trim().Select(c => invalid.Contains(c) || char.IsControl(c) ? '-' : c).ToArray()).Trim('.', ' ');
        if (clean.Length == 0) clean = "group";
        var name = clean;
        for (var i = 2; !taken.Add(name.ToLowerInvariant()); i++) name = $"{clean} ({i})";
        return name + ".csv";
    }
}
