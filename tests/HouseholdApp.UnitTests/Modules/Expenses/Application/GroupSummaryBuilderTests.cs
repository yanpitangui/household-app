using HouseholdApp.Application.Modules.Expenses.Application.Reports;
using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class GroupSummaryBuilderTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();

    private static ReportRow Row(string date, Guid payer, long anaShare, long biaShare, Guid? category = null) =>
        new(Guid.NewGuid(), "x", DateOnly.Parse(date), anaShare + biaShare, [new FundingSource(payer, anaShare + biaShare)],
            new[] { new Allocation(Ana, anaShare), new Allocation(Bia, biaShare) }.Where(a => a.Cents > 0).ToList(),
            Guid.NewGuid(), category);

    [Test]
    public async Task Sums_the_whole_group_with_its_span_members_and_top_categories()
    {
        var food = Guid.NewGuid();
        var summary = GroupSummaryBuilder.Build(
        [
            Row("2026-07-01", Ana, 500, 500, food),
            Row("2026-07-03", Bia, 300, 300, food),
            Row("2026-07-10", Ana, 2000, 0),
        ]);

        await Assert.That(summary.TotalCents).IsEqualTo(3600);
        await Assert.That(summary.Count).IsEqualTo(3);
        await Assert.That(summary.Days).IsEqualTo(10);
        await Assert.That(summary.PerDayCents).IsEqualTo(360);
        await Assert.That(summary.Members[0]).IsEqualTo(new GroupMemberSpend(Ana, 3000, 2800));
        await Assert.That(summary.Members[1]).IsEqualTo(new GroupMemberSpend(Bia, 600, 800));
        await Assert.That(summary.Categories[0]).IsEqualTo(new GroupCategorySpend(null, 2000, 1));
        await Assert.That(summary.Categories[1]).IsEqualTo(new GroupCategorySpend(food, 1600, 2));
    }

    [Test]
    public async Task An_empty_group_has_no_span()
    {
        var summary = GroupSummaryBuilder.Build([]);
        await Assert.That(summary.Days).IsEqualTo(0);
        await Assert.That(summary.PerDayCents).IsEqualTo(0);
    }
}
