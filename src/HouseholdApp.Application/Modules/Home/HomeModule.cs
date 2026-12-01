using HouseholdApp.Application.Modules.Expenses.Domain;
using HouseholdApp.Application.Modules.Home.Application.Operations;
using HouseholdApp.Application.Modules.Home.Application.Ports;
using HouseholdApp.Application.Modules.Home.Infrastructure;
using HouseholdApp.Application.Modules.Lists.Domain;
using HouseholdApp.Application.Modules.Tasks.Domain;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Events;

namespace HouseholdApp.Application.Modules.Home;

/// <summary>The household home: a cached composition of Lists, Tasks and Expenses, cleared by their events.</summary>
public static class HomeModule
{
    public static IServiceCollection AddHomeModule(this IServiceCollection services)
    {
        services.AddScoped<IHomeDashboard, HomeDashboardService>();
        services.Decorate<IHomeDashboard, CachingHomeDashboard>();

        services.Invalidates<ListItemAdded>(e => e.HouseholdId);
        services.Invalidates<ListItemCompleted>(e => e.HouseholdId);
        services.Invalidates<ListItemUncompleted>(e => e.HouseholdId);
        services.Invalidates<ListItemRemoved>(e => e.HouseholdId);
        services.Invalidates<ListDeleted>(e => e.HouseholdId);

        services.Invalidates<TaskCreated>(e => e.HouseholdId);
        services.Invalidates<TaskAssigned>(e => e.HouseholdId);
        services.Invalidates<TaskCompleted>(e => e.HouseholdId);
        services.Invalidates<TaskUncompleted>(e => e.HouseholdId);
        services.Invalidates<TaskDeleted>(e => e.HouseholdId);

        // Recurring and installment sweeps record their expenses through the same events.
        services.Invalidates<ExpenseRecorded>(e => e.HouseholdId);
        services.Invalidates<ExpenseVoided>(e => e.HouseholdId);
        services.Invalidates<ExpenseCategorized>(e => e.HouseholdId);
        services.Invalidates<ExpenseRenamed>(e => e.HouseholdId);
        services.Invalidates<SettlementRecorded>(e => e.HouseholdId);
        services.Invalidates<ExpenseGroupDeleted>(e => e.HouseholdId);
        services.Invalidates<ExpenseGroupRestored>(e => e.HouseholdId);
        services.Invalidates<RecurringExpenseCreated>(e => e.HouseholdId);
        services.Invalidates<RecurringExpenseUpdated>(e => e.HouseholdId);
        services.Invalidates<RecurringExpenseEnded>(e => e.HouseholdId);
        services.Invalidates<RecurringExpensePaused>(e => e.HouseholdId);
        services.Invalidates<RecurringExpenseResumed>(e => e.HouseholdId);
        services.Invalidates<InstallmentPlanCreated>(e => e.HouseholdId);
        services.Invalidates<InstallmentPlanUpdated>(e => e.HouseholdId);
        services.Invalidates<InstallmentPlanPaidEarly>(e => e.HouseholdId);
        services.Invalidates<InstallmentPlanCancelled>(e => e.HouseholdId);
        return services;
    }

    private static void Invalidates<TEvent>(this IServiceCollection services, Func<TEvent, Guid> household)
        where TEvent : IDomainEvent
    {
        services.AddSingleton(new HomeEventHousehold<TEvent>(household));
        services.AddEventHandler<TEvent, HomeCacheInvalidationHandler<TEvent>>();
    }
}
