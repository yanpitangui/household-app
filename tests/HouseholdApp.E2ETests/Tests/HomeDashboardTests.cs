using HouseholdApp.E2ETests.Infrastructure;
using Microsoft.Playwright;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class HomeDashboardTests(PlaywrightFixture pw)
{
    [Test]
    public async Task Home_shows_live_lines_the_month_and_the_week_ahead_and_follows_changes()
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

        var taskTitle = $"Clean bathroom {Guid.NewGuid().ToString("N")[..6]}";
        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/tasks");
        await page.FillAsync("input[name='NewTitle']", taskTitle);
        await page.FillAsync("input[name='NewDueDate']", DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd"));
        await page.ClickAsync("button:has-text('+ Add Task')");
        await page.Locator($"text={taskTitle}").WaitForAsync();

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}");
        await page.Locator("[data-home='month']").WaitForAsync();

        await Assert.That(await expensesLine.InnerTextAsync()).Contains("Partner owes you R$ 50.00");
        await Assert.That(await page.Locator("[data-home='month']").InnerTextAsync()).Contains("R$ 100.00");
        await Assert.That(await page.Locator("[data-home='agenda']").InnerTextAsync()).Contains(taskTitle);

        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
            await page.ScreenshotAsync(new() { Path = Path.Combine(dir, "home.png"), FullPage = true });
    }
}
