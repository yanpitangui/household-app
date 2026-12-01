using HouseholdApp.E2ETests.Infrastructure;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class GroupSummaryTests(PlaywrightFixture pw)
{
    [Test]
    public async Task Opening_the_summary_shows_the_group_total_and_who_paid()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Sum HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ctx, householdId);
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Hotel", "300");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Dinner", "80");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/Expenses/Groups/{groupId}");
        await page.ClickAsync(".group-summary > summary");
        var total = page.Locator("#group-summary-total");
        await total.WaitForAsync();

        await Assert.That(await total.InnerTextAsync()).Contains("R$ 380.00");
        await Assert.That(await page.Locator(".group-summary").InnerTextAsync()).Contains("paid R$ 380.00 · spent R$ 190.00");
        await Assert.That(await page.Locator(".group-summary").InnerTextAsync()).Contains("paid R$ 190.00 more");

        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
            await page.Locator(".group-summary").ScreenshotAsync(new() { Path = Path.Combine(dir, "group-summary.png") });
    }
}
