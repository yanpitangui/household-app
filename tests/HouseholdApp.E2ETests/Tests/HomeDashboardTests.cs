using HouseholdApp.E2ETests.Infrastructure;
using Microsoft.Playwright;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class HomeDashboardTests(PlaywrightFixture pw)
{
    [Test]
    public async Task Home_expenses_line_follows_new_expenses()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Home HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ctx, householdId);
        var page = await ctx.NewTrackedPageAsync();

        // First visit caches the empty home.
        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}");
        var expensesLine = page.Locator("[data-home='expenses']");
        await Assert.That(await expensesLine.InnerTextAsync()).Contains("All settled");

        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Market", "100");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}");

        await Assert.That(await expensesLine.InnerTextAsync()).Contains("Partner owes you R$ 50.00");

        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
            await page.ScreenshotAsync(new() { Path = Path.Combine(dir, "home.png"), FullPage = true });
    }
}
