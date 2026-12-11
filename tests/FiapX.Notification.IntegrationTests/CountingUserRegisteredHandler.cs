using System.Collections.Concurrent;
using System.Text.Json;
using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Infrastructure.Messaging.Handlers;

namespace FiapX.Notification.IntegrationTests;

/// <summary>
/// Wraps the real <see cref="UserRegisteredHandler"/> to count how many times each message reached it, and to
/// simulate a handler that keeps failing (name <see cref="FailingName"/>) for the retry and DLQ tests.
/// </summary>
internal sealed class CountingUserRegisteredHandler(UserRegisteredHandler inner) : IIntegrationEventHandler
{
    public const string FailingName = "boom";

    public static ConcurrentDictionary<Guid, int> Attempts { get; } = new();

    public string EventType => inner.EventType;

    public Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        Attempts.AddOrUpdate(integrationEvent.Id, 1, (_, n) => n + 1);

        var data = integrationEvent.Envelope.Data;
        if (data.ValueKind == JsonValueKind.Object && data.TryGetProperty("name", out var name) && name.GetString() == FailingName)
        {
            throw new InvalidOperationException("simulated transient handler failure");
        }

        return inner.HandleAsync(integrationEvent, cancellationToken);
    }
}
