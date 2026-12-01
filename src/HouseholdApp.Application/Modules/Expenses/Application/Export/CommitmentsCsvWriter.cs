using System.Globalization;
using System.Text;
using HouseholdApp.Application.Shared.Domain;

namespace HouseholdApp.Application.Modules.Expenses.Application.Export;

public enum CommitmentExportKind { Recurring, Installments }

/// <summary>A recurring expense or installment plan still running; for reference only, it is not importable.</summary>
public sealed record CommitmentExportRow(
    CommitmentExportKind Kind, string Description, string GroupName, long AmountCents, RecurrenceFrequency? Frequency,
    DateOnly? NextDate, int? Paid, int? Count, bool IsPaused);

public static class CommitmentsCsvWriter
{
    public static string Write(IReadOnlyList<CommitmentExportRow> rows)
    {
        var sb = new StringBuilder();
        void Line(IEnumerable<string> cells) => sb.Append(string.Join(',', cells.Select(SplitwiseCsvWriter.Cell))).Append('\n');
        Line(["Type", "Description", "Group", "Amount", "Currency", "Frequency", "Next date", "Installments paid", "Installments", "Status"]);
        foreach (var r in rows.OrderBy(r => r.Kind).ThenBy(r => r.Description, StringComparer.OrdinalIgnoreCase))
            Line(
            [
                r.Kind.ToString(), r.Description, r.GroupName, SplitwiseCsvWriter.Amount(r.AmountCents), SplitwiseCsvWriter.Currency,
                r.Frequency?.ToString() ?? "", r.NextDate?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "",
                r.Paid?.ToString(CultureInfo.InvariantCulture) ?? "", r.Count?.ToString(CultureInfo.InvariantCulture) ?? "",
                r.IsPaused ? "Paused" : "Active",
            ]);
        return sb.ToString();
    }
}
