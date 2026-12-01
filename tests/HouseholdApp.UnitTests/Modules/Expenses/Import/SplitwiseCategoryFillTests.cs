using HouseholdApp.Application.Modules.Expenses.Application.Import;

namespace HouseholdApp.UnitTests.Modules.Expenses.Import;

public sealed class SplitwiseCategoryFillTests
{
    private static ParsedSplitwiseFile Casa() => SplitwiseCsvParser.Parse(SplitwiseFixtures.Read(SplitwiseFixtures.Casa)).File!;

    // What ExpenseImportService stores for a row: date at midnight UTC, RecordedAt at noon plus the line in ms.
    private static FillCandidate Imported(SplitwiseRow row, Guid? categoryId = null, bool voided = false)
    {
        var date = new DateTimeOffset(row.Date, TimeOnly.MinValue, TimeSpan.Zero);
        return new FillCandidate(Guid.NewGuid(), date, date.AddHours(12).AddMilliseconds(row.LineNumber),
            row.Description, row.CostCents, voided, categoryId, null);
    }

    private static List<FillCandidate> ImportAll(ParsedSplitwiseFile file) =>
        file.Rows.Where(r => r.Kind == SplitwiseRowKind.Expense).Select(r => Imported(r)).ToList();

    [Test]
    public async Task Every_imported_expense_matches_its_row_with_the_splitwise_category()
    {
        var file = Casa();
        var expenses = ImportAll(file);

        var plan = SplitwiseCategoryFillPlanner.Build(file, expenses);

        await Assert.That(plan.Matched.Count).IsEqualTo(expenses.Count);
        await Assert.That(plan.Unmatched.Count).IsEqualTo(0);
        var market = file.Rows.First(r => r.Description == "Mercado da semana");
        await Assert.That(plan.Matched.Single(m => m.LineNumber == market.LineNumber).SplitwiseCategory).IsEqualTo("Mercado");
    }

    [Test]
    public async Task Payment_rows_are_ignored()
    {
        var file = Casa();
        var plan = SplitwiseCategoryFillPlanner.Build(file, ImportAll(file));
        await Assert.That(plan.Matched.Any(m => m.SplitwiseCategory == "Pagamento")).IsFalse();
    }

    [Test]
    public async Task Expenses_recorded_in_the_app_never_match()
    {
        var file = Casa();
        var row = file.Rows.First(r => r.Kind == SplitwiseRowKind.Expense);
        var date = new DateTimeOffset(row.Date, TimeOnly.MinValue, TimeSpan.Zero);
        var typed = new FillCandidate(Guid.NewGuid(), date, date.AddHours(15), row.Description, row.CostCents, false, null, null);

        var plan = SplitwiseCategoryFillPlanner.Build(file, [typed]);

        await Assert.That(plan.Matched.Count).IsEqualTo(0);
    }

    [Test]
    public async Task A_different_cost_on_the_same_line_is_unmatched()
    {
        var file = Casa();
        var expenses = ImportAll(file);
        expenses[0] = expenses[0] with { TotalCents = expenses[0].TotalCents + 1 };

        var plan = SplitwiseCategoryFillPlanner.Build(file, expenses);

        await Assert.That(plan.Unmatched.Count).IsEqualTo(1);
    }

    [Test]
    public async Task Already_categorized_expenses_are_skipped()
    {
        var file = Casa();
        var expenses = ImportAll(file);
        expenses[0] = expenses[0] with { CategoryId = Guid.NewGuid() };

        var plan = SplitwiseCategoryFillPlanner.Build(file, expenses);

        await Assert.That(plan.AlreadyCategorized).IsEqualTo(1);
        await Assert.That(plan.Matched.Any(m => m.ExpenseId == expenses[0].Id)).IsFalse();
    }

    [Test]
    public async Task An_edited_expense_is_filled_on_its_replacement()
    {
        var file = Casa();
        var expenses = ImportAll(file);
        var original = expenses[0] with { IsVoided = true };
        var replacement = new FillCandidate(Guid.NewGuid(), original.Date, DateTimeOffset.UtcNow, "Edited",
            999, false, null, CorrectedFromExpenseId: original.Id);
        expenses[0] = original;
        expenses.Add(replacement);

        var plan = SplitwiseCategoryFillPlanner.Build(file, expenses);

        await Assert.That(plan.Matched.Any(m => m.ExpenseId == replacement.Id)).IsTrue();
        await Assert.That(plan.Matched.Any(m => m.ExpenseId == original.Id)).IsFalse();
    }

    [Test]
    public async Task A_voided_expense_without_replacement_is_counted_as_voided()
    {
        var file = Casa();
        var expenses = ImportAll(file);
        expenses[0] = expenses[0] with { IsVoided = true };

        var plan = SplitwiseCategoryFillPlanner.Build(file, expenses);

        await Assert.That(plan.Voided).IsEqualTo(1);
    }
}

public sealed class SplitwiseCategoryDefaultsTests
{
    private static readonly Guid Groceries = Guid.NewGuid();
    private static readonly Guid Restaurants = Guid.NewGuid();
    private static readonly Guid Custom = Guid.NewGuid();

    private static readonly IReadOnlyList<(Guid Id, string? Key, string? Name, bool IsArchived)> Household =
    [
        (Groceries, "groceries", null, false),
        (Restaurants, "restaurants", null, false),
        (Custom, null, "Seguro", false),
    ];

    [Test]
    [Arguments("Geral")]
    [Arguments("General")]
    [Arguments(" ")]
    public async Task Catch_alls_stay_uncategorized(string splitwise)
    {
        await Assert.That(SplitwiseCategoryDefaults.For(splitwise, Household)).IsTypeOf<CategoryTarget.None>();
    }

    [Test]
    public async Task Known_splitwise_names_map_to_the_default_category()
    {
        await Assert.That(SplitwiseCategoryDefaults.For("Mercado", Household)).IsEqualTo(new CategoryTarget.Existing(Groceries));
        await Assert.That(SplitwiseCategoryDefaults.For("Jantar fora", Household)).IsEqualTo(new CategoryTarget.Existing(Restaurants));
    }

    [Test]
    public async Task A_household_category_with_the_same_name_wins()
    {
        await Assert.That(SplitwiseCategoryDefaults.For("seguro", Household)).IsEqualTo(new CategoryTarget.Existing(Custom));
    }

    [Test]
    public async Task Unknown_names_are_offered_as_new_categories()
    {
        await Assert.That(SplitwiseCategoryDefaults.For("Assinaturas", Household)).IsEqualTo(new CategoryTarget.Create("Assinaturas"));
    }
}
