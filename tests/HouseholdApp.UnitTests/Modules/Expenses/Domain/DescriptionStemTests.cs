using HouseholdApp.Application.Modules.Expenses.Domain;

namespace HouseholdApp.UnitTests.Modules.Expenses.Domain;

public sealed class DescriptionStemTests
{
    [Test]
    [Arguments("EDP Abril 24", "edp")]
    [Arguments("Edp fevereiro 2024", "edp")]
    [Arguments("Edp janeiro", "edp")]
    [Arguments("Edp out 25", "edp")]
    [Arguments("EDP set/24", "edp")]
    [Arguments("Rent Sep", "rent")]
    [Arguments("Faxina", "faxina")]
    [Arguments("Faxina 03/10", "faxina")]
    [Arguments("Faxina 06.06", "faxina")]
    [Arguments("Banho fred 21/06", "banhofred")]
    [Arguments("Pet Love", "petlove")]
    [Arguments("Petlove", "petlove")]
    [Arguments("Ipva 1/6", "ipva")]
    [Arguments("Pagamento Lorrana (1/4)", "pagamentolorrana")]
    [Arguments("Parcela 36 Financiamento Fox", "financiamentofox")]
    [Arguments("2° parcela cortinas", "cortinas")]
    [Arguments("2ª parcela cortinas", "cortinas")]
    [Arguments("Rent March", "rent")]
    [Arguments("2024", "2024")]
    [Arguments("", "")]
    public async Task Drops_dates_numbers_months_and_installment_words(string description, string stem) =>
        await Assert.That(DescriptionStem.For(description)).IsEqualTo(stem);

    [Test]
    public async Task Keeps_words_that_tell_expenses_apart()
    {
        await Assert.That(DescriptionStem.For("Banho fred")).IsNotEqualTo(DescriptionStem.For("Ração fred"));
        await Assert.That(DescriptionStem.For("Condomínio julho")).IsEqualTo("condominio");
    }
}
