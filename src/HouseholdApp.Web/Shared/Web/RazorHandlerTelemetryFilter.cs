using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HouseholdApp.Web.Shared.Web;

/// <summary>
/// Tags the request span and the request-duration metric with the Razor handler that ran (<c>?handler=Suggest</c> and
/// the like), since the handler sits in the query string and the route alone files every handler of a page together.
/// The plain page load is tagged <c>default</c>.
/// </summary>
internal sealed class RazorHandlerTelemetryFilter : IPageFilter
{
    public const string TagName = "razor.handler";

    public void OnPageHandlerSelected(PageHandlerSelectedContext context)
    {
        var handler = context.HandlerMethod?.Name is { Length: > 0 } name ? name : "default";
        context.HttpContext.Features.Get<IHttpMetricsTagsFeature>()?.Tags.Add(new(TagName, handler));
        context.HttpContext.Features.Get<IHttpActivityFeature>()?.Activity.SetTag(TagName, handler);
    }

    public void OnPageHandlerExecuting(PageHandlerExecutingContext context) { }

    public void OnPageHandlerExecuted(PageHandlerExecutedContext context) { }
}
