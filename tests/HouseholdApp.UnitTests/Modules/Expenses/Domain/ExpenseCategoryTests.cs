using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Shared.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Domain;

public sealed class ExpenseCategoryTests
{
    private static readonly Guid Household = Guid.NewGuid();
    private static readonly Guid Ana = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Test]
    public async Task Categorize_returns_an_event_with_the_new_category_and_batch()
    {
        var expenseId = Guid.NewGuid();
        var category = Guid.NewGuid();
        var batch = Guid.NewGuid();

        var e = Expense.Categorize(expenseId, Household, null, isVoided: false, category, Now, Ana, batch);

        await Assert.That(e).IsNotNull();
        await Assert.That(e!.ExpenseId).IsEqualTo(expenseId);
        await Assert.That(e.CategoryId).IsEqualTo(category);
        await Assert.That(e.BatchId).IsEqualTo(batch);
    }

    [Test]
    public async Task Categorize_remembers_the_category_it_replaces()
    {
        var before = Guid.NewGuid();
        var e = Expense.Categorize(Guid.NewGuid(), Household, before, isVoided: false, Guid.NewGuid(), Now, Ana);
        await Assert.That(e!.PreviousCategoryId).IsEqualTo(before);
    }

    [Test]
    public async Task Rename_trims_and_remembers_the_old_description()
    {
        var e = Expense.Rename(Guid.NewGuid(), Household, "Faxina 03/10", isVoided: false, "  Faxina ", Now, Ana);
        await Assert.That(e!.Description).IsEqualTo("Faxina");
        await Assert.That(e.PreviousDescription).IsEqualTo("Faxina 03/10");
        await Assert.That(Expense.Rename(Guid.NewGuid(), Household, "Faxina", false, "Faxina", Now, Ana)).IsNull();
        await Assert.That(() => Expense.Rename(Guid.NewGuid(), Household, "Faxina", false, " ", Now, Ana))
            .Throws<DomainRuleException>();
    }

    [Test]
    public async Task Categorize_into_the_current_category_is_a_no_op()
    {
        var category = Guid.NewGuid();
        var e = Expense.Categorize(Guid.NewGuid(), Household, category, isVoided: false, category, Now, Ana);
        await Assert.That(e).IsNull();
    }

    [Test]
    public async Task Categorize_a_voided_expense_is_rejected()
    {
        await Assert.That(() => Expense.Categorize(Guid.NewGuid(), Household, null, isVoided: true, Guid.NewGuid(), Now, Ana))
            .Throws<DomainRuleException>();
    }

    [Test]
    public async Task Replaying_categorized_sets_the_aggregate_category()
    {
        var expense = Expense.Record(Household, Guid.NewGuid(), "Mercado", Now,
            [new FundingSource(Ana, 1000)], [new Allocation(Ana, 1000)], Now, Ana);
        var category = Guid.NewGuid();

        expense.Apply(Expense.Categorize(expense.Id, Household, null, false, category, Now, Ana)!);

        await Assert.That(expense.CategoryId).IsEqualTo(category);
    }

    [Test]
    public async Task Record_carries_the_category_on_the_event()
    {
        var category = Guid.NewGuid();
        var expense = Expense.Record(Household, Guid.NewGuid(), "Mercado", Now,
            [new FundingSource(Ana, 1000)], [new Allocation(Ana, 1000)], Now, Ana, categoryId: category);

        await Assert.That(((ExpenseRecorded)expense.DomainEvents.Single()).CategoryId).IsEqualTo(category);
    }

    [Test]
    public async Task Default_ids_are_stable_per_household_and_key()
    {
        var other = Guid.NewGuid();
        await Assert.That(ExpenseCategory.DefaultId(Household, "groceries")).IsEqualTo(ExpenseCategory.DefaultId(Household, "groceries"));
        await Assert.That(ExpenseCategory.DefaultId(Household, "groceries")).IsNotEqualTo(ExpenseCategory.DefaultId(Household, "pets"));
        await Assert.That(ExpenseCategory.DefaultId(Household, "groceries")).IsNotEqualTo(ExpenseCategory.DefaultId(other, "groceries"));
    }

    [Test]
    [Arguments("")]
    [Arguments("   ")]
    public async Task Blank_names_are_rejected(string name)
    {
        await Assert.That(() => ExpenseCategory.NormalizeName(name)).Throws<DomainRuleException>();
    }

    [Test]
    public async Task Recurring_template_passes_its_category_to_the_expenses_it_creates()
    {
        var category = Guid.NewGuid();
        var template = RecurringExpense.Create(
            Household, Guid.NewGuid(), "Netflix", [new FundingSource(Ana, 5590)], [new Allocation(Ana, 5590)],
            new RecurrenceSchedule(RecurrenceFrequency.Monthly, new DateOnly(2026, 12, 5), new TimeOnly(12, 0)),
            TimeZoneInfo.Utc, catchUp: false, Now, Ana, categoryId: category);

        var expense = template.BuildExpense(new DateOnly(2026, 12, 5), Now, coveredByCreatedEvent: false);

        await Assert.That(expense.CategoryId).IsEqualTo(category);
    }

    [Test]
    public async Task Installment_plan_passes_its_category_to_installments_and_the_payoff()
    {
        var category = Guid.NewGuid();
        var plan = InstallmentPlan.Create(
            Household, Guid.NewGuid(), "Sofá", Ana, 300000, 0, 3, new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 1),
            [new Allocation(Ana, 300000)], new DateOnly(2026, 12, 1), Now, Ana, categoryId: category);

        var installment = plan.BuildInstallment(1, Now, coveredByPlanEvent: false);
        var payoff = plan.PayEarly(2, 200000, "Sofá (payoff)", new DateOnly(2026, 12, 1), Now, Ana);

        await Assert.That(installment.CategoryId).IsEqualTo(category);
        await Assert.That(payoff.CategoryId).IsEqualTo(category);
    }
}

public sealed class DescriptionKeyTests
{
    [Test]
    [Arguments("Pão de Açúcar", "pao de acucar")]
    [Arguments("  pão-de-açúcar ", "pao de acucar")]
    [Arguments("IFOOD", "ifood")]
    [Arguments("Uber   *trip", "uber trip")]
    [Arguments("", "")]
    public async Task Normalizes_case_accents_punctuation_and_spaces(string input, string expected)
    {
        await Assert.That(DescriptionKey.For(input)).IsEqualTo(expected);
    }
}
