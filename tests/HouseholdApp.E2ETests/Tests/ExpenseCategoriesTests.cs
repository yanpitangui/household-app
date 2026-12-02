using HouseholdApp.E2ETests.Infrastructure;
using Microsoft.Playwright;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
public class ExpenseCategoriesTests(PlaywrightFixture pw)
{
    // Picks through the app's custom dropdown (site.js hides the native select), as a person would.
    private static async Task PickAsync(ILocator scope, string name)
    {
        var wrapper = scope.Locator(".app-select").First;
        await wrapper.Locator(".app-select-toggle").ClickAsync();
        await wrapper.Locator($".app-select-item:has-text('{name}')").First.ClickAsync();
    }

    private static ILocator Row(IPage page, string description) =>
        page.Locator($".expense-row-wrap:has(.expense-row-header:has-text('{description}'))");

    [Test]
    public async Task Recorded_category_shows_on_the_row_and_can_be_changed_in_place()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Cat HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/record?group={groupId}");
        // The description's category suggestion answers after the pick, as on a slow connection: the pick must win.
        var suggestion = page.WaitForResponseAsync(r => r.Url.Contains("handler=SuggestCategory"));
        await page.FillAsync("input[name='Description']", "Weekly market");
        await page.FillMoneyAsync("input[data-money='Amount']", "80");
        await PickAsync(page.Locator("#panel-a"), "Groceries");
        await suggestion;
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("button[type='submit']:has-text('Record')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url, groupId) });

        var row = Row(page, "Weekly market");
        await Assert.That(await row.Locator(".expense-row-icon").InnerTextAsync()).IsEqualTo("🛒");

        await row.Locator(".expense-row-header").ClickAsync();
        await row.Locator(".category-chip-button").ClickAsync();
        await PickAsync(row.Locator(".expense-category-field"), "Restaurants");
        await row.Locator(".category-chip-button:has-text('Restaurants')").WaitForAsync();
        await Assert.That(await row.Locator(".expense-row-icon").InnerTextAsync()).IsEqualTo("🍽️");

        await page.ReloadAsync();
        await Assert.That(await Row(page, "Weekly market").Locator(".expense-row-icon").InnerTextAsync()).IsEqualTo("🍽️");
    }

    [Test]
    public async Task A_description_recorded_before_is_suggested_with_its_category()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Cat HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/record?group={groupId}");
        await page.FillAsync("input[name='Description']", "Faxina");
        await page.FillMoneyAsync("input[data-money='Amount']", "150");
        await PickAsync(page.Locator("#panel-a"), "Groceries");
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("button[type='submit']:has-text('Record')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url, groupId) });

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/record?group={groupId}");
        await page.Locator("input[name='Description']").PressSequentiallyAsync("fax");
        await page.Locator("#desc-suggestions .desc-suggestion:has-text('Faxina')").ClickAsync();

        await Assert.That(await page.InputValueAsync("input[name='Description']")).IsEqualTo("Faxina");
        await Assert.That(await page.Locator("select[data-category-picker] + .app-select .app-select-label").InnerTextAsync()).Contains("Groceries");
    }

    [Test]
    public async Task Categories_can_be_added_renamed_and_archived()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Cat HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewPageAsync();

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/categories");
        await page.FillAsync("form[action*='handler=Create'] input[name='name']", "Subscriptions");
        await page.RunAndWaitForNavigationAsync(() => page.ClickAsync("button:has-text('Add')"));
        await Assert.That(await page.Locator(".category-list input[value='Subscriptions']").CountAsync()).IsEqualTo(1);

        var groceries = page.Locator(".category-row:has(input[placeholder='Groceries'])");
        await groceries.Locator("input[name='name']").FillAsync("Farmers market");
        await page.RunAndWaitForNavigationAsync(() => groceries.Locator("button:has-text('Save')").ClickAsync());
        await Assert.That(await page.Locator(".category-list input[value='Farmers market']").CountAsync()).IsEqualTo(1);

        var pets = page.Locator(".category-row:has(input[placeholder='Pets'])");
        await page.RunAndWaitForNavigationAsync(() => pets.Locator("button:has-text('Archive')").ClickAsync());
        await Assert.That(await page.Locator("details summary").InnerTextAsync()).Contains("Archived (1)");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/record");
        var picker = page.Locator("select[name='CategoryId']");
        await Assert.That(await picker.Locator("option:has-text('Farmers market')").CountAsync()).IsEqualTo(1);
        await Assert.That(await picker.Locator("option:has-text('Subscriptions')").CountAsync()).IsEqualTo(1);
        await Assert.That(await picker.Locator("option:has-text('Pets')").CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task Bulk_categorize_moves_similar_descriptions_together_and_undo_puts_them_back()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Cat HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        // Different spellings of one thing: a date and casing don't split the row.
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "IFOOD", "35");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "iFood 12/10", "40");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        await page.RunAndWaitForNavigationAsync(() => page.ClickAsync(".uncategorized-hint:has-text('2 expenses without a category')"));

        var row = page.Locator(".uncategorized-row:has-text('×2')").First;
        await PickAsync(row, "Restaurants");
        var moved = page.Locator(".categorize-moved");
        await moved.WaitForAsync();
        await Assert.That(await moved.InnerTextAsync()).Contains("Moved 2 to");
        await Assert.That(await page.Locator("#uncategorized-count").InnerTextAsync()).Contains("0 without a category");

        await page.RunAndWaitForNavigationAsync(() => moved.Locator("button:has-text('Undo')").ClickAsync());
        await Assert.That(await page.Locator("#uncategorized-count").InnerTextAsync()).Contains("2 without a category");
        await Assert.That(await page.Locator(".uncategorized-row:has-text('×2')").CountAsync()).IsEqualTo(1);
    }

    [Test]
    public async Task Bulk_rename_gives_a_row_one_spelling()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Cat HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var groupId = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "Faxina 03/10", "150");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, groupId, "faxina 17/10", "150");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/categorize");
        var row = page.Locator(".uncategorized-row:has-text('×2')").First;
        await row.Locator("input[name='description']").FillAsync("Faxina");
        await row.Locator("button:has-text('Rename')").ClickAsync();
        await page.Locator(".categorize-moved:has-text('Renamed 2')").WaitForAsync();

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/{groupId}");
        await Assert.That(await page.Locator(".expense-row-header:has-text('Faxina')").CountAsync()).IsEqualTo(2);
        await Assert.That(await page.Locator(".expense-row-header:has-text('03/10')").CountAsync()).IsEqualTo(0);
    }
}
