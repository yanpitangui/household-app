using HouseholdApp.Application.Modules.Expenses.Application.Reports;

namespace HouseholdApp.Application.Modules.Expenses.Application.Ports;

public interface IYearReviews
{
    /// <summary>The household's <paramref name="year"/> in one perspective, from live expenses of live groups.</summary>
    Task<YearReview> GetAsync(
        Guid householdId, Guid viewerId, int year, ReportPerspective perspective, CancellationToken ct = default);
}
