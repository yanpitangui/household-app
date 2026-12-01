using HouseholdApp.Application.Modules.Expenses.Application.Ports;
using HouseholdApp.Application.Shared.Domain;
using Microsoft.Extensions.Localization;

namespace HouseholdApp.Web.Shared.Localization;

public static class LocalizerExtensions
{
    // The message to show for a failed command: a broken business rule in the reader's language.
    public static string Explain(this IStringLocalizer localizer, InvalidOperationException ex) =>
        ex is DomainRuleException rule ? localizer[rule.Key, rule.Args].Value : ex.Message;

    // A default category reads in the viewer's language until someone renames it.
    public static string CategoryName(this IStringLocalizer localizer, ExpenseCategoryDto category) =>
        category.Name ?? localizer["ExpenseCategory.Default." + category.Key].Value;
}
