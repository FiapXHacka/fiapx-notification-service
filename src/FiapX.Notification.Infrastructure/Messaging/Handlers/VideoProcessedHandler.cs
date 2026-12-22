using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Application.Videos;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Notifications;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FiapX.Notification.Infrastructure.Messaging.Handlers;

/// <summary>
/// Handles <c>video.processed</c> (ADR-0012, issue #5). When <see cref="NotificationOptions.NotifyOnSuccess"/> is
/// false (default), acknowledges the event without queuing an e-mail. When true, records a PENDING notification
/// so <see cref="NotificationSender"/> sends it after the transaction commits.
/// </summary>
public sealed partial class VideoProcessedHandler(
    NotificationDbContext db,
    TimeProvider time,
    IOptions<NotificationOptions> options,
    ILogger<VideoProcessedHandler> logger) : IIntegrationEventHandler
{
    public string EventType => VideoProcessed.EventType;

    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);

        if (!options.Value.NotifyOnSuccess)
        {
            return;
        }

        var data = integrationEvent.GetData<VideoProcessed>();

        UserNotification n;
        try
        {
            n = UserNotification.Create(data.UserId, data.VideoId, NotificationType.VideoCompleted, time.GetUtcNow());
        }
        catch (ArgumentException ex)
        {
            throw new InvalidMessageDataException($"{EventType} {integrationEvent.Id} is invalid: {ex.Message}", ex);
        }

        var type = EnumNames.ToDatabase(n.Type);
        var channel = EnumNames.ToDatabase(n.Channel);
        var status = EnumNames.ToDatabase(n.Status);
        var inserted = await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO notifications (id, user_id, video_id, type, channel, status, attempts, created_at)
            VALUES ({n.Id}, {n.UserId}, {n.VideoId}, {type}, {channel}, {status}, 0, {n.CreatedAt})
            ON CONFLICT (video_id, type) DO NOTHING
            """,
            cancellationToken);

        if (inserted == 1)
        {
            LogQueued(n.VideoId, n.UserId);
        }
        else
        {
            LogAlreadyQueued(n.VideoId, integrationEvent.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Success e-mail for video {VideoId} queued for user {UserId}")]
    private partial void LogQueued(Guid videoId, Guid userId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Video {VideoId} already has a success e-mail; message {MessageId} adds nothing")]
    private partial void LogAlreadyQueued(Guid videoId, Guid messageId);
}
