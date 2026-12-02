using System.Diagnostics;
using System.Threading.Channels;
using HouseholdApp.Application.Modules.Notifications.Application.Ports;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HouseholdApp.Application.Modules.Notifications.Infrastructure;

internal sealed record QueuedPush(Guid UserId, string Title, string Body, string Url, ActivityContext Origin);

/// <summary>
/// The <see cref="IPushSender"/> modules see: it queues the push and returns, so a write answers its request without
/// waiting on the push service (Apple's takes about a second per send). <see cref="PushDeliveryService"/> delivers it.
/// </summary>
internal sealed class QueuedPushSender(PushQueue queue) : IPushSender
{
    public Task SendAsync(Guid userId, string title, string body, string url, CancellationToken ct = default)
    {
        queue.Writer.TryWrite(new QueuedPush(userId, title, body, url, Activity.Current?.Context ?? default));
        return Task.CompletedTask;
    }
}

/// <summary>
/// Pushes waiting for delivery. Bounded so a stalled push service can't grow memory without limit: past the bound the
/// oldest push is dropped, which suits notifications that are best-effort already.
/// </summary>
internal sealed class PushQueue
{
    private readonly Channel<QueuedPush> _channel = Channel.CreateBounded<QueuedPush>(
        new BoundedChannelOptions(1000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public ChannelWriter<QueuedPush> Writer => _channel.Writer;
    public ChannelReader<QueuedPush> Reader => _channel.Reader;
}

/// <summary>
/// Delivers queued pushes one at a time through <see cref="WebPushSender"/>, each in its own scope and traced as a
/// child of the request that queued it.
/// </summary>
internal sealed class PushDeliveryService(
    PushQueue queue,
    IServiceScopeFactory scopes,
    ILogger<PushDeliveryService> logger) : BackgroundService
{
    private static readonly ActivitySource Source = new(NotificationsModule.ActivitySourceName);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var push in queue.Reader.ReadAllAsync(stoppingToken))
        {
            using var activity = Source.StartActivity("push.deliver", ActivityKind.Internal, push.Origin);
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var sender = scope.ServiceProvider.GetRequiredService<WebPushSender>();
                await sender.SendAsync(push.UserId, push.Title, push.Body, push.Url, stoppingToken);
            }
            catch (Exception ex) when (stoppingToken.IsCancellationRequested is false)
            {
                activity?.SetStatus(ActivityStatusCode.Error, ex.Message);
                PushDeliveryLog.DeliveryFailed(logger, ex, push.UserId);
            }
        }
    }
}

internal static partial class PushDeliveryLog
{
    [LoggerMessage(LogLevel.Warning, "Push delivery to user {UserId} failed")]
    public static partial void DeliveryFailed(ILogger logger, Exception exception, Guid userId);
}
