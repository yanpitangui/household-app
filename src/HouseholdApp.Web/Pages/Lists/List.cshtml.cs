using HouseholdApp.Application.Modules.Catalog.Application.Ports;
using HouseholdApp.Application.Modules.Lists.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Lists;

public class ListModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IListCommands listCommands,
    IListQueries listQueries,
    ICatalogQueries catalogQueries,
    ICatalogCommands catalogCommands) : HouseholdPageModel(currentUser, guard)
{
    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid ListId { get; set; }

    public static readonly string[] CategoryEmojis =
    [
        "🍅","🥩","🍞","🥛","❄️","🌾","🥤","🧂","🍫","🪴",
        "🧴","🐾","🍱","🍴","🍿","🔋","🧹","💊","📦","🧺",
        "🥗","🍳","🥬","🧅","🍋","🍇","🥦","🧀","🥚","🫙"
    ];

    public ListDetail? List { get; private set; }
    public IReadOnlyList<CategoryDto> Categories { get; private set; } = [];

    private string CurrentLanguage =>
        HttpContext.Features.Get<IRequestCultureFeature>()?.RequestCulture.UICulture.Name ?? "en";

    public async Task OnGetAsync()
    {
        // The list and the household's categories come from separate stores, so they load together.
        var listTask = listQueries.GetAsync(ListId);
        var categoriesTask = catalogQueries.GetCategoriesAsync(HouseholdId, CurrentLanguage);
        List = await listTask;
        Categories = await categoriesTask;
    }

    public async Task<IActionResult> OnGetSuggestAsync(string itemName)
    {
        // Catalog suggestions change rarely, so the browser reuses a response for a minute:
        // retyping a prefix (or the same item) renders instantly from its cache.
        Response.Headers.CacheControl = "private, max-age=60";
        if (string.IsNullOrWhiteSpace(itemName) || itemName.Length < 2)
            return Partial("_ItemSuggestions", Array.Empty<CatalogItemSuggestion>());
        var suggestions = await catalogQueries.SuggestAsync(HouseholdId, itemName, CurrentLanguage);
        return Partial("_ItemSuggestions", suggestions);
    }

    public async Task<IActionResult> OnPostAddItemAsync(Guid listId, string itemName, Guid? catalogItemId, Guid? categoryId, string? quantity, string? unit)
    {
        await listCommands.AddItemAsync(
            listId, itemName, catalogItemId, categoryId,
            string.IsNullOrWhiteSpace(quantity) ? null : quantity.Trim(),
            string.IsNullOrWhiteSpace(unit) ? null : unit.Trim());
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostChangeItemCategoryAsync(Guid listId, Guid itemId, Guid? categoryId)
    {
        await listCommands.ChangeItemCategoryAsync(listId, itemId, categoryId);
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostChangeItemQuantityAsync(Guid listId, Guid itemId, string? quantity, string? unit)
    {
        await listCommands.ChangeItemQuantityAsync(
            listId, itemId,
            string.IsNullOrWhiteSpace(quantity) ? null : quantity.Trim(),
            string.IsNullOrWhiteSpace(unit) ? null : unit.Trim());
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostAddCategoryAsync(string categoryName, string categoryEmoji)
    {
        var emoji = string.IsNullOrWhiteSpace(categoryEmoji) ? "🏷️" : categoryEmoji;
        await catalogCommands.AddHouseholdCategoryAsync(HouseholdId, categoryName, emoji);
        var categories = await catalogQueries.GetCategoriesAsync(HouseholdId, CurrentLanguage);
        return Partial("_CategoryManagerList", categories);
    }

    public async Task<IActionResult> OnPostUpdateCategoryAsync(Guid categoryId, string categoryName, string categoryEmoji)
    {
        var emoji = string.IsNullOrWhiteSpace(categoryEmoji) ? "🏷️" : categoryEmoji;
        await catalogCommands.UpdateHouseholdCategoryAsync(HouseholdId, categoryId, categoryName, emoji);
        var categories = await catalogQueries.GetCategoriesAsync(HouseholdId, CurrentLanguage);
        return Partial("_CategoryManagerList", categories);
    }

    public async Task<IActionResult> OnPostDeleteCategoryAsync(Guid categoryId)
    {
        await catalogCommands.DeleteHouseholdCategoryAsync(HouseholdId, categoryId);
        var categories = await catalogQueries.GetCategoriesAsync(HouseholdId, CurrentLanguage);
        return Partial("_CategoryManagerList", categories);
    }

    public async Task<IActionResult> OnPostCompleteItemAsync(Guid listId, Guid itemId)
    {
        await listCommands.CompleteItemAsync(listId, itemId);
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostUncompleteItemAsync(Guid listId, Guid itemId)
    {
        await listCommands.UncompleteItemAsync(listId, itemId);
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostRemoveItemAsync(Guid listId, Guid itemId)
    {
        await listCommands.RemoveItemAsync(listId, itemId);
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostRemoveCompletedItemsAsync(Guid listId)
    {
        await listCommands.RemoveCompletedItemsAsync(listId);
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostMarkAllDoneAsync(Guid listId)
    {
        await listCommands.CompleteAllItemsAsync(listId);
        return StatusCode(204);
    }

    public async Task<IActionResult> OnPostUnmarkAllAsync(Guid listId)
    {
        await listCommands.UncompleteAllItemsAsync(listId);
        return StatusCode(204);
    }
}
