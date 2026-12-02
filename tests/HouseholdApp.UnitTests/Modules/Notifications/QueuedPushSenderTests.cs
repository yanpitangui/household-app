using HouseholdApp.Application.Modules.Notifications.Application.Ports;
using HouseholdApp.Application.Modules.Notifications.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;

namespace HouseholdApp.UnitTests.Modules.Notifications;

public sealed class QueuedPushSenderTests : IAsyncDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private readonly IPushSubscriptionCommands _subscriptions = Substitute.For<IPushSubscriptionCommands>();
    private readonly IWebPushClientAdapter _client = Substitute.For<IWebPushClientAdapter>();
    private readonly PushQueue _queue = new();
    private readonly ServiceProvider _services;
    private readonly PushDeliveryService _delivery;
    private readonly QueuedPushSender _sut;

    public QueuedPushSenderTests()
    {
        _services = new ServiceCollection()
            .AddSingleton(_subscriptions)
            .AddSingleton(_client)
            .AddScoped<WebPushSender>()
            .BuildServiceProvider();
        _delivery = new PushDeliveryService(
            _queue, _services.GetRequiredService<IServiceScopeFactory>(), NullLogger<PushDeliveryService>.Instance);
        _sut = new QueuedPushSender(_queue);
    }

    [Test]
    public async Task SendAsync_returns_before_the_push_service_answers()
    {
        var userId = Guid.NewGuid();
        var sub = new PushSubscriptionInfo(userId, "endpoint", "key", "auth");
        _subscriptions.GetForUserAsync(userId, Arg.Any<CancellationToken>()).Returns([sub]);
        var answer = new TaskCompletionSource();
        var reached = new TaskCompletionSource();
        _client.SendAsync(sub, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            reached.TrySetResult();
            return answer.Task;
        });
        await _delivery.StartAsync(CancellationToken.None);

        await _sut.SendAsync(userId, "Title", "Body", "/url").WaitAsync(Timeout);
        await reached.Task.WaitAsync(Timeout);
        answer.SetResult();
    }

    [Test]
    public async Task A_failed_delivery_does_not_stop_the_next_one()
    {
        var failing = Guid.NewGuid();
        var other = Guid.NewGuid();
        var sub = new PushSubscriptionInfo(other, "endpoint", "key", "auth");
        _subscriptions.GetForUserAsync(failing, Arg.Any<CancellationToken>())
            .Returns<Task<IReadOnlyList<PushSubscriptionInfo>>>(_ => throw new InvalidOperationException("db down"));
        _subscriptions.GetForUserAsync(other, Arg.Any<CancellationToken>()).Returns([sub]);
        var delivered = new TaskCompletionSource();
        _client.SendAsync(sub, Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            delivered.TrySetResult();
            return Task.CompletedTask;
        });
        await _delivery.StartAsync(CancellationToken.None);

        await _sut.SendAsync(failing, "Title", "Body", "/url");
        await _sut.SendAsync(other, "Title", "Body", "/url");

        await delivered.Task.WaitAsync(Timeout);
    }

    public async ValueTask DisposeAsync()
    {
        await _delivery.StopAsync(CancellationToken.None);
        _delivery.Dispose();
        await _services.DisposeAsync();
    }
}
