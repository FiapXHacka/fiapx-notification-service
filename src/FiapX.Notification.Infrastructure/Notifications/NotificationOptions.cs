using System.ComponentModel.DataAnnotations;

namespace FiapX.Notification.Infrastructure.Notifications;

public sealed class NotificationOptions
{
    public const string Section = "Notifications";

    /// <summary>How often the sender looks for PENDING notifications when it found none.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>Send attempts before a notification is given up (FAILED), ADR-0012.</summary>
    [Range(1, 20)]
    public int MaxSendAttempts { get; set; } = 3;

    /// <summary>Wait after the first failed send; each next one doubles it (30 s, 60 s, ...), with ±20% jitter.</summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "01:00:00")]
    public TimeSpan RetryBaseDelay { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Upper bound of the wait between attempts.</summary>
    [Range(typeof(TimeSpan), "00:00:00.001", "1.00:00:00")]
    public TimeSpan RetryMaxDelay { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>
    /// Wait before the next attempt after <paramref name="failedAttempts"/> failures: base × 2^(failures − 1), capped,
    /// spread by <paramref name="jitter"/> (a factor in [0.8, 1.2]) so an SMTP outage does not retry everything at once.
    /// </summary>
    public TimeSpan RetryDelay(int failedAttempts, double jitter)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(failedAttempts, 1);
        var exponential = RetryBaseDelay.TotalMilliseconds * Math.Pow(2, Math.Min(failedAttempts - 1, 30));
        return TimeSpan.FromMilliseconds(Math.Min(exponential, RetryMaxDelay.TotalMilliseconds) * Math.Clamp(jitter, 0.8, 1.2));
    }

    /// <summary>
    /// How long a notification waits for the user's contact (user.registered) before it is given up. The events
    /// come from different services, so the failure can arrive before the contact (eventual consistency).
    /// </summary>
    public TimeSpan ContactWaitTimeout { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>Feature flag: when true, sends an e-mail when a video finishes processing (issue #5).</summary>
    public bool NotifyOnSuccess { get; set; }
}
