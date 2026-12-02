using HouseholdApp.Application.Modules.Expenses.Application.Reports;

namespace HouseholdApp.UnitTests.Modules.Expenses.Application;

public sealed class PayoffBuilderTests
{
    private static readonly DateOnly Today = new(2026, 12, 2);
    private static readonly Guid Sofa = Guid.NewGuid();
    private static readonly Guid Phone = Guid.NewGuid();

    private static PayoffSlot Slot(Guid plan, string description, string due, long cents) =>
        new(plan, description, DateOnly.Parse(due), cents);

    [Test]
    public async Task Steps_run_until_the_month_after_the_last_installment_and_each_plan_end_is_a_milestone()
    {
        var payoff = PayoffBuilder.Build(
        [
            Slot(Sofa, "Sofá", "2026-12-10", 1000), Slot(Sofa, "Sofá", "2027-01-10", 1000),
            Slot(Phone, "Phone", "2026-11-20", 500), // overdue, not swept yet: counts this month
            Slot(Phone, "Phone", "2027-03-10", 500),
        ], Today);

        await Assert.That(payoff.Steps.Select(s => s.Cents)).IsEquivalentTo(
            [1500L, 1000L, 0L, 500L, 0L], TUnit.Assertions.Enums.CollectionOrdering.Matching);
        await Assert.That(payoff.Steps[0].Month).IsEqualTo(new DateOnly(2026, 12, 1));
        await Assert.That(payoff.Milestones.Count).IsEqualTo(2);
        await Assert.That(payoff.Milestones[0]).IsEqualTo(new PayoffMilestone(new DateOnly(2027, 2, 1), Sofa, "Sofá", 1000));
        await Assert.That(payoff.Milestones[1].Month).IsEqualTo(new DateOnly(2027, 4, 1));
        await Assert.That(payoff.FreeFrom).IsEqualTo(new DateOnly(2027, 4, 1));
    }

    [Test]
    public async Task Nothing_ahead_means_no_steps_and_no_free_from()
    {
        // A plan where the viewer has no share comes in with zero amounts.
        var payoff = PayoffBuilder.Build([Slot(Sofa, "Sofá", "2027-01-10", 0)], Today);

        await Assert.That(payoff.Steps.Count).IsEqualTo(0);
        await Assert.That(payoff.FreeFrom).IsNull();
    }
}
