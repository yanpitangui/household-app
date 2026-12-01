using HouseholdApp.Application.Modules.Home.Application.Operations;
using HouseholdApp.Application.Shared.Domain;
using HouseholdApp.Application.Shared.Events;
using ZiggyCreatures.Caching.Fusion;

namespace HouseholdApp.Application.Modules.Home.Infrastructure;

/// <summary>Reads the household an event belongs to, for <see cref="HomeCacheInvalidationHandler{TEvent}"/>.</summary>
internal sealed record HomeEventHousehold<TEvent>(Func<TEvent, Guid> Of) where TEvent : IDomainEvent;

/// <summary>Clears every member's home of the event's household.</summary>
internal sealed class HomeCacheInvalidationHandler<TEvent>(IFusionCache cache, HomeEventHousehold<TEvent> household)
    : IEventHandler<TEvent> where TEvent : IDomainEvent
{
    public async Task HandleAsync(TEvent evt, CancellationToken ct = default) =>
        await cache.RemoveByTagAsync(HomeCacheKeys.Household(household.Of(evt)), token: ct);
}
