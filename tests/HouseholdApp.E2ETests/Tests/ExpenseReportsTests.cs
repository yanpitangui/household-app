using HouseholdApp.E2ETests.Infrastructure;
using Microsoft.Playwright;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class ExpenseReportsTests(PlaywrightFixture pw)
{
    [Test]
    public async Task Report_shows_the_month_total_and_a_category_bar_lists_its_expenses()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Rep HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Market", "120");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Pharmacy", "30");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        await page.RunAndWaitForNavigationAsync(() => page.ClickAsync("a.expenses-secondary-link:has-text('Reports')"));

        await Assert.That(await page.Locator("#report-total").InnerTextAsync()).Contains("150.00");
        var categoryChart = page.Locator("#report-cat-title + .report-chart");
        await categoryChart.Locator("svg").WaitForAsync();
        await categoryChart.ScrollIntoViewIfNeededAsync();

        // The only category bar is "No category"; click inside it at its end.
        var point = await page.EvaluateAsync<double[]>("""
            () => {
                const el = document.querySelector('#report-cat-title + .report-chart');
                const chart = echarts.getInstanceByDom(el);
                const [x, y] = chart.convertToPixel({ seriesIndex: 0 }, [chart.getOption().series[0].data[0].value, 0]);
                const box = el.getBoundingClientRect();
                return [box.left + x - 6, box.top + y];
            }
            """);
        await page.Mouse.ClickAsync((float)point[0], (float)point[1]);

        var drill = page.Locator("#report-expenses");
        await drill.WaitForAsync();
        await Assert.That(await drill.Locator(".report-expense").CountAsync()).IsEqualTo(2);
        await Assert.That(await drill.Locator(".report-expense").First.InnerTextAsync()).Contains("Market");

        // Set E2E_SCREENSHOT_DIR to look at the rendered charts.
        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
            await page.ScreenshotAsync(new() { Path = Path.Combine(dir, "reports.png"), FullPage = true });
    }

    [Test]
    public async Task Me_view_counts_only_my_share()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Rep HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ctx, householdId);
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Dinner", "100");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/reports?v=me");

        await Assert.That(await page.Locator("#report-total").InnerTextAsync()).Contains("50.00");
        await Assert.That(await page.Locator(".report-members").InnerTextAsync()).Contains("paid R$ 100.00");
    }
}
