using HouseholdApp.E2ETests.Infrastructure;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class JustMeTests(PlaywrightFixture pw)
{
    [Test]
    public async Task Just_me_records_an_unsplit_expense_that_moves_no_balance_but_counts_in_reports()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Solo HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ctx, householdId);
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/record?group={groupId}");
        await page.FillAsync("input[name='Description']", "Feira");
        await page.FillMoneyAsync("input[data-money='Amount']", "80");
        await page.ClickAsync("#just-me-btn");
        await Assert.That(await page.GetAttributeAsync("#just-me-btn", "aria-pressed")).IsEqualTo("true");
        await Assert.That(await page.Locator("#split-summary-text").InnerTextAsync()).Contains("Only you");
        await page.RunAndWaitForNavigationAsync(() => page.ClickAsync("button[type='submit']:has-text('Record')"));

        var row = page.Locator(".expense-row-header:has-text('Feira')");
        await row.WaitForAsync();
        await Assert.That(await row.InnerTextAsync()).Contains("not split");
        await Assert.That(await page.Locator(".expenses-balance-card").CountAsync()).IsEqualTo(0);

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/reports?v=me");
        await Assert.That(await page.Locator("#report-total").InnerTextAsync()).Contains("80.00");
    }
}
