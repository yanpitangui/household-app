using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Shared.Localization;
using HouseholdApp.Web.Shared.Web;
using Microsoft.AspNetCore.Mvc;

namespace HouseholdApp.Web.Pages.Expenses;

/// <summary>
/// Expenses grouped by similar description (<see cref="CategoryCluster"/>), so one pick moves a whole row to a
/// category, together with the templates that keep recording it. Defaults to rows with uncategorized expenses.
/// </summary>
public class CategorizeExpensesModel(
    ICurrentUser currentUser,
    IHouseholdGuard guard,
    IExpenseQueries expenseQueries,
    IExpenseCommands expenseCommands,
    ICategoryOrganizer organizer,
    IExpenseCategories categories) : HouseholdPageModel(currentUser, guard)
{
    public const string ScopeNone = "none";
    public const string ScopeAll = "all";

    [BindProperty(SupportsGet = true)]
    public override Guid HouseholdId { get; set; }

    [BindProperty(SupportsGet = true)]
    public Guid? GroupId { get; set; }

    /// <summary><see cref="ScopeNone"/> (default), <see cref="ScopeAll"/> or a category id.</summary>
    [BindProperty(SupportsGet = true)]
    public string? Category { get; set; }

    [BindProperty(SupportsGet = true)]
    public string? Q { get; set; }

    public IReadOnlyList<CategoryCluster> Clusters { get; private set; } = [];
    public IReadOnlyList<ExpenseCategoryDto> Categories { get; private set; } = [];
    public IReadOnlyDictionary<Guid, ExpenseCategoryDto> AllCategories { get; private set; } = new Dictionary<Guid, ExpenseCategoryDto>();
    public IReadOnlyList<ExpenseGroupSummary> Groups { get; private set; } = [];
    public int UncategorizedCount { get; private set; }

    public async Task OnGetAsync()
    {
        Clusters = await organizer.ListClustersAsync(HouseholdId, Filter());
        Groups = await expenseQueries.ListExpenseGroupsAsync(HouseholdId);
        UncategorizedCount = await expenseQueries.CountUncategorizedAsync(HouseholdId, Groups.Select(g => g.Id).ToList());
        await LoadCategoriesAsync();
    }

    // Applies to the expenses and templates the row still has checked; ones already in the category stay as they are.
    public async Task<IActionResult> OnPostApplyAsync(
        List<Guid> expenseIds, List<string> templates, Guid? categoryId, string rowId)
    {
        if (categoryId is not { } target || (expenseIds.Count == 0 && templates.Count == 0)) return Content("");
        CategoryMoveResult result;
        try
        {
            result = await organizer.MoveAsync(HouseholdId, expenseIds, templates.Select(ParseRef).OfType<TemplateRef>().ToList(), target);
        }
        catch (InvalidOperationException ex)
        {
            Response.Headers["HX-Reswap"] = "beforeend";
            return Content($"<div class=\"field-error\">{System.Net.WebUtility.HtmlEncode(Loc.Explain(ex))}</div>", "text/html");
        }
        await LoadCategoriesAsync();
        return Partial("~/Pages/Expenses/_CategorizeMoved.cshtml", new CategorizeMovedViewModel(
            HouseholdId, rowId, result, AllCategories.GetValueOrDefault(target),
            await expenseQueries.CountUncategorizedAsync(HouseholdId)));
    }

    // The page reloads so every row shows where its expenses are now.
    public async Task<IActionResult> OnPostUndoAsync(Guid batchId, Guid movedTo, List<string> priors)
    {
        await organizer.UndoAsync(HouseholdId, batchId, movedTo, priors.Select(ParsePrior).OfType<TemplatePrior>().ToList());
        Response.Headers["HX-Refresh"] = "true";
        return Content("");
    }

    // Renames the expenses the row still has checked; templates keep their names.
    public async Task<IActionResult> OnPostRenameAsync(List<Guid> expenseIds, string? description, string rowId)
    {
        if (expenseIds.Count == 0 || string.IsNullOrWhiteSpace(description)) return Content("");
        var batchId = Guid.CreateVersion7();
        int renamed;
        try
        {
            renamed = await expenseCommands.RenameAsync(HouseholdId, expenseIds, description, batchId);
        }
        catch (InvalidOperationException ex)
        {
            Response.Headers["HX-Reswap"] = "beforeend";
            return Content($"<div class=\"field-error\">{System.Net.WebUtility.HtmlEncode(Loc.Explain(ex))}</div>", "text/html");
        }
        return Partial("~/Pages/Expenses/_CategorizeRenamed.cshtml",
            new CategorizeRenamedViewModel(HouseholdId, rowId, batchId, renamed, description.Trim()));
    }

    public async Task<IActionResult> OnPostUndoRenameAsync(Guid batchId)
    {
        await expenseCommands.UndoRenameBatchAsync(HouseholdId, batchId);
        Response.Headers["HX-Refresh"] = "true";
        return Content("");
    }

    public static string Encode(TemplateRef t) => $"{t.Kind}:{t.Id}";

    public static string Encode(TemplatePrior p) => $"{p.Kind}:{p.Id}:{p.CategoryId}";

    private static TemplateRef? ParseRef(string value)
    {
        var parts = value.Split(':');
        return parts.Length == 2 && Enum.TryParse<TemplateKind>(parts[0], out var kind) && Guid.TryParse(parts[1], out var id)
            ? new TemplateRef(kind, id)
            : null;
    }

    private static TemplatePrior? ParsePrior(string value)
    {
        var parts = value.Split(':');
        if (parts.Length != 3 || !Enum.TryParse<TemplateKind>(parts[0], out var kind) || !Guid.TryParse(parts[1], out var id))
            return null;
        return new TemplatePrior(kind, id, Guid.TryParse(parts[2], out var category) ? category : null);
    }

    private CategoryClusterFilter Filter()
    {
        var text = string.IsNullOrWhiteSpace(Q) ? null : Q.Trim();
        return Category switch
        {
            ScopeAll => new CategoryClusterFilter(ClusterScope.All, null, GroupId, text),
            _ when Guid.TryParse(Category, out var id) => new CategoryClusterFilter(ClusterScope.Category, id, GroupId, text),
            _ => new CategoryClusterFilter(ClusterScope.Uncategorized, null, GroupId, text)
        };
    }

    private async Task LoadCategoriesAsync()
    {
        var all = await categories.ListAsync(HouseholdId, includeArchived: true);
        AllCategories = all.ToDictionary(c => c.Id);
        Categories = all.Where(c => !c.IsArchived)
            .OrderBy(c => Loc.CategoryName(c), StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

public sealed record CategorizeMovedViewModel(
    Guid HouseholdId, string RowId, CategoryMoveResult Result, ExpenseCategoryDto? Category, int UncategorizedCount);

public sealed record CategorizeRenamedViewModel(Guid HouseholdId, string RowId, Guid BatchId, int Renamed, string Description);
