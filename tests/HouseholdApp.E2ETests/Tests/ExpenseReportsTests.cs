using HouseholdApp.E2ETests.Infrastructure;
using Microsoft.Playwright;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class ExpenseReportsTests(PlaywrightFixture pw)
{
    // Clicks just inside the end of bar <paramref name="index"/> of a horizontal bar chart.
    private static async Task ClickBarAsync(IPage page, string chartSelector, int index)
    {
        var chart = page.Locator(chartSelector);
        await chart.Locator("svg").WaitForAsync();
        await chart.ScrollIntoViewIfNeededAsync();
        var point = await chart.EvaluateAsync<double[]>("""
            (el, i) => {
                const c = echarts.getInstanceByDom(el);
                const [x, y] = c.convertToPixel({ seriesIndex: 0 }, [c.getOption().series[0].data[i].value, i]);
                const box = el.getBoundingClientRect();
                return [box.left + x - 6, box.top + y];
            }
            """, index);
        await page.Mouse.ClickAsync((float)point[0], (float)point[1]);
    }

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

        // The only category bar is "No category".
        await ClickBarAsync(page, "#report-cat-title + .report-chart", 0);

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

    [Test]
    public async Task By_type_lists_installments_and_commitments_show_the_plan_ahead()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Rep HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        // 4 x R$ 100 from today: the first is recorded now, three stay ahead.
        await InstallmentPlansTests.RecordPlanAsync(page, pw.AppUrl, householdId, groupId, "Sofa", "400", 4, today);

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/reports");
        await ClickBarAsync(page, "#report-type-title + .report-chart", 0);
        var drill = page.Locator("#report-expenses");
        await drill.WaitForAsync();
        await Assert.That(await drill.InnerTextAsync()).Contains("Installments").And.Contains("Sofa");

        await page.RunAndWaitForNavigationAsync(() => page.ClickAsync(".report-link"));
        var plans = page.Locator("#commitment-plans");
        await Assert.That(await plans.InnerTextAsync()).Contains("Sofa").And.Contains("1/4").And.Contains("R$ 300.00 left");
        await Assert.That(await page.Locator("#commitments-next12").InnerTextAsync()).Contains("300.00");
        await Assert.That(await page.Locator("#commitments-payoff").InnerTextAsync()).Contains("Sofa ends");
        await Assert.That(await page.Locator("#commitments-free-from").IsVisibleAsync()).IsTrue();
        await Assert.That(await page.Locator("#commitments-kinds").IsVisibleAsync()).IsTrue();

        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
        {
            await page.WaitForTimeoutAsync(800); // let the bars finish growing
            await page.ScreenshotAsync(new() { Path = Path.Combine(dir, "commitments.png"), FullPage = true });
        }
    }

    [Test]
    public async Task Insights_rank_repeated_descriptions_and_reports_export_csv()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Rep HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "IFOOD", "40");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "iFood!", "35");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Market", "20");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/reports");
        var download = await page.RunAndWaitForDownloadAsync(() => page.ClickAsync("a:has-text('Export CSV')"));
        var bytes = await File.ReadAllBytesAsync((await download.PathAsync())!);
        await Assert.That(bytes.Take(3).SequenceEqual(new byte[] { 0xEF, 0xBB, 0xBF })).IsTrue(); // UTF-8 BOM for Excel
        var csv = System.Text.Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        await Assert.That(csv).StartsWith("Date,Description,Category,Group,Type,Total,My share,Paid by");
        await Assert.That(csv).Contains("Market,,Home,One-off,20.00,20.00,Test User");

        await page.RunAndWaitForNavigationAsync(() => page.ClickAsync(".report-tabs a:has-text('Insights')"));
        var top = page.Locator("#insight-top tbody tr").First;
        await Assert.That(await top.InnerTextAsync()).Contains("×2").And.Contains("R$ 75.00");
        await page.Locator("#insight-calendar-title + .report-chart svg").WaitForAsync();
        await Assert.That(await page.Locator("#insight-no-spend").InnerTextAsync()).Contains("no-spend days so far");

        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
        {
            await page.WaitForTimeoutAsync(800);
            await page.ScreenshotAsync(new() { Path = Path.Combine(dir, "insights.png"), FullPage = true });
        }
    }

    [Test]
    public async Task Insights_show_the_balance_between_members_and_who_paid_for_what()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Rep HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ctx, householdId);
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Dinner", "100");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/insights");

        await Assert.That(await page.Locator("#insight-balance-summary").InnerTextAsync()).Contains("You're owed R$ 50.00");
        var fronting = page.Locator("#insight-fronting");
        await Assert.That(await fronting.InnerTextAsync()).Contains("You paid for").And.Contains("Dinner").And.Contains("Never settled");
        await page.Locator("#insight-flow-title + .report-chart svg").WaitForAsync();
        await page.Locator("#insight-tree-title + .report-chart svg").WaitForAsync();

        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
        {
            await page.WaitForTimeoutAsync(800);
            await page.ScreenshotAsync(new() { Path = Path.Combine(dir, "insights-members.png"), FullPage = true });
        }
    }

    [Test]
    public async Task Year_in_review_opens_from_the_year_report()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Rep HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ctx, householdId);
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Market", "120");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "MARKET!", "30");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/reports?g=year");
        await page.RunAndWaitForNavigationAsync(() => page.ClickAsync("#year-review-link"));

        await Assert.That(await page.Locator("#year-total").InnerTextAsync()).Contains("R$ 150.00");
        await page.Locator(".report-chart svg").First.WaitForAsync();
        await Assert.That(await page.Locator("#year-biggest").InnerTextAsync()).Contains("Market");
        await Assert.That(await page.Locator("body").InnerTextAsync()).Contains("paid R$ 75.00 more");

        if (Environment.GetEnvironmentVariable("E2E_SCREENSHOT_DIR") is { Length: > 0 } dir)
        {
            await page.WaitForTimeoutAsync(600);
            await page.ScreenshotAsync(new() { Path = Path.Combine(dir, "year.png"), FullPage = true });
        }
    }
}
