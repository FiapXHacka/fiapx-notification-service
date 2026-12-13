using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Application.Videos;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace FiapX.Notification.Infrastructure.Messaging.Handlers;

/// <summary>
/// Records the "video failed" e-mail as PENDING, in the dispatcher transaction together with the inbox. Nothing is
/// sent here (ADR-0012): the <see cref="Notifications.NotificationSender"/> sends it after the commit.
/// </summary>
/// <remarks>
/// The insert is atomic with ON CONFLICT on (video_id, type): a second failure event for the same video (another
/// message id, a reconciler event, a redelivery after a crash) never produces a second e-mail, even when both are
/// handled at the same time. A contact that has not arrived yet does not fail the event: the notification waits
/// for it in the sender, instead of a requeue that would burn the delivery limit in milliseconds (ADR-0007).
/// </remarks>
public sealed partial class VideoProcessingFailedHandler(
    NotificationDbContext db,
    TimeProvider time,
    ILogger<VideoProcessingFailedHandler> logger) : IIntegrationEventHandler
{
    public string EventType => VideoProcessingFailed.EventType;

    public async Task HandleAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        var data = integrationEvent.GetData<VideoProcessingFailed>();

        UserNotification n;
        try
        {
            n = UserNotification.VideoFailed(data.UserId, data.VideoId, data.ErrorCode, data.ErrorMessage, time.GetUtcNow());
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
            INSERT INTO notifications (id, user_id, video_id, type, channel, status, attempts, created_at, error_code, error_message)
            VALUES ({n.Id}, {n.UserId}, {n.VideoId}, {type}, {channel}, {status}, 0, {n.CreatedAt}, {n.ErrorCode}, {n.ErrorMessage})
            ON CONFLICT (video_id, type) DO NOTHING
            """,
            cancellationToken);

        if (inserted == 1)
        {
            LogQueued(n.VideoId, n.UserId, n.ErrorCode!);
        }
        else
        {
            LogAlreadyQueued(n.VideoId, integrationEvent.Id);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Failure e-mail for video {VideoId} queued for user {UserId} ({ErrorCode})")]
    private partial void LogQueued(Guid videoId, Guid userId, string errorCode);

    [LoggerMessage(Level = LogLevel.Information, Message = "Video {VideoId} already has a failure e-mail; message {MessageId} adds nothing")]
    private partial void LogAlreadyQueued(Guid videoId, Guid messageId);
}
