using System.ComponentModel.DataAnnotations;

namespace FiapX.Notification.Infrastructure.Notifications;

public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    /// <summary>How often the sender looks for PENDING notifications when it found none.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Send attempts before a notification is given up (FAILED). The backoff between them is issue #4.</summary>
    [Range(1, 20)]
    public int MaxSendAttempts { get; set; } = 3;

    /// <summary>
    /// How long a notification waits for the user's contact (user.registered) before it is given up. The events
    /// come from different services, so the failure can arrive before the contact (eventual consistency).
    /// </summary>
    public TimeSpan ContactWaitTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Feature flag: when true, sends an e-mail when a video finishes processing (issue #5).</summary>
    public bool NotifyOnSuccess { get; set; }
}
