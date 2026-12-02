using System.Globalization;
using System.Threading.RateLimiting;
using HouseholdApp.Application.Modules.Integrations;
using HouseholdApp.Application.Modules.Integrations.Application.Ports;
using HouseholdApp.Application.Shared.Compliance;
using HouseholdApp.Web.Integrations;
using HouseholdApp.Web.Shared.Localization;
using Microsoft.Extensions.Compliance.Classification;
using Microsoft.Extensions.Compliance.Redaction;
using Microsoft.Extensions.Localization;
using HouseholdApp.Application.Modules.Expenses;
using HouseholdApp.Application.Modules.Home;
using HouseholdApp.Application.Modules.Expenses.Infrastructure;
using HouseholdApp.Application.Modules.Households;
using HouseholdApp.Application.Modules.Identity;
using HouseholdApp.Application.Modules.Identity.Application.Ports;
using HouseholdApp.Application.Modules.Notifications;
using HouseholdApp.Application.Shared.Authorization;
using HouseholdApp.Application.Shared.Identity;
using HouseholdApp.Web.Services;
using HouseholdApp.Web.Shared.Web;
using HouseholdApp.Application.Modules.Recipes;
using HouseholdApp.Application.Modules.Recipes.Application.Ports;
using HouseholdApp.Application.Modules.Recipes.Infrastructure;
using HouseholdApp.Application.Modules.Catalog;
using HouseholdApp.Application.Modules.Lists;
using HouseholdApp.Application.Modules.Lists.Domain;
using HouseholdApp.Application.Modules.Tasks;
using HouseholdApp.Application.Modules.Tasks.Domain;
using HouseholdApp.Application.Modules.Recipes.Domain;
using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Migrations;
using HouseholdApp.Application.Shared.Events;
using HouseholdApp.Application.Shared.Persistence;
using HouseholdApp.Application.Shared.Scheduler;
using HouseholdApp.Web.Lists;
using HouseholdApp.Web.Tasks;
using HouseholdApp.Web.Recipes;
using HouseholdApp.Web.Expenses;
using HouseholdApp.Web.Notifications;
using JasperFx;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Localization;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Npgsql;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Quartz;
using Quartz.Diagnostics;
using StackExchange.Redis;
using Valtuutus.Core.Configuration;
using Valtuutus.Data;
using Valtuutus.Data.Caching;
using Valtuutus.Data.Postgres;
using Valtuutus.Data.Postgres.Weasel;
using ZiggyCreatures.Caching.Fusion;
using ZiggyCreatures.Caching.Fusion.Backplane.StackExchangeRedis;
using ZiggyCreatures.Caching.Fusion.Serialization.SystemTextJson;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults();

// Classified log values are redacted before any logger sees them: secrets erased, what people said pseudonymized.
builder.Logging.EnableRedaction();
builder.Services.AddRedaction(redaction =>
{
    redaction.SetRedactor<ErasingRedactor>(new DataClassificationSet(DataTaxonomy.Secret));
#pragma warning disable EXTEXP0002
    redaction.SetHmacRedactor(builder.Configuration.GetSection("Redaction:Hmac"), new DataClassificationSet(DataTaxonomy.Private));
#pragma warning restore EXTEXP0002
});
if (string.IsNullOrEmpty(builder.Configuration["Redaction:Hmac:Key"]))
    throw new InvalidOperationException("Missing Redaction:Hmac:Key (base64, at least 44 characters) and Redaction:Hmac:KeyId.");
// Throws a descriptive error when the key is absent, not base64, or shorter than 32 bytes.
_ = (builder.Configuration.GetSection("Integrations").Get<IntegrationsOptions>() ?? new IntegrationsOptions()).DecodeTokenKey();

builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");
builder.Services.AddRazorPages(options =>
{
    options.Conventions.Add(new KebabCasePageRouteModelConvention());
    options.Conventions.AuthorizeFolder("/");
    options.Conventions.AllowAnonymousToPage("/Error");
    options.Conventions.AllowAnonymousToPage("/NotFound");
    options.Conventions.AllowAnonymousToPage("/SetCulture");
    options.Conventions.ConfigureFilter(new RazorHandlerTelemetryFilter());
}).AddViewLocalization()
    .AddMvcOptions(o => o.ModelBinderProviders.Insert(0, new InvariantDecimalModelBinderProvider()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IViewRenderService, ViewRenderService>();
builder.Services.AddScoped<ICurrentUser, HttpCurrentUser>();
builder.Services.AddEventBus();
builder.Services.AddIdentityModule();
builder.Services.AddHouseholdsModule();
builder.Services.AddNotificationsModule(builder.Configuration);
builder.Services.AddCatalogModule();
builder.Services.AddListsModule();
builder.Services.AddEventHandler<ListItemAdded, ListRealtimeNotifier>();
builder.Services.AddEventHandler<ListItemCompleted, ListRealtimeNotifier>();
builder.Services.AddEventHandler<ListItemUncompleted, ListRealtimeNotifier>();
builder.Services.AddEventHandler<ListItemRemoved, ListRealtimeNotifier>();
builder.Services.AddEventHandler<ListItemCategoryChanged, ListRealtimeNotifier>();
builder.Services.AddEventHandler<ListItemQuantityChanged, ListRealtimeNotifier>();
builder.Services.AddTasksModule();
builder.Services.AddEventHandler<TaskCreated, TaskRealtimeNotifier>();
builder.Services.AddEventHandler<TaskAssigned, TaskRealtimeNotifier>();
builder.Services.AddEventHandler<TaskCompleted, TaskRealtimeNotifier>();
builder.Services.AddEventHandler<TaskUncompleted, TaskRealtimeNotifier>();
builder.Services.AddEventHandler<TaskDeleted, TaskRealtimeNotifier>();
builder.Services.AddRecipesModule();
// Must be registered after AddRecipesModule so RecipeCacheInvalidationHandler (registered inside
// AddRecipesModule) flushes and clears the stale cache entry before this notifier pings SSE
// clients to re-query — deferred handlers for the same event dispatch in registration order.
builder.Services.AddEventHandler<RecipeCreated, RecipeRealtimeNotifier>();
builder.Services.AddEventHandler<RecipeDeleted, RecipeRealtimeNotifier>();
builder.Services.AddIntegrationsModule(builder.Configuration);
builder.Services.AddScoped<IntegrationRequestContext>();
builder.Services.AddScoped<IntegrationResponses>();
builder.Services.AddHttpClient<IRecipeImporter, SchemaOrgRecipeImporter>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(10);
    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (compatible; HouseholdApp/1.0)");
});

var connStr = builder.Configuration.GetConnectionString("householdapp")
    ?? throw new InvalidOperationException("Missing connection string 'householdapp'");
builder.Services.AddExpensesModule(connStr);
builder.Services.AddHomeModule();
builder.Services.AddScheduler(connStr);
builder.Services.AddEventHandler<ExpenseRecorded, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<ExpenseVoided, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<SettlementRecorded, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<ExpenseGroupDeleted, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<ExpenseGroupRestored, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<ExpenseGroupUpdated, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<InstallmentPlanCreated, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<InstallmentPlanUpdated, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<InstallmentPlanPaidEarly, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<InstallmentPlanCancelled, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<RecurringExpenseCreated, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<RecurringExpenseUpdated, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<RecurringExpenseEnded, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<RecurringExpensePaused, ExpenseRealtimeNotifier>();
builder.Services.AddEventHandler<RecurringExpenseResumed, ExpenseRealtimeNotifier>();

var redisConnStr = builder.Configuration.GetConnectionString("redis")
    ?? throw new InvalidOperationException("Missing connection string 'redis'");
var redisOptions = ConfigurationOptions.Parse(redisConnStr);
redisOptions.AbortOnConnectFail = false;
var redisMultiplexer = await ConnectionMultiplexer.ConnectAsync(redisOptions);
builder.Services.AddSingleton<IConnectionMultiplexer>(redisMultiplexer);

builder.Services.AddDataProtection()
    .PersistKeysToStackExchangeRedis(redisMultiplexer, "household-app:dp-keys")
    .SetApplicationName("household-app");

builder.Services.AddHealthChecks()
    // Runs on the app's own pool (Aspire's duplicate check is disabled below), so the health probe
    // also keeps a main-pool connection warm instead of holding a separate pool open.
    .AddNpgSql(sp => sp.GetRequiredService<NpgsqlDataSource>(), healthQuery: "SELECT 1 FROM households.households LIMIT 0")
    .AddRedis(redisMultiplexer)
    .AddCheck<MartenHealthCheck>("marten");

builder.Services.AddStackExchangeRedisCache(o => o.ConnectionMultiplexerFactory = () => Task.FromResult<IConnectionMultiplexer>(redisMultiplexer));
builder.Services.AddFusionCache()
    .WithDefaultEntryOptions(o => o.Duration = TimeSpan.FromMinutes(5))
    .WithSerializer(new FusionCacheSystemTextJsonSerializer())
    .WithRegisteredDistributedCache()
    .WithBackplane(new RedisBackplane(new RedisBackplaneOptions { ConnectionMultiplexerFactory = () => Task.FromResult<IConnectionMultiplexer>(redisMultiplexer) }));

// Without these, a FusionCache L1 miss that falls through to Redis (L2/backplane) shows up in
// traces only as an unexplained gap between spans.
builder.Services.AddOpenTelemetry()
    .WithTracing(tracing => tracing
        .AddRedisInstrumentation(redisMultiplexer)
        .AddFusionCacheInstrumentation(o =>
        {
            o.IncludeMemoryLevel = true;
            o.IncludeDistributedLevel = true;
            o.IncludeBackplane = true;
        })
        .AddSource(QuartzInstrumentation.ActivitySourceName)
        .AddSource(NotificationsModule.ActivitySourceName))
    .WithMetrics(metrics => metrics
        .AddFusionCacheInstrumentation()
        .AddMeter(QuartzInstrumentation.MeterName));

builder.Services.AddQuartzDashboard(options => options.AuthorizationPolicy = SchedulerAdminPolicy);

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(options =>
    {
        options.ExpireTimeSpan = TimeSpan.FromDays(30);
        options.SlidingExpiration = true;
        options.Events.OnSigningIn = ctx =>
        {
            ctx.Properties.IsPersistent = true;
            ctx.Properties.ExpiresUtc = DateTimeOffset.UtcNow.AddDays(30);
            return Task.CompletedTask;
        };
    })
    .AddOpenIdConnect(options =>
    {
        options.Authority = builder.Configuration["Oidc:Authority"];
        options.ClientId = builder.Configuration["Oidc:ClientId"];
        options.ClientSecret = builder.Configuration["Oidc:ClientSecret"];
        options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
        options.ResponseType = "code";
        options.Scope.Clear();
        options.Scope.Add("openid");
        options.Scope.Add("profile");
        options.Scope.Add("email");
        options.GetClaimsFromUserInfoEndpoint = true;
        options.ClaimActions.MapJsonKey("picture", "picture");
        options.SaveTokens = true;
        options.MapInboundClaims = false;

        options.Events ??= new OpenIdConnectEvents();
        options.Events.OnRedirectToIdentityProvider = context =>
        {
            if (!builder.Environment.IsDevelopment()
                && context.ProtocolMessage.RedirectUri.StartsWith("http:", StringComparison.OrdinalIgnoreCase))
            {
                var uriBuilder = new UriBuilder(context.ProtocolMessage.RedirectUri)
                {
                    Scheme = "https",
                    Port = -1
                };
                context.ProtocolMessage.RedirectUri = uriBuilder.ToString();
            }
            return Task.CompletedTask;
        };
        options.Events.OnTokenValidated = async context =>
        {
            var provisioning = context.HttpContext.RequestServices.GetRequiredService<IUserProvisioning>();
            var userQuery = context.HttpContext.RequestServices.GetRequiredService<IUserQuery>();
            var principal = context.Principal;
            var subject = principal?.FindFirst("sub")?.Value;
            if (subject is null) return;

            var email = principal?.FindFirst("email")?.Value ?? string.Empty;
            var displayName = principal?.FindFirst("name")?.Value
                ?? principal?.FindFirst("preferred_username")?.Value
                ?? email;
            var pictureUrl = principal?.FindFirst("picture")?.Value;

            await provisioning.ProvisionAsync(subject, email, displayName, pictureUrl, context.HttpContext.RequestAborted);

            var user = await userQuery.GetBySubjectAsync(subject, context.HttpContext.RequestAborted);
            if (user is not null)
            {
                var identity = (ClaimsIdentity)principal!.Identity!;
                identity.AddClaim(new Claim("app_uid", user.Id.ToString()));
            }
        };
    })
    .AddScheme<AuthenticationSchemeOptions, AccessTokenAuthenticationHandler>(AccessTokenDefaults.Scheme, null);

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(SchedulerAdminPolicy, policy =>
        policy.RequireAuthenticatedUser()
              .RequireAssertion(ctx =>
              {
                  var email = ctx.User.FindFirstValue("email");
                  var admins = builder.Configuration.GetSection("Admins").Get<string[]>() ?? [];
                  return admins.Contains(email, StringComparer.OrdinalIgnoreCase);
              }));
    // Token requests authenticate only with ApiToken, so /api/integrations accepts access tokens alone.
    options.AddPolicy(AccessTokenDefaults.Policy, policy =>
        policy.AddAuthenticationSchemes(AccessTokenDefaults.Scheme).RequireAuthenticatedUser());
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = (context, ct) =>
    {
        var loc = context.HttpContext.RequestServices.GetRequiredService<IStringLocalizer<SharedResource>>();
        return new ValueTask(context.HttpContext.Response.WriteAsJsonAsync(
            new IntegrationError(loc["Integrations.Error.RateLimited"].Value), ct));
    };
    options.AddPolicy(AccessTokenDefaults.RateLimitPolicy, http => RateLimitPartition.GetFixedWindowLimiter(
        http.User.FindFirstValue(AccessTokenDefaults.TokenIdClaim) ?? http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

builder.Services.AddAntiforgery(options => options.HeaderName = "RequestVerificationToken");
builder.AddNpgsqlDataSource("householdapp", settings => settings.DisableHealthChecks = true, dsBuilder =>
{
    // Default is 100; Postgres is configured for max_connections=300 (see AppHost),
    // leaving headroom for Marten's own pool. Raised as a buffer against connection-pool
    // queuing under concurrent request load.
    dsBuilder.ConnectionStringBuilder.MaxPoolSize = 150;
    // Idle connections are pruned after 5 min; a command that commits and then runs an event
    // handler on a second connection would otherwise pay a fresh TCP+auth handshake mid-request
    // on the first write after any quiet period.
    dsBuilder.ConnectionStringBuilder.MinPoolSize = 2;
});
builder.Services.AddPersistence();

var schemaStream = typeof(HouseholdsModule).Assembly
    .GetManifestResourceStream("HouseholdApp.Application.Shared.Authorization.schema.vtt")!;
builder.Services.AddValtuutusCore(schemaStream);
// Valtuutus's Postgres provider caches its own NpgsqlDataSource internally, separate from the
// pool AddNpgsqlDataSource above sets up. Without an explicit Minimum Pool Size that pool starts
// at 0 and prunes idle connections, so a request after any quiet period pays a fresh TCP+auth
// handshake mid-check instead of reusing a warm connection. Sized against the max_connections=300
// headroom already reserved for this in AppHost, alongside the primary pool's 150.
var authzConnStr = new NpgsqlConnectionStringBuilder(connStr)
{
    MinPoolSize = 10,
    MaxPoolSize = 50
}.ConnectionString;
builder.Services.AddPostgres(
    _ => () => new NpgsqlConnection(authzConnStr),
    new ValtuutusPostgresOptions { Schema = "authz" })
    // Creates and migrates the authz tables while the host starts, after DbUp, so requests only arrive once they are current.
    .AddPostgresWeasel()
    .AddCaching()
    // Removed memberships and role changes leave tombstoned tuples; TombstoneReapJob clears them on one node per run.
    .AddTombstoneReaper();
builder.Services.AddScheduledJob<TombstoneReapJob>(TombstoneReapJob.Name, TombstoneReapJob.Cron);
builder.Services.AddScoped<IHouseholdGuard, ValtuutusHouseholdGuard>();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Every household keeps its books in reais, so each language formats money with R$.
var supportedCultures = new[] { "en", "pt-BR" }.Select(name =>
{
    var culture = (CultureInfo)CultureInfo.GetCultureInfo(name).Clone();
    culture.NumberFormat.CurrencySymbol = "R$";
    return CultureInfo.ReadOnly(culture);
}).ToList();
builder.Services.Configure<RequestLocalizationOptions>(options =>
{
    options.DefaultRequestCulture = new RequestCulture(supportedCultures[0]);
    options.SupportedCultures = supportedCultures;
    options.SupportedUICultures = supportedCultures;
    options.RequestCultureProviders =
    [
        new CookieRequestCultureProvider(),
        new AcceptLanguageHeaderRequestCultureProvider(),
    ];
});

var app = builder.Build();

// DbUp applies the Dapper modules' scripts before hosted services start, so the scheduler and module jobs find their tables.
if (!DatabaseMigrator.Migrate(connStr))
    throw new InvalidOperationException("Database migration failed. Check DbUp output above for details.");

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error");
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found");
app.UseIntegrationsWithoutStatusPages();
// Token clients call https:// directly, so a wrong URL surfaces as a clear error right away.
app.UseWhen(http => !IntegrationEndpoints.IsIntegrationRequest(http),
    branch => branch.UseHttpsRedirection());
app.MapDefaultEndpoints();

app.UseRequestLocalization();

app.UseRouting();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<UserLocaleSyncMiddleware>();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorPages().WithStaticAssets();
app.MapListStream();
app.MapTaskStream();
app.MapRecipeStream();
app.MapExpenseStream();
app.MapPushSubscriptions();
app.MapIntegrations();
app.MapQuartzDashboard().RequireAuthorization(SchedulerAdminPolicy);
app.MapGet("/login", (HttpContext ctx, string? returnUrl) =>
{
    var props = new AuthenticationProperties { RedirectUri = returnUrl ?? "/" };
    return Results.Challenge(props, [OpenIdConnectDefaults.AuthenticationScheme]);
});

// With no arguments this starts the web app; with a command (e.g. "projections") it runs it and exits.
return await app.RunJasperFxCommands(args);

public partial class Program
{
    /// <summary>Admins listed in the <c>Admins</c> config (emails) reach the scheduler dashboard at <c>/quartz</c>.</summary>
    private const string SchedulerAdminPolicy = "SchedulerAdmin";
}
