using HouseholdApp.Application.Modules.Expenses.Application.Import;
using HouseholdApp.Application.Modules.Expenses.Application.Operations;
using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Expenses.Infrastructure.Projections;
using HouseholdApp.Application.Modules.Households.Application.Ports;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Events;
using HouseholdApp.IntegrationTests.Infrastructure;
using Marten;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace HouseholdApp.IntegrationTests.Modules.Expenses;

[ClassDataSource<PostgresFixture>(Shared = SharedType.PerTestSession)]
public sealed class ExpenseCategoryIntegrationTests(PostgresFixture db)
{
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly Guid Bia = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private IDocumentStore Store => ExpenseDocumentStore.For(db.ConnectionString);

    private static ExpenseCommandService Commands(IDocumentSession session) =>
        new(session, new FakeCurrentUser(Ana), new FakeTimeProvider(Now));

    private static ExpenseCategoryService Categories(IDocumentSession session) => new(session, new FakeTimeProvider(Now));

    private ExpenseQueryService Queries(IQuerySession session) =>
        new(session, Substitute.For<IUserQuery>(), Substitute.For<IHouseholdQueries>(), new FakeTimeProvider(Now),
            new FakeHouseholdClock(new FakeTimeProvider(Now)));

    private static DescriptionSuggestionService Suggestions(IQuerySession session) =>
        new(new DescriptionIndex(session, new FakeTimeProvider(Now)));

    private static CategoryOrganizerService Organizer(IDocumentSession session, IQuerySession qs)
    {
        var clock = new FakeHouseholdClock(new FakeTimeProvider(Now));
        return new CategoryOrganizerService(
            qs, Commands(session),
            new RecurringExpenseCommandService(
                session, new FakeCurrentUser(Ana), new FakeTimeProvider(Now), Substitute.For<IEventBus>(),
                Substitute.For<ISessionFactory>(), clock, NullLogger<RecurringExpenseCommandService>.Instance),
            new InstallmentPlanCommandService(
                session, new FakeCurrentUser(Ana), new FakeTimeProvider(Now), clock, Substitute.For<IEventBus>(),
                Substitute.For<ISessionFactory>(), NullLogger<InstallmentPlanCommandService>.Instance));
    }

    private async Task<(Guid Household, Guid Group, Guid Groceries, Guid Restaurants)> SeedAsync()
    {
        var household = Guid.NewGuid();
        var group = Guid.NewGuid();
        await ExpenseTestData.SeedGroupAsync(Store, household, group);
        await using var session = Store.LightweightSession();
        var categories = await Categories(session).ListAsync(household);
        return (household, group, categories.Single(c => c.Key == "groceries").Id, categories.Single(c => c.Key == "restaurants").Id);
    }

    private static Task<Guid> RecordAsync(ExpenseCommandService sut, Guid household, Guid group, string description,
        Guid? categoryId = null, DateTimeOffset? date = null) =>
        sut.RecordExpenseAsync(household, group, description, date ?? Now,
            [new FundingSourceDto(Ana, 1000)], [new AllocationDto(Ana, 500), new AllocationDto(Bia, 500)],
            categoryId);

    [Test]
    public async Task Categorizing_updates_the_read_model_and_leaves_balances_and_activity_alone()
    {
        var (household, group, groceries, restaurants) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        var id = await RecordAsync(sut, household, group, "Mercado", groceries);

        await using (var qs = Store.QuerySession())
            await Assert.That((await qs.LoadAsync<ExpenseReadModel>(id))!.CategoryId).IsEqualTo(groceries);
        HouseholdLedger ledgerBefore;
        int activityBefore;
        await using (var qs = Store.QuerySession())
        {
            ledgerBefore = (await qs.LoadAsync<HouseholdLedger>(household))!;
            activityBefore = await qs.Query<ActivityEntry>().CountAsync(a => a.HouseholdId == household);
        }

        var batch = Guid.NewGuid();
        var changed = await sut.CategorizeAsync(household, [id], restaurants, batch);

        await using var after = Store.QuerySession();
        var model = (await after.LoadAsync<ExpenseReadModel>(id))!;
        await Assert.That(changed).IsEqualTo(1);
        await Assert.That(model.CategoryId).IsEqualTo(restaurants);
        await Assert.That(model.CategoryBatchId).IsEqualTo(batch);
        var ledgerAfter = (await after.LoadAsync<HouseholdLedger>(household))!;
        await Assert.That(ledgerAfter.Pairs.Sum(p => p.Cents)).IsEqualTo(ledgerBefore.Pairs.Sum(p => p.Cents));
        await Assert.That(await after.Query<ActivityEntry>().CountAsync(a => a.HouseholdId == household)).IsEqualTo(activityBefore);
    }

    [Test]
    public async Task Categorizing_into_the_current_category_writes_nothing()
    {
        var (household, group, groceries, _) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        var id = await RecordAsync(sut, household, group, "Mercado", groceries);

        await Assert.That(await sut.CategorizeAsync(household, [id], groceries)).IsEqualTo(0);
    }

    [Test]
    public async Task An_archived_category_is_rejected_for_new_expenses()
    {
        var (household, group, groceries, _) = await SeedAsync();
        await using var session = Store.LightweightSession();
        await Categories(session).ArchiveAsync(household, groceries);

        await Assert.That(() => RecordAsync(Commands(session), household, group, "Mercado", groceries))
            .Throws<DomainRuleException>();
    }

    [Test]
    public async Task Another_households_category_is_rejected()
    {
        var (household, group, _, _) = await SeedAsync();
        var (_, _, foreign, _) = await SeedAsync();
        await using var session = Store.LightweightSession();

        await Assert.That(() => RecordAsync(Commands(session), household, group, "Mercado", foreign))
            .Throws<DomainRuleException>();
    }

    [Test]
    public async Task Editing_an_expense_keeps_the_category_given()
    {
        var (household, group, groceries, _) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        var id = await RecordAsync(sut, household, group, "Mercado", groceries);

        var replacement = await sut.EditExpenseAsync(household, id, "Mercado grande", Now,
            [new FundingSourceDto(Ana, 2000)], [new AllocationDto(Ana, 1000), new AllocationDto(Bia, 1000)], groceries);

        await using var qs = Store.QuerySession();
        await Assert.That((await qs.LoadAsync<ExpenseReadModel>(replacement))!.CategoryId).IsEqualTo(groceries);
    }

    [Test]
    public async Task Seeding_twice_keeps_renamed_and_archived_defaults()
    {
        var (household, _, groceries, restaurants) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var categories = Categories(session);
        await categories.UpdateAsync(household, groceries, "Feira", "🥕");
        await categories.ArchiveAsync(household, restaurants);

        await categories.SeedDefaultsAsync(household);

        var all = await categories.ListAsync(household, includeArchived: true);
        await Assert.That(all.Count).IsEqualTo(ExpenseCategory.Defaults.Count);
        await Assert.That(all.Single(c => c.Id == groceries).Name).IsEqualTo("Feira");
        await Assert.That(all.Single(c => c.Id == restaurants).IsArchived).IsTrue();
    }

    [Test]
    public async Task Suggestion_is_the_latest_category_for_the_description_ignoring_voided()
    {
        var (household, group, groceries, restaurants) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        await RecordAsync(sut, household, group, "Pão de Açúcar", groceries, Now.AddDays(-10));
        var voided = await RecordAsync(sut, household, group, "pao de acucar", restaurants, Now.AddDays(-1));
        await sut.VoidExpenseAsync(household, voided, null);

        await using var qs = Store.QuerySession();
        await Assert.That(await Suggestions(qs).SuggestCategoryAsync(household, "PÃO DE AÇÚCAR")).IsEqualTo(groceries);
        await Assert.That(await Suggestions(qs).SuggestCategoryAsync(household, "Padaria")).IsNull();
    }

    [Test]
    public async Task Suggestion_falls_back_to_a_description_with_the_same_stem()
    {
        var (household, group, groceries, _) = await SeedAsync();
        await using var session = Store.LightweightSession();
        await RecordAsync(Commands(session), household, group, "Faxina 03/10", groceries);

        await using var qs = Store.QuerySession();
        await Assert.That(await Suggestions(qs).SuggestCategoryAsync(household, "Faxina")).IsEqualTo(groceries);
    }

    [Test]
    public async Task Description_suggestions_rank_frequent_names_first_and_carry_their_category()
    {
        var (household, group, groceries, restaurants) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        await RecordAsync(sut, household, group, "Faxina", groceries, Now.AddDays(-30));
        await RecordAsync(sut, household, group, "Faxina 12/11", groceries, Now.AddDays(-15));
        await RecordAsync(sut, household, group, "faxina", groceries, Now.AddDays(-1));
        await RecordAsync(sut, household, group, "Farmácia", restaurants, Now.AddDays(-2));
        await RecordAsync(sut, household, group, "Pão de Açúcar", groceries, Now.AddDays(-3));

        await using var qs = Store.QuerySession();
        var favourites = await Suggestions(qs).SuggestAsync(household, "", 6);
        await Assert.That(string.Join(", ", favourites.Select(s => s.Description))).IsEqualTo("faxina, Farmácia, Pão de Açúcar");
        await Assert.That(favourites[0]).IsEqualTo(new DescriptionSuggestion("faxina", groceries));

        var typed = await Suggestions(qs).SuggestAsync(household, "FA", 6);
        await Assert.That(string.Join(", ", typed.Select(s => s.Description))).IsEqualTo("faxina, Farmácia");
        await Assert.That(typed[1].CategoryId).IsEqualTo(restaurants);

        await Assert.That((await Suggestions(qs).SuggestAsync(household, "acucar", 6)).Single().Description).IsEqualTo("Pão de Açúcar");
        await Assert.That((await Suggestions(qs).SuggestAsync(household, "FAXINA", 6)).Single())
            .IsEqualTo(new DescriptionSuggestion("faxina", groceries));
    }

    [Test]
    public async Task Description_suggestions_leave_out_voided_expenses()
    {
        var (household, group, groceries, restaurants) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        await RecordAsync(sut, household, group, "Mercado", groceries);
        await sut.VoidExpenseAsync(household, await RecordAsync(sut, household, group, "Mecânico", restaurants), null);

        await using var qs = Store.QuerySession();
        var suggestions = await Suggestions(qs).SuggestAsync(household, "me", 6);
        await Assert.That(suggestions.Single()).IsEqualTo(new DescriptionSuggestion("Mercado", groceries));
    }

    [Test]
    public async Task Description_suggestions_rank_only_hand_entered_expenses_but_take_categories_from_all()
    {
        var (household, group, groceries, _) = await SeedAsync();
        await using var session = Store.LightweightSession();
        await RecordAsync(Commands(session), household, group, "Aluguel");
        for (var month = 1; month <= 3; month++)
        {
            var id = Guid.NewGuid();
            session.Events.StartStream(id, new ExpenseRecorded(Guid.NewGuid(), Now, id, household, group, "Aluguel",
                Now.AddMonths(-month), [new FundingSource(Ana, 1000)], [new Allocation(Ana, 1000)],
                RecurringExpenseId: Guid.NewGuid(), CategoryId: groceries));
            var runId = Guid.NewGuid();
            session.Events.StartStream(runId, new ExpenseRecorded(Guid.NewGuid(), Now, runId, household, group, "Seguro",
                Now.AddMonths(-month), [new FundingSource(Ana, 1000)], [new Allocation(Ana, 1000)],
                RecurringExpenseId: Guid.NewGuid()));
        }
        await session.SaveChangesAsync();

        await using var qs = Store.QuerySession();
        await Assert.That((await Suggestions(qs).SuggestAsync(household, "", 6)).Single())
            .IsEqualTo(new DescriptionSuggestion("Aluguel", groceries));
    }

    [Test]
    public async Task Clusters_join_similar_descriptions_and_follow_the_category_filter()
    {
        var (household, group, groceries, restaurants) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        await RecordAsync(sut, household, group, "EDP Abril 24", groceries);
        await RecordAsync(sut, household, group, "Edp maio", groceries);
        await RecordAsync(sut, household, group, "edp");
        await RecordAsync(sut, household, group, "iFood", restaurants);
        await RecordAsync(sut, household, group, "Uber");

        await using var qs = Store.QuerySession();
        var uncategorized = await Organizer(session, qs).ListClustersAsync(household, new CategoryClusterFilter());
        await Assert.That(uncategorized.Select(c => c.Stem)).IsEquivalentTo(["edp", "uber"]);
        var edp = uncategorized.Single(c => c.Stem == "edp");
        await Assert.That(edp.Count).IsEqualTo(3);
        await Assert.That(edp.Categories).IsEquivalentTo([new CategoryShare(groceries, 2), new CategoryShare(null, 1)]);

        var inGroceries = await Organizer(session, qs).ListClustersAsync(
            household, new CategoryClusterFilter(ClusterScope.Category, groceries));
        await Assert.That(inGroceries.Select(c => c.Stem)).IsEquivalentTo(["edp"]);

        var searched = await Organizer(session, qs).ListClustersAsync(
            household, new CategoryClusterFilter(ClusterScope.All, Text: "FOOD"));
        await Assert.That(searched.Select(c => c.Stem)).IsEquivalentTo(["ifood"]);
    }

    [Test]
    public async Task Moving_a_cluster_moves_its_template_and_undo_puts_everything_back()
    {
        var (household, group, groceries, restaurants) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        var categorized = await RecordAsync(sut, household, group, "Aluguel", groceries);
        var uncategorized = await RecordAsync(sut, household, group, "Aluguel março");
        var template = RecurringExpense.Create(
            household, group, "Aluguel", [new FundingSource(Ana, 1000)],
            [new Allocation(Ana, 500), new Allocation(Bia, 500)],
            new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 12, 5), new TimeOnly(9, 0)),
            TimeZoneInfo.Utc, catchUp: false, Now, Ana, categoryId: groceries);
        session.Events.StartStream(template.Id, template.DomainEvents.ToArray());
        await session.SaveChangesAsync();

        await using var qs = Store.QuerySession();
        var organizer = Organizer(session, qs);
        var cluster = (await organizer.ListClustersAsync(household, new CategoryClusterFilter(ClusterScope.All))).Single();
        await Assert.That(cluster.Templates.Select(t => t.Id)).IsEquivalentTo([template.Id]);

        var result = await organizer.MoveAsync(
            household, cluster.Expenses.Select(e => e.Id).ToList(),
            [new TemplateRef(TemplateKind.Recurring, template.Id)], restaurants);

        await Assert.That(result.Moved).IsEqualTo(2);
        await Assert.That(result.Templates).IsEquivalentTo([new TemplatePrior(TemplateKind.Recurring, template.Id, groceries)]);
        await Assert.That((await qs.LoadAsync<RecurringExpenseDocument>(template.Id))!.CategoryId).IsEqualTo(restaurants);

        var restored = await organizer.UndoAsync(household, result.BatchId, restaurants, result.Templates);

        await Assert.That(restored).IsEqualTo(2);
        await Assert.That((await qs.LoadAsync<ExpenseReadModel>(categorized))!.CategoryId).IsEqualTo(groceries);
        await Assert.That((await qs.LoadAsync<ExpenseReadModel>(uncategorized))!.CategoryId).IsNull();
        await Assert.That((await qs.LoadAsync<RecurringExpenseDocument>(template.Id))!.CategoryId).IsEqualTo(groceries);
    }

    [Test]
    public async Task Renaming_keeps_money_and_category_and_undo_restores_each_description()
    {
        var (household, group, groceries, _) = await SeedAsync();
        await using var session = Store.LightweightSession();
        var sut = Commands(session);
        var april = await RecordAsync(sut, household, group, "EDP Abril 24", groceries);
        var may = await RecordAsync(sut, household, group, "Edp maio");
        var plain = await RecordAsync(sut, household, group, "EDP");
        var batch = Guid.NewGuid();

        var renamed = await sut.RenameAsync(household, [april, may, plain], " EDP ", batch);

        await Assert.That(renamed).IsEqualTo(2);
        var aprilModel = (await session.LoadAsync<ExpenseReadModel>(april))!;
        await Assert.That(aprilModel.Description).IsEqualTo("EDP");
        await Assert.That(aprilModel.CategoryId).IsEqualTo(groceries);
        await Assert.That(aprilModel.TotalCents).IsEqualTo(1000);

        // A rename made after the batch belongs to the person who made it.
        await sut.RenameAsync(household, [may], "Luz");
        var restored = await sut.UndoRenameBatchAsync(household, batch);

        await Assert.That(restored).IsEqualTo(1);
        await Assert.That((await session.LoadAsync<ExpenseReadModel>(april))!.Description).IsEqualTo("EDP Abril 24");
        await Assert.That((await session.LoadAsync<ExpenseReadModel>(may))!.Description).IsEqualTo("Luz");
        await Assert.That((await session.LoadAsync<ExpenseReadModel>(plain))!.Description).IsEqualTo("EDP");
    }

    [Test]
    public async Task Splitwise_fill_categorizes_the_import_and_undo_clears_only_what_it_still_decides()
    {
        var (household, _, groceries, restaurants) = await SeedAsync();
        var csv = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Splitwise", "casa-ficticia_2026-01-31_export.csv"));
        var groupId = await ImportWithoutCategoriesAsync(household, csv);

        await using var session = Store.LightweightSession();
        var commands = Commands(session);
        var fill = new CategoryFillService(session, commands, Categories(session));

        var preview = await fill.PreviewAsync(household, groupId, csv);
        await Assert.That(preview.Plan!.Unmatched.Count).IsEqualTo(0);
        var mapping = preview.Categories.ToDictionary(c => c.SplitwiseCategory, c => c.Default);
        await Assert.That(mapping["Mercado"]).IsEqualTo(new CategoryTarget.Existing(groceries));

        var result = await fill.ApplyAsync(household, groupId, csv, mapping);

        var market = await session.Query<ExpenseReadModel>()
            .Where(e => e.ExpenseGroupId == groupId && e.Description == "Mercado da semana").SingleAsync();
        var dinner = await session.Query<ExpenseReadModel>()
            .Where(e => e.ExpenseGroupId == groupId && e.Description == "Jantar de aniversário").SingleAsync();
        await Assert.That(market.CategoryId).IsEqualTo(groceries);
        await Assert.That(dinner.CategoryId).IsEqualTo(restaurants);

        // A change made after the fill belongs to the person who made it.
        await commands.CategorizeAsync(household, [dinner.Id], groceries);
        var cleared = await fill.UndoAsync(household, result.BatchId);

        await Assert.That(cleared).IsEqualTo(result.Categorized - 1);
        await Assert.That((await session.LoadAsync<ExpenseReadModel>(market.Id))!.CategoryId).IsNull();
        await Assert.That((await session.LoadAsync<ExpenseReadModel>(dinner.Id))!.CategoryId).IsEqualTo(groceries);
    }

    // Recreates an import made before categories existed: the same events, no category on them.
    private async Task<Guid> ImportWithoutCategoriesAsync(Guid household, string csv)
    {
        var plan = SplitwiseImportPlanner.Build(SplitwiseCsvParser.Parse(csv).File!).Plan!;
        var households = Substitute.For<IHouseholdQueries>();
        households.GetMembersAsync(household, Arg.Any<CancellationToken>()).Returns(
        [
            new HouseholdMemberDto(Ana, "Ana Lima", "Owner", null),
            new HouseholdMemberDto(Bia, "Bia Costa", "Member", null)
        ]);
        var services = new ServiceCollection();
        services.AddEventBus();
        await using var sp = services.BuildServiceProvider();
        await using var scope = sp.CreateAsyncScope();
        await using var session = Store.LightweightSession();
        var groupId = await new ExpenseImportService(
                session, households, scope.ServiceProvider.GetRequiredService<EventDispatchScope>(), new FakeTimeProvider(Now))
            .ImportAsync(household, $"Casa {Guid.NewGuid():N}", plan, [Ana, Bia]);

        var ids = await session.Query<ExpenseReadModel>().Where(e => e.ExpenseGroupId == groupId).Select(e => e.Id).ToListAsync();
        await Commands(session).CategorizeAsync(household, ids.ToList(), null);
        return groupId;
    }
}
