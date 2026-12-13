using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Application.Videos;

namespace FiapX.Notification.Infrastructure.Messaging.Handlers;

/// <summary>
/// video.processed is bound to the queue for the optional success e-mail (ADR-0012, issue #5). Until that exists,
/// this handler only acknowledges it (with the inbox record), so the events do not pile up in the DLQ.
/// </summary>
public sealed class VideoProcessedHandler : IIntegrationEventHandler
{
    public string EventType => VideoProcessed.EventType;

    public Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken) => Task.CompletedTask;
}
