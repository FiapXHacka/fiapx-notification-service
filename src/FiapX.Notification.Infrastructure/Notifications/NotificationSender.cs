using FiapX.Notification.Application.Email;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace FiapX.Notification.Infrastructure.Notifications;

/// <summary>
/// Sends the PENDING notifications, outside the consumer transaction (ADR-0012). One notification per transaction:
/// the row is locked with FOR UPDATE SKIP LOCKED, so several replicas never send the same e-mail, and it is marked
/// SENT in the same transaction right after the provider accepted it. A crash between the two is the only window
/// for a duplicate e-mail, accepted in ADR-0012.
/// </summary>
/// <remarks>
/// Only notifications whose contact already exists are picked, so a user whose user.registered is late does not
/// block the queue. After <see cref="NotificationOptions.ContactWaitTimeout"/> without a contact, the notification
/// is given up. A failed send stays PENDING with <c>next_attempt_at</c> set by an exponential backoff, so an SMTP
/// outage neither loses the notification nor retries it in a tight loop; after
/// <see cref="NotificationOptions.MaxSendAttempts"/> it is FAILED (ADR-0012). The wait is in the row, so it survives a
/// restart and does not hold the sender while it lasts.
/// </remarks>
public sealed partial class NotificationSender(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationOptions> options,
    TimeProvider time,
    NotificationMetrics metrics,
    ILogger<NotificationSender> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SendPendingAsync(stoppingToken);
                await Task.Delay(options.Value.PollInterval, time, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // The database may be down for a while: log and try again on the next round.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogRoundFailed(ex);
                await Task.Delay(options.Value.PollInterval, time, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    /// <summary>Handles every notification that is due now; returns how many were.</summary>
    internal async Task<int> SendPendingAsync(CancellationToken cancellationToken)
    {
        var handled = 0;
        while (await HandleNextAsync(cancellationToken) is { } outcome)
        {
            metrics.Record(outcome.Status, outcome.Type); // after the commit: a rolled-back attempt is not counted
            handled++;
        }

        return handled;
    }

    private sealed record Outcome(string Status, NotificationType Type);

    private async Task<Outcome?> HandleNextAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        var sender = scope.ServiceProvider.GetRequiredService<IEmailSender>();
        var settings = options.Value;

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async ct =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            var pending = EnumNames.ToDatabase(NotificationStatus.Pending);
            var now = time.GetUtcNow();
            var contactDeadline = now - settings.ContactWaitTimeout;
            var candidates = await db.Notifications
                .FromSql($"""
                    SELECT n.* FROM notifications n
                     WHERE n.status = {pending}
                       AND (n.next_attempt_at IS NULL OR n.next_attempt_at <= {now})
                       AND (EXISTS (SELECT 1 FROM user_contacts c WHERE c.user_id = n.user_id) OR n.created_at < {contactDeadline})
                     ORDER BY n.created_at
                     LIMIT 1
                     FOR UPDATE OF n SKIP LOCKED
                    """)
                .ToListAsync(ct);
            if (candidates is not [var notification])
            {
                return null;
            }

            var contact = await db.UserContacts.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == notification.UserId, ct);
            if (contact is null)
            {
                notification.GiveUp($"no contact for user {notification.UserId} after {settings.ContactWaitTimeout}");
                LogNoContact(notification.Id, notification.UserId);
            }
            else
            {
                await SendAsync(sender, notification, contact, settings, ct);
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return new Outcome(notification.Status switch
            {
                NotificationStatus.Sent => "sent",
                NotificationStatus.Failed => "failed",
                _ => "retry",
            }, notification.Type);
        }, cancellationToken);
    }

    private async Task SendAsync(
        IEmailSender sender,
        UserNotification notification,
        UserContact contact,
        NotificationOptions settings,
        CancellationToken cancellationToken)
    {
        var email = notification.Type switch
        {
            NotificationType.VideoFailed => VideoFailedEmail.Build(
                contact.Email,
                contact.Name,
                notification.VideoId,
                notification.ErrorCode ?? string.Empty,
                notification.ErrorMessage ?? string.Empty),
            NotificationType.VideoCompleted => VideoCompletedEmail.Build(
                contact.Email,
                contact.Name,
                notification.VideoId),
            _ => null,
        };

        if (email is null)
        {
            notification.GiveUp($"no e-mail template for {notification.Type}");
            return;
        }

        try
        {
            await sender.SendAsync(email, cancellationToken);
            notification.MarkSent(time.GetUtcNow());
            LogSent(notification.Id, notification.VideoId, notification.Type);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var retryAt = time.GetUtcNow() + settings.RetryDelay(notification.Attempts + 1, 0.8 + (0.4 * Random.Shared.NextDouble()));
            notification.RecordFailure(ex.Message, settings.MaxSendAttempts, retryAt);
            if (notification.Status == NotificationStatus.Failed)
            {
                LogSendGivenUp(ex, notification.Id, notification.Attempts);
            }
            else
            {
                LogSendFailed(ex, notification.Id, notification.Attempts, settings.MaxSendAttempts, retryAt);
            }
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {NotificationId} ({Type}) for video {VideoId} sent")]
    private partial void LogSent(Guid notificationId, Guid videoId, NotificationType type);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending notification {NotificationId} failed (attempt {Attempt} of {MaxAttempts}); next attempt at {RetryAt}")]
    private partial void LogSendFailed(Exception exception, Guid notificationId, int attempt, int maxAttempts, DateTimeOffset retryAt);

    [LoggerMessage(Level = LogLevel.Error, Message = "Giving up notification {NotificationId} after {Attempts} failed sends")]
    private partial void LogSendGivenUp(Exception exception, Guid notificationId, int attempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Giving up notification {NotificationId}: user {UserId} has no contact (user.registered never arrived)")]
    private partial void LogNoContact(Guid notificationId, Guid userId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notification round failed; retrying on the next one")]
    private partial void LogRoundFailed(Exception exception);
}
