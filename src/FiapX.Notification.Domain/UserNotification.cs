namespace FiapX.Notification.Domain;

public enum NotificationType
{
    VideoFailed,
    VideoCompleted,
}

public enum NotificationStatus
{
    Pending,
    Sent,
    Failed,
}

public enum NotificationChannel
{
    Email,
}

/// <summary>
/// One message sent (or to be sent) to a user about a video.
/// (video id, type) is unique, so the same event never produces two e-mails (ADR-0012).
/// </summary>
public sealed class UserNotification
{
    private UserNotification()
    {
    }

    public Guid Id { get; private set; }
    public Guid UserId { get; private set; }
    public Guid VideoId { get; private set; }
    public NotificationType Type { get; private set; }
    public NotificationChannel Channel { get; private set; }
    public NotificationStatus Status { get; private set; }
    public int Attempts { get; private set; }
    public string? LastError { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset? SentAt { get; private set; }

    /// <summary>While PENDING after a failed send: not before this instant (exponential backoff, ADR-0012).</summary>
    public DateTimeOffset? NextAttemptAt { get; private set; }

    /// <summary>Contract error code of a failed video (video.processing-failed); null for other types.</summary>
    public string? ErrorCode { get; private set; }

    /// <summary>User-safe reason published by the worker; null for other types.</summary>
    public string? ErrorMessage { get; private set; }

    /// <summary>The user must hear that the video failed and why (RF-05).</summary>
    public static UserNotification VideoFailed(Guid userId, Guid videoId, string errorCode, string errorMessage, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(errorCode);
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);
        var notification = Create(userId, videoId, NotificationType.VideoFailed, now);
        notification.ErrorCode = errorCode.Trim();
        notification.ErrorMessage = errorMessage.Trim();
        return notification;
    }

    public static UserNotification Create(Guid userId, Guid videoId, NotificationType type, DateTimeOffset now)
    {
        if (userId == Guid.Empty)
        {
            throw new ArgumentException("User id is required.", nameof(userId));
        }

        if (videoId == Guid.Empty)
        {
            throw new ArgumentException("Video id is required.", nameof(videoId));
        }

        return new UserNotification
        {
            Id = Guid.CreateVersion7(now),
            UserId = userId,
            VideoId = videoId,
            Type = type,
            Channel = NotificationChannel.Email,
            Status = NotificationStatus.Pending,
            CreatedAt = now,
        };
    }

    public void MarkSent(DateTimeOffset now)
    {
        EnsurePending();
        Attempts++;
        Status = NotificationStatus.Sent;
        SentAt = now;
        LastError = null;
        NextAttemptAt = null;
    }

    /// <summary>
    /// Records a failed attempt. It stays PENDING until <paramref name="retryAt"/>; after <paramref name="maxAttempts"/>
    /// it is given up (FAILED).
    /// </summary>
    public void RecordFailure(string error, int maxAttempts, DateTimeOffset retryAt)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(error);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);
        EnsurePending();
        Attempts++;
        LastError = error;
        if (Attempts >= maxAttempts)
        {
            Status = NotificationStatus.Failed;
            NextAttemptAt = null;
        }
        else
        {
            NextAttemptAt = retryAt;
        }
    }

    /// <summary>Stops trying without an attempt (e.g. the user has no contact): the notification can never be sent.</summary>
    public void GiveUp(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        EnsurePending();
        Status = NotificationStatus.Failed;
        LastError = reason;
        NextAttemptAt = null;
    }

    private void EnsurePending()
    {
        if (Status != NotificationStatus.Pending)
        {
            throw new InvalidOperationException($"Notification {Id} is already {Status}.");
        }
    }
}
