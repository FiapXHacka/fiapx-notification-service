using System.Diagnostics.CodeAnalysis;

namespace FiapX.Notification.Application.Messaging;

/// <summary>
/// Handles one event type. It runs inside the consumer's database transaction, together with the
/// inbox record, so a redelivered message never applies its effect twice (ADR-0007).
/// Throwing rolls everything back and runs the handler again in process, then rejects the message to the DLQ.
/// So never do an irreversible side effect (sending an e-mail) here: record it as pending, commit, send afterwards (ADR-0012).
/// </summary>
[SuppressMessage("Naming", "CA1711", Justification = "Handles integration events; unrelated to the System.EventHandler delegate.")]
public interface IIntegrationEventHandler
{
    /// <summary>The CloudEvent <c>type</c> this handler processes, e.g. <c>user.registered</c>.</summary>
    string EventType { get; }

    Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken);
}
