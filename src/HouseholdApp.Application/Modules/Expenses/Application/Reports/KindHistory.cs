namespace HouseholdApp.Application.Modules.Expenses.Application.Reports;

/// <summary>One month of spending split by where it came from; fixed means recurring templates and installments.</summary>
public sealed record KindMonth(DateOnly Month, long OneOffCents, long RecurringCents, long InstallmentCents)
{
    public long FixedCents => RecurringCents + InstallmentCents;
    public long TotalCents => FixedCents + OneOffCents;
    public int? FixedPercent => TotalCents == 0 ? null : (int)Math.Round(FixedCents * 100m / TotalCents);
}

/// <summary>Fixed against variable spending over the months up to the current one. Pure.</summary>
public static class KindHistoryBuilder
{
    public const int Months = 12;

    /// <summary>The dates <see cref="Build"/> reads: the <see cref="Months"/> months ending with today's.</summary>
    public static (DateOnly From, DateOnly To) Window(DateOnly today)
    {
        var current = new DateOnly(today.Year, today.Month, 1);
        return (current.AddMonths(1 - Months), current.AddMonths(1));
    }

    public static IReadOnlyList<KindMonth> Build(
        IReadOnlyList<ReportRow> rows, ReportPerspective perspective, Guid viewerId, DateOnly today)
    {
        var (from, _) = Window(today);
        return Enumerable.Range(0, Months).Select(i =>
        {
            var month = from.AddMonths(i);
            var inMonth = rows.Where(r => r.Date >= month && r.Date < month.AddMonths(1))
                .Select(r => (r.Kind, Cents: ReportBuilder.Amount(r, perspective, viewerId)))
                .Where(x => x.Cents > 0)
                .ToList();
            long Of(ExpenseKind kind) => inMonth.Where(x => x.Kind == kind).Sum(x => x.Cents);
            return new KindMonth(month, Of(ExpenseKind.OneOff), Of(ExpenseKind.Recurring), Of(ExpenseKind.Installment));
        }).ToList();
    }
}
