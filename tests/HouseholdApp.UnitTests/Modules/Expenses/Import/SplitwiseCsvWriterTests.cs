using HouseholdApp.Application.Modules.Expenses.Application.Export;
using HouseholdApp.Application.Modules.Expenses.Application.Import;

namespace HouseholdApp.UnitTests.Modules.Expenses.Import;

public sealed class SplitwiseCsvWriterTests
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateTimeOffset At = new(2026, 11, 1, 12, 0, 0, TimeSpan.Zero);

    private static GroupExport Group() => new("Casa",
        [new ExportMember(Ana, "Ana Lima"), new ExportMember(Bia, "Bia Costa")],
        [
            new ExportEntry(new DateOnly(2026, 11, 3), At, "Pizza, \"grande\"", "Restaurants", 12000,
                new Dictionary<Guid, long> { [Ana] = 6000, [Bia] = -6000 }),
            new ExportEntry(new DateOnly(2026, 11, 2), At, "Mercado", "", 10000,
                new Dictionary<Guid, long> { [Ana] = -5000, [Bia] = 5000 }),
            new ExportEntry(new DateOnly(2026, 11, 9), At, "Bia Costa paid Ana Lima", SplitwiseCsvWriter.PaymentCategory, 1000,
                new Dictionary<Guid, long> { [Bia] = 1000, [Ana] = -1000 }),
        ]);

    [Test]
    public async Task Writes_splitwise_layout_in_date_order_with_a_total_line()
    {
        var lines = SplitwiseCsvWriter.Write(Group()).Split('\n');

        await Assert.That(lines[0]).IsEqualTo("Date,Description,Category,Cost,Currency,Ana Lima,Bia Costa");
        await Assert.That(lines[2]).IsEqualTo("2026-11-02,Mercado,,100.00,BRL,-50.00,50.00");
        await Assert.That(lines[3]).IsEqualTo("2026-11-03,\"Pizza, \"\"grande\"\"\",Restaurants,120.00,BRL,60.00,-60.00");
        await Assert.That(lines[4]).IsEqualTo("2026-11-09,Bia Costa paid Ana Lima,Payment,10.00,BRL,-10.00,10.00");
        await Assert.That(lines[6]).IsEqualTo(",Total balance,,,BRL,0.00,0.00");
    }

    [Test]
    public async Task Its_output_reads_back_through_the_importer_balanced()
    {
        var parsed = SplitwiseCsvParser.Parse(SplitwiseCsvWriter.Write(Group()));
        await Assert.That(parsed.Errors.Count).IsEqualTo(0);

        var plan = SplitwiseImportPlanner.Build(parsed.File!);
        await Assert.That(plan.Errors.Count).IsEqualTo(0);
        await Assert.That(plan.Plan!.Expenses.Count).IsEqualTo(2);
        await Assert.That(plan.Plan.Settlements.Single().Cents).IsEqualTo(1000);
        await Assert.That(plan.Plan.Expenses.Single(e => e.Description == "Mercado").Category).IsEqualTo("");
    }

    [Test]
    public async Task An_unsplit_expense_is_exported_but_left_out_on_import()
    {
        var group = Group() with
        {
            Entries = [.. Group().Entries, new ExportEntry(new DateOnly(2026, 11, 5), At, "Feira", "Groceries", 4000,
                new Dictionary<Guid, long> { [Ana] = 0 })],
        };
        var csv = SplitwiseCsvWriter.Write(group);
        await Assert.That(csv).Contains("2026-11-05,Feira,Groceries,40.00,BRL,0.00,0.00");

        var plan = SplitwiseImportPlanner.Build(SplitwiseCsvParser.Parse(csv).File!);
        await Assert.That(plan.Errors.Count).IsEqualTo(0);
        await Assert.That(plan.Plan!.SkippedUnsplit).IsEqualTo(1);
    }

    [Test]
    public async Task File_names_drop_reserved_characters_and_never_repeat()
    {
        var taken = new HashSet<string>();
        await Assert.That(SplitwiseCsvWriter.FileName("Viagem: Chile/2026", taken)).IsEqualTo("Viagem- Chile-2026.csv");
        await Assert.That(SplitwiseCsvWriter.FileName("casa", taken)).IsEqualTo("casa.csv");
        await Assert.That(SplitwiseCsvWriter.FileName("Casa", taken)).IsEqualTo("Casa (2).csv");
        await Assert.That(SplitwiseCsvWriter.FileName("...", taken)).IsEqualTo("group.csv");
    }

    [Test]
    public async Task This_apps_english_default_names_map_back_to_their_categories()
    {
        var personal = Guid.NewGuid();
        var target = SplitwiseCategoryDefaults.For("Personal care", [(personal, "personal", null, false)]);
        await Assert.That(target).IsEqualTo(new CategoryTarget.Existing(personal));
    }
}
