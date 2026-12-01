using HouseholdApp.Application.Modules.Expenses.Application.Export;
using HouseholdApp.Application.Modules.Expenses.Application.Import;
using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.IntegrationTests.Infrastructure;
using Marten;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace HouseholdApp.IntegrationTests.Modules.Expenses;

[ClassDataSource<PostgresFixture>(Shared = SharedType.PerTestSession)]
public sealed class ExpenseExportServiceTests(PostgresFixture db)
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    private IDocumentStore Store => ExpenseDocumentStore.For(db.ConnectionString);

    private static ExpenseCommandService Commands(IDocumentSession s) => new(s, new FakeCurrentUser(Ana), new FakeTimeProvider(Now));

    private static ExpenseExportService Sut(IQuerySession s)
    {
        var users = Substitute.For<IUserQuery>();
        users.GetByIdsAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(
            [new UserProfile(Ana, "ana", "ana@example.com", "Ana Lima", null), new UserProfile(Bia, "bia", "bia@example.com", "Bia Costa", null)]);
        return new(s, users, new FakeHouseholdClock(new FakeTimeProvider(Now)));
    }

    private static Task<Guid> RecordAsync(ExpenseCommandService c, Guid household, Guid group, string description, string date,
        Guid payer, long anaShare, long biaShare) =>
        c.RecordExpenseAsync(household, group, description, DateTimeOffset.Parse(date + "T00:00:00Z"),
            [new FundingSourceDto(payer, anaShare + biaShare)], [new AllocationDto(Ana, anaShare), new AllocationDto(Bia, biaShare)]);

    [Test]
    public async Task Each_groups_total_balance_is_its_ledger_balance_even_after_a_household_settle_with_an_offset()
    {
        var (household, home, trip, gone) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Casa");
        await ExpenseTestData.SeedGroupAsync(Store, household, trip, "Viagem: Chile");
        await ExpenseTestData.SeedGroupAsync(Store, household, gone, "Apagado");
        await using (var session = Store.LightweightSession())
        {
            var c = Commands(session);
            await RecordAsync(c, household, home, "Aluguel", "2026-11-01", Bia, 1000, 1000);   // Ana owes Bia 1000
            await RecordAsync(c, household, trip, "Hotel", "2026-11-02", Ana, 300, 300);       // Bia owes Ana 300
            var voided = await RecordAsync(c, household, home, "Engano", "2026-11-03", Ana, 5000, 5000);
            await c.VoidExpenseAsync(household, voided, null);
            await RecordAsync(c, household, gone, "Old", "2026-11-03", Ana, 100, 100);
            await c.DeleteExpenseGroupAsync(household, gone);
            // Offsets the trip first, then pays 800 of the 1000 at home.
            await c.RecordHouseholdSettlementAsync(household, Ana, Bia, 500, DateTimeOffset.Parse("2026-11-10T00:00:00Z"));
        }

        await using var qs = Store.QuerySession();
        var groups = await Sut(qs).GroupsAsync(household, null, c => c.Name ?? c.Key ?? "");
        var ledger = await qs.LoadAsync<HouseholdLedger>(household);

        await Assert.That(groups.Select(g => g.GroupName)).IsEquivalentTo(["Casa", "Viagem: Chile"]);
        foreach (var (group, id) in new[] { (groups[0], home), (groups[1], trip) })
        {
            var parsed = SplitwiseCsvParser.Parse(SplitwiseCsvWriter.Write(group));
            await Assert.That(parsed.Errors.Count).IsEqualTo(0);
            var plan = SplitwiseImportPlanner.Build(parsed.File!);
            await Assert.That(plan.Errors.Count).IsEqualTo(0);

            var pair = ledger!.Pairs.Single(p => p.GroupId == id);
            var anaColumn = group.Members.ToList().FindIndex(m => m.UserId == Ana);
            var expectedAna = pair.UserId1 == Ana ? pair.Cents : -pair.Cents;
            await Assert.That(parsed.File!.ReportedNetCents[anaColumn]).IsEqualTo(expectedAna);
        }
        await Assert.That(groups[0].Entries.Any(e => e.Description == "Engano")).IsFalse();
        await Assert.That(groups[0].Entries.Sum(e => e.Nets.GetValueOrDefault(Ana))).IsEqualTo(-200);
    }

    [Test]
    public async Task Commitments_list_running_recurring_expenses_and_plans_of_live_groups()
    {
        var (household, home) = (Guid.NewGuid(), Guid.NewGuid());
        await ExpenseTestData.SeedGroupAsync(Store, household, home, "Casa");
        await using (var s = Store.LightweightSession())
        {
            s.Store(new RecurringExpenseDocument
            {
                Id = Guid.NewGuid(), HouseholdId = household, ExpenseGroupId = home, Description = "Netflix",
                FundingSources = [new FundingSource(Ana, 5590)], Allocations = [new Allocation(Ana, 5590)],
                Schedule = new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 1, 5), new TimeOnly(12, 0)),
                NextOccurrenceAt = new DateTimeOffset(2026, 12, 5, 12, 0, 0, TimeSpan.Zero), Status = RecurringExpenseStatus.Paused,
            });
            s.Store(new RecurringExpenseDocument
            {
                Id = Guid.NewGuid(), HouseholdId = household, ExpenseGroupId = home, Description = "Ended",
                Schedule = new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 1, 5), new TimeOnly(12, 0)),
                Status = RecurringExpenseStatus.Ended,
            });
            s.Store(new InstallmentPlanDocument
            {
                Id = Guid.NewGuid(), HouseholdId = household, ExpenseGroupId = home, Description = "Sofá", PayerId = Ana,
                TotalCents = 30000, Count = 3, PurchaseDate = new DateOnly(2026, 12, 10), FirstDate = new DateOnly(2026, 12, 10),
                Segments = [new SplitSegment(1, [new Allocation(Ana, 15000), new Allocation(Bia, 15000)])],
                Status = InstallmentPlanStatus.Active,
            });
            await s.SaveChangesAsync();
        }

        await using var qs = Store.QuerySession();
        var rows = await Sut(qs).CommitmentsAsync(household);

        await Assert.That(rows.Count).IsEqualTo(2);
        var netflix = rows.Single(r => r.Kind == CommitmentExportKind.Recurring);
        await Assert.That(netflix).IsEqualTo(new CommitmentExportRow(
            CommitmentExportKind.Recurring, "Netflix", "Casa", 5590, RecurrenceFrequency.Monthly, new DateOnly(2026, 12, 5), null, null, true));
        var sofa = rows.Single(r => r.Kind == CommitmentExportKind.Installments);
        await Assert.That(sofa.Paid).IsEqualTo(0);
        await Assert.That(sofa.Count).IsEqualTo(3);
        await Assert.That(sofa.NextDate).IsEqualTo(new DateOnly(2026, 12, 10));
        await Assert.That(CommitmentsCsvWriter.Write(rows).Split('\n')[0])
            .IsEqualTo("Type,Description,Group,Amount,Currency,Frequency,Next date,Installments paid,Installments,Status");
    }
}
