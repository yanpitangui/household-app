using HouseholdApp.E2ETests.Infrastructure;
using Microsoft.Playwright;

namespace HouseholdApp.E2ETests.Tests;

[ClassDataSource<PlaywrightFixture>(Shared = SharedType.PerClass)]
[Category(Shards.Second)]
public class ExpenseGroupsTests(PlaywrightFixture pw)
{
    [Test]
    public async Task Household_settle_splits_a_partial_payment_across_groups()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);

        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        var home = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");     // partner owes 100
        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, home, "Groceries", "60"); // owner owes 30

        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/settle");
        await Assert.That(await partnerPage.Locator("input[name='Amount']").InputValueAsync()).IsEqualTo("70.00");
        await partnerPage.FillMoneyAsync("input[data-money='Amount']", "40");
        await partnerPage.Locator(".settle-breakdown-summary:has-text('30.00')").WaitForAsync();
        await Assert.That(await partnerPage.Locator(".settle-breakdown-row").CountAsync()).IsEqualTo(2);

        await partnerPage.RunAndWaitForNavigationAsync(
            () => partnerPage.ClickAsync("button[type='submit']:has-text('Record Settlement')"),
            new() { UrlString = $"**/h/{householdId}/expenses" });

        var tripCard = partnerPage.Locator($"#group-{trip:N}");
        await Assert.That(await tripCard.InnerTextAsync()).Contains("you owe").And.Contains("30.00");
        await Assert.That(await partnerPage.Locator($"#group-{home:N}").InnerTextAsync()).Contains("settled up");
    }

    [Test]
    public async Task Three_members_see_their_own_balances_and_a_settle_leaves_the_third_untouched()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        await using var thirdCtx = await pw.AddMemberAsync(ownerCtx, householdId, E2EUser.Third);

        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Dinner", "90");  // partner and third owe owner 30
        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Taxi", "30");  // owner and third owe partner 10

        static ILocator Row(IPage page, string text) => page.Locator($".expenses-person-row:has-text('{text}')");

        await ownerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        await Assert.That(await Row(ownerPage, "Partner owes you").InnerTextAsync()).Contains("20.00");
        await Assert.That(await Row(ownerPage, "Third owes you").InnerTextAsync()).Contains("30.00");
        await Assert.That(await ownerPage.Locator($"#group-{trip:N}").InnerTextAsync()).Contains("you're owed").And.Contains("50.00");

        var thirdPage = await thirdCtx.NewTrackedPageAsync();
        await thirdPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        await Assert.That(await Row(thirdPage, "You owe Test").InnerTextAsync()).Contains("30.00");
        await Assert.That(await Row(thirdPage, "You owe Partner").InnerTextAsync()).Contains("10.00");
        await Assert.That(await thirdPage.Locator($"#group-{trip:N}").InnerTextAsync()).Contains("you owe").And.Contains("40.00");

        await Row(thirdPage, "You owe Test").Locator(".expenses-settle-with").ClickAsync();
        await Assert.That(await thirdPage.Locator("input[name='Amount']").InputValueAsync()).IsEqualTo("30.00");
        await thirdPage.RunAndWaitForNavigationAsync(
            () => thirdPage.ClickAsync("button[type='submit']:has-text('Record Settlement')"),
            new() { UrlString = $"**/h/{householdId}/expenses" });

        await Assert.That(await thirdPage.Locator(".expenses-person-row").CountAsync()).IsEqualTo(1);
        await Assert.That(await Row(thirdPage, "You owe Partner").InnerTextAsync()).Contains("10.00");
        await Assert.That(await thirdPage.Locator($"#group-{trip:N}").InnerTextAsync()).Contains("you owe").And.Contains("10.00");

        await ownerPage.ReloadAsync();
        await Assert.That(await ownerPage.Locator(".expenses-person-row").CountAsync()).IsEqualTo(1);
        await Assert.That(await Row(ownerPage, "Partner owes you").InnerTextAsync()).Contains("20.00");
    }

    [Test]
    public async Task Overpaying_a_household_settle_is_blocked()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");

        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/settle");
        await partnerPage.FillMoneyAsync("input[data-money='Amount']", "150");
        await partnerPage.Locator(".settle-breakdown-error").WaitForAsync();
        await partnerPage.ClickAsync("button[type='submit']:has-text('Record Settlement')");

        await partnerPage.Locator(".field-error:has-text('To pay extra')").WaitForAsync();
        await Assert.That(partnerPage.Url).Contains("/settle", StringComparison.OrdinalIgnoreCase);
    }

    [Test]
    public async Task Deleting_a_group_can_be_undone_from_the_flash()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var trip = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");

        await page.ClickAsync("summary[aria-label='More actions']");
        await page.ClickAsync("button:has-text('Delete group')");
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("#confirm-ok"),
            new() { UrlString = $"**/h/{householdId}/expenses" });
        await Assert.That(await page.Locator($"#group-{trip:N}").CountAsync()).IsEqualTo(0);

        await page.ClickAsync(".toast-action-btn:has-text('Undo')");
        await page.Locator($"#group-{trip:N}").WaitForAsync();
    }

    [Test]
    public async Task Deleted_group_can_be_restored_from_activity()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var trip = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");
        await page.ClickAsync("summary[aria-label='More actions']");
        await page.ClickAsync("button:has-text('Delete group')");
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("#confirm-ok"),
            new() { UrlString = $"**/h/{householdId}/expenses" });

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/activity");
        await Assert.That(await page.Locator(".activity-row:has-text('Hotel')").CountAsync()).IsEqualTo(0);
        await page.ClickAsync(".activity-restore-btn");
        await page.Locator(".activity-row:has-text('restored the group')").WaitForAsync();
        await Assert.That(await page.Locator(".activity-row:has-text('Hotel')").CountAsync()).IsEqualTo(1);
        await Assert.That(await page.Locator(".activity-restore-btn").CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task Partner_sees_a_group_card_update_live()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");

        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        await partnerPage.WaitForFirstSseRenderAsync();

        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");

        await partnerPage.Locator($"#group-{trip:N} .expenses-group-card-balance.owe")
            .WaitForAsync(new LocatorWaitForOptions { Timeout = 10_000 });
        await Assert.That(await partnerPage.Locator($"#group-{trip:N}").InnerTextAsync()).Contains("100.00");
    }

    [Test]
    public async Task Home_lists_group_expenses_with_a_chip_until_the_group_is_deleted()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var trip = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        var row = page.Locator(".expense-row-header:has-text('Hotel')");
        await row.WaitForAsync();
        await Assert.That(await row.InnerTextAsync()).Contains("Trip");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/{trip}");
        await page.ClickAsync("summary[aria-label='More actions']");
        await page.ClickAsync("button:has-text('Delete group')");
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("#confirm-ok"),
            new() { UrlString = $"**/h/{householdId}/expenses" });
        await Assert.That(await page.Locator(".expense-row-header:has-text('Hotel')").CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task Household_settle_shows_once_on_home_with_the_cash_amount()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        var home = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");
        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, home, "Groceries", "60");

        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/settle");
        await partnerPage.FillMoneyAsync("input[data-money='Amount']", "40");
        await partnerPage.Locator(".settle-breakdown-summary:has-text('30.00')").WaitForAsync();
        await partnerPage.RunAndWaitForNavigationAsync(
            () => partnerPage.ClickAsync("button[type='submit']:has-text('Record Settlement')"),
            new() { UrlString = $"**/h/{householdId}/expenses" });

        var payments = partnerPage.Locator(".payment-row");
        await payments.First.WaitForAsync();
        await Assert.That(await payments.CountAsync()).IsEqualTo(1);
        await Assert.That(await payments.First.InnerTextAsync()).Contains("40.00");
    }

    [Test]
    public async Task Group_timeline_collapses_at_the_settled_up_point_and_loads_older_on_demand()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Dinner", "100");

        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/settle?group={trip}");
        await partnerPage.Locator("input[data-money='Amount']").WaitForAsync();
        await partnerPage.RunAndWaitForNavigationAsync(
            () => partnerPage.ClickAsync("button[type='submit']:has-text('Record Settlement')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url, trip) });

        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Lunch", "40");

        await Assert.That(await ownerPage.Locator(".expense-row-header:has-text('Lunch')").CountAsync()).IsEqualTo(1);
        await Assert.That(await ownerPage.Locator(".expense-row-header:has-text('Dinner')").CountAsync()).IsEqualTo(0);
        await Assert.That(await ownerPage.Locator(".payment-row").CountAsync()).IsEqualTo(1);

        await ownerPage.ClickAsync("#expenses-show-older");
        await ownerPage.Locator(".expense-row-header:has-text('Dinner')").WaitForAsync();
        await ownerPage.Locator(".payment-row").WaitForAsync();
        await ownerPage.Locator("button#expenses-show-older").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });
    }

    [Test]
    public async Task Expanded_row_shows_when_it_was_added()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var trip = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");

        await page.Locator(".expense-row-header:has-text('Hotel')").ClickAsync();
        var added = page.Locator(".expense-breakdown-recorded");
        await added.WaitForAsync();
        await Assert.That(await added.InnerTextAsync()).StartsWith("Added");
    }

    [Test]
    public async Task Live_updates_reset_the_loaded_older_entries_and_the_show_earlier_button()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Dinner", "100");

        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/settle?group={trip}");
        await partnerPage.Locator("input[data-money='Amount']").WaitForAsync();
        await partnerPage.RunAndWaitForNavigationAsync(
            () => partnerPage.ClickAsync("button[type='submit']:has-text('Record Settlement')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url, trip) });

        await ownerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Lunch", "40");
        await ownerPage.ClickAsync("button#expenses-show-older");
        await ownerPage.Locator(".expense-row-header:has-text('Dinner')").WaitForAsync();
        await ownerPage.Locator("button#expenses-show-older").WaitForAsync(new LocatorWaitForOptions { State = WaitForSelectorState.Detached });

        // The partner's expense lands in Recent over SSE: the older rows loaded here are cleared and the button is back.
        await partnerPage.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Snack", "20");
        await ownerPage.Locator(".expense-row-header:has-text('Snack')").WaitForAsync();
        await ownerPage.Locator("button#expenses-show-older").WaitForAsync();
        await Assert.That(await ownerPage.Locator(".expense-row-header:has-text('Dinner')").CountAsync()).IsEqualTo(0);

        await ownerPage.ClickAsync("button#expenses-show-older");
        await ownerPage.Locator(".expense-row-header:has-text('Dinner')").WaitForAsync();
        await Assert.That(await ownerPage.Locator(".expense-row-header:has-text('Dinner')").CountAsync()).IsEqualTo(1);
    }

    [Test]
    public async Task Members_who_cannot_manage_see_neither_the_delete_menu_nor_restore()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Home");

        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/{trip}");
        await partnerPage.Locator(".page-heading").WaitForAsync();
        await Assert.That(await partnerPage.Locator("summary[aria-label='More actions']").CountAsync()).IsEqualTo(0);
        await Assert.That(await ownerPage.Locator("summary[aria-label='More actions']").CountAsync()).IsEqualTo(1);

        await ownerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/{trip}");
        await ownerPage.ClickAsync("summary[aria-label='More actions']");
        await ownerPage.ClickAsync("button:has-text('Delete group')");
        await ownerPage.RunAndWaitForNavigationAsync(
            () => ownerPage.ClickAsync("#confirm-ok"),
            new() { UrlString = $"**/h/{householdId}/expenses" });

        await ownerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/activity");
        await Assert.That(await ownerPage.Locator(".activity-restore-btn").CountAsync()).IsEqualTo(1);
        await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/activity");
        await partnerPage.Locator(".activity-row:has-text('Trip')").First.WaitForAsync();
        await Assert.That(await partnerPage.Locator(".activity-restore-btn").CountAsync()).IsEqualTo(0);
    }

    [Test]
    public async Task Activity_expense_row_opens_its_sheet_and_voiding_there_returns_to_activity()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var home = await page.CreateGroupAsync(pw.AppUrl, householdId, "Home");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, home, "Groceries", "80");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/activity");
        var row = page.Locator(".activity-row:has-text('Groceries')");
        await Assert.That(await row.InnerTextAsync()).Contains("Home").And.Contains("80.00");
        await row.Locator(".activity-link").ClickAsync();
        var sheet = page.Locator("#expense-sheet[open]");
        await sheet.Locator(".expense-breakdown-entry").First.WaitForAsync();
        await Assert.That(await sheet.InnerTextAsync()).Contains("Test User").And.Contains("80.00");

        await sheet.Locator("button:has-text('Void')").ClickAsync();
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("#confirm-ok"),
            new() { UrlString = $"**/h/{householdId}/expenses/activity" });
        await page.Locator(".activity-row.activity-tone-removed:has-text('Groceries')").WaitForAsync();
    }

    [Test]
    public async Task Activity_expense_sheet_of_another_household_shows_nothing()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var otherHousehold = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();
        var otherGroup = await page.CreateGroupAsync(pw.AppUrl, otherHousehold, "Secret");
        await page.RecordEqualSplitAsync(pw.AppUrl, otherHousehold, otherGroup, "Hidden", "50");
        await page.GotoAsync($"{pw.AppUrl}/h/{otherHousehold}/expenses/activity");
        var sheetUrl = await page.Locator(".activity-row:has-text('Hidden') .activity-link").GetAttributeAsync("hx-get");
        var expenseId = sheetUrl!.Split("expenseId=")[1];

        var response = await page.APIRequest.GetAsync(
            $"{pw.AppUrl}/h/{householdId}/expenses/activity?handler=Expense&expenseId={expenseId}");
        var body = await response.TextAsync();
        await Assert.That(body).Contains("no longer available").And.DoesNotContain("Hidden");
    }

    [Test]
    public async Task Import_page_links_back_to_the_expenses_home()
    {
        await using var ctx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ctx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ctx.NewTrackedPageAsync();

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/import");
        var back = page.Locator(".page-heading a");
        await Assert.That(await back.GetAttributeAsync("href")).IsEqualTo($"/h/{householdId}/expenses");
    }

    [Test]
    public async Task Group_created_with_an_icon_can_be_renamed_and_given_another_icon()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ownerCtx.NewTrackedPageAsync();

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/new");
        await page.FillAsync("input[name='Form.Name']", "Trip");
        await page.CheckAsync("input[name='Form.Icon'][value='✈️']");
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("button:has-text('+ Create')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url) });
        var trip = Guid.Parse(new Uri(page.Url).Segments[^1]);
        await Assert.That(await page.Locator(".page-heading").InnerTextAsync()).Contains("✈️ Trip");
        await page.RecordEqualSplitAsync(pw.AppUrl, householdId, trip, "Hotel", "200");

        await page.ClickAsync("summary[aria-label='More actions']");
        await page.ClickAsync("a:has-text('Edit group')");
        await Assert.That(await page.Locator("input[name='Form.Name']").InputValueAsync()).IsEqualTo("Trip");
        await page.FillAsync("input[name='Form.Name']", "Japan");
        await page.FillAsync("input[name='Form.IconOther']", "🗾");
        // The id-scoped IsGroupPage also matches the /edit URL, so the end-anchored form tells the saved redirect apart.
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("button[type='submit']:has-text('Save')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url) && url.Contains(trip.ToString()) });
        await Assert.That(await page.Locator(".page-heading").InnerTextAsync()).Contains("🗾 Japan");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses");
        await Assert.That(await page.Locator($"#group-{trip:N}").InnerTextAsync()).Contains("🗾").And.Contains("Japan");
        await Assert.That(await page.Locator(".expense-row-wrap:has-text('Hotel') .expense-group-chip").InnerTextAsync())
            .Contains("🗾 Japan");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/activity");
        await page.Locator(".activity-row:has-text('renamed the group')").WaitForAsync();
        await Assert.That(await page.Locator(".activity-row:has-text('renamed the group')").InnerTextAsync())
            .Contains("Japan").And.Contains("was 'Trip'");
        await Assert.That(await page.Locator(".activity-row:has-text('Hotel')").InnerTextAsync()).Contains("Japan");
    }

    [Test]
    public async Task Picking_a_quick_pick_clears_the_other_emoji_field()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ownerCtx.NewTrackedPageAsync();
        var trip = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip");
        var editUrl = $"{pw.AppUrl}/h/{householdId}/expenses/groups/{trip}/edit";

        await page.GotoAsync(editUrl);
        await page.FillAsync("input[name='Form.IconOther']", "🗾");
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("button[type='submit']:has-text('Save')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url) && !url.EndsWith("/edit") });
        await Assert.That(await page.Locator(".page-heading").InnerTextAsync()).Contains("🗾 Trip");

        await page.GotoAsync(editUrl);
        await Assert.That(await page.Locator("input[name='Form.IconOther']").InputValueAsync()).IsEqualTo("🗾");
        await page.CheckAsync("input[name='Form.Icon'][value='🏠']");
        await Assert.That(await page.Locator("input[name='Form.IconOther']").InputValueAsync()).IsEmpty();
        await page.RunAndWaitForNavigationAsync(
            () => page.ClickAsync("button[type='submit']:has-text('Save')"),
            new() { UrlFunc = url => ExpensesPageHelpers.IsGroupPage(url) && !url.EndsWith("/edit") });
        await Assert.That(await page.Locator(".page-heading").InnerTextAsync()).Contains("🏠 Trip");
    }

    [Test]
    public async Task An_invalid_other_icon_is_rejected_by_the_server()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        var page = await ownerCtx.NewTrackedPageAsync();
        var trip = await page.CreateGroupAsync(pw.AppUrl, householdId, "Trip");

        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/{trip}/edit");
        // Removing the pattern skips the browser check so the post reaches the server.
        await page.EvalOnSelectorAsync("input[name='Form.IconOther']", "el => el.removeAttribute('pattern')");
        await page.FillAsync("input[name='Form.IconOther']", "ab");
        await page.ClickAsync("button[type='submit']:has-text('Save')");

        await page.Locator(".field-error:has-text('Use a single emoji.')").WaitForAsync();
        await page.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/{trip}");
        await Assert.That(await page.Locator(".page-heading").InnerTextAsync()).Contains("💳 Trip");
    }

    [Test]
    public async Task Members_who_cannot_manage_cannot_open_the_edit_page()
    {
        await using var ownerCtx = await pw.NewAuthenticatedContextAsync();
        var householdId = await pw.CreateHouseholdAsync(ownerCtx, $"Exp HH {Guid.NewGuid().ToString("N")[..8]}");
        await using var partnerCtx = await pw.AddPartnerAsync(ownerCtx, householdId);
        var ownerPage = await ownerCtx.NewTrackedPageAsync();
        var trip = await ownerPage.CreateGroupAsync(pw.AppUrl, householdId, "Trip");

        var partnerPage = await partnerCtx.NewTrackedPageAsync();
        var response = await partnerPage.GotoAsync($"{pw.AppUrl}/h/{householdId}/expenses/groups/{trip}/edit");

        await Assert.That(response!.Status).IsEqualTo(404);
    }
}
