using FiapX.Notification.Application.Contacts;
using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FiapX.Notification.Infrastructure.Messaging.Handlers;

/// <summary>
/// Projects <c>user.registered</c> into <c>user_contacts</c>, the only source of e-mail addresses of this service
/// (ADR-0012: no call to the identity-service). Runs in the dispatcher transaction, together with the inbox.
/// </summary>
/// <remarks>
/// One atomic upsert instead of read-then-write: with ConsumerConcurrency &gt; 1, two events of the same user can be
/// handled at once, and a read-then-write would either collide on the primary key or let the older event commit last
/// and win (lost update). The WHERE of the ON CONFLICT keeps the newest event time, whatever the processing order.
/// </remarks>
public sealed partial class UserRegisteredHandler(NotificationDbContext db, ILogger<UserRegisteredHandler> logger)
    : IIntegrationEventHandler
{
    public string EventType => UserRegistered.EventType;

    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var data = integrationEvent.GetData<UserRegistered>();

        UserContact contact;
        try
        {
            // The domain validates and normalizes; the event time says how fresh the data is.
            // timestamptz only takes UTC; the producer may send any offset.
            contact = UserContact.Create(data.UserId, data.Email, data.Name, integrationEvent.Envelope.Time.ToUniversalTime());
        }
        catch (ArgumentException ex)
        {
            // Retrying cannot fix invalid data: the dispatcher rejects it straight to the DLQ.
            throw new InvalidMessageDataException($"{EventType} {integrationEvent.Id} is invalid: {ex.Message}", ex);
        }

        var written = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO user_contacts (user_id, email, name, updated_at)
            VALUES ({contact.UserId}, {contact.Email}, {contact.Name}, {contact.UpdatedAt})
            ON CONFLICT (user_id) DO UPDATE
               SET email = excluded.email, name = excluded.name, updated_at = excluded.updated_at
             WHERE user_contacts.updated_at < excluded.updated_at
            """,
            cancellationToken);

        if (written == 0)
        {
            LogStale(integrationEvent.Id, contact.UserId, contact.UpdatedAt);
        }
        else
        {
            LogProjected(contact.UserId, integrationEvent.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Contact of user {UserId} projected from message {MessageId}")]
    private partial void LogProjected(Guid userId, Guid messageId);

    [LoggerMessage(Level = LogLevel.Information,
        Message = "Message {MessageId} for user {UserId} left the contact unchanged: it already reflects an event newer than {EventTime}")]
    private partial void LogStale(Guid messageId, Guid userId, DateTimeOffset eventTime);
}
