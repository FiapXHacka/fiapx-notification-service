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
/// is given up. A failed send is retried on the next round (a full backoff is issue #4).
/// </remarks>
public sealed partial class NotificationSender(
    IServiceScopeFactory scopeFactory,
    IOptions<NotificationOptions> options,
    TimeProvider time,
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

    /// <summary>Handles every notification that can be handled now; returns how many were.</summary>
    internal async Task<int> SendPendingAsync(CancellationToken cancellationToken)
    {
        // A notification that failed in this round waits for the next one, instead of being retried in a tight loop.
        var failedThisRound = new List<Guid>();
        var handled = 0;
        while (await HandleNextAsync(failedThisRound, cancellationToken))
        {
            handled++;
        }

        return handled;
    }

    private async Task<bool> HandleNextAsync(List<Guid> skip, CancellationToken cancellationToken)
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
            var contactDeadline = time.GetUtcNow() - settings.ContactWaitTimeout;
            var skipIds = skip.ToArray();
            var candidates = await db.Notifications
                .FromSql($"""
                    SELECT n.* FROM notifications n
                     WHERE n.status = {pending}
                       AND NOT (n.id = ANY({skipIds}))
                       AND (EXISTS (SELECT 1 FROM user_contacts c WHERE c.user_id = n.user_id) OR n.created_at < {contactDeadline})
                     ORDER BY n.created_at
                     LIMIT 1
                     FOR UPDATE OF n SKIP LOCKED
                    """)
                .ToListAsync(ct);
            if (candidates is not [var notification])
            {
                return false;
            }

            var contact = await db.UserContacts.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == notification.UserId, ct);
            if (contact is null)
            {
                notification.GiveUp($"no contact for user {notification.UserId} after {settings.ContactWaitTimeout}");
                LogNoContact(notification.Id, notification.UserId);
            }
            else
            {
                await SendAsync(sender, notification, contact, settings, skip, ct);
            }

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return true;
        }, cancellationToken);
    }

    private async Task SendAsync(
        IEmailSender sender,
        UserNotification notification,
        UserContact contact,
        NotificationOptions settings,
        List<Guid> skip,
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
            notification.RecordFailure(ex.Message, settings.MaxSendAttempts);
            skip.Add(notification.Id);
            LogSendFailed(ex, notification.Id, notification.Attempts, settings.MaxSendAttempts);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Notification {NotificationId} ({Type}) for video {VideoId} sent")]
    private partial void LogSent(Guid notificationId, Guid videoId, NotificationType type);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Sending notification {NotificationId} failed (attempt {Attempt} of {MaxAttempts})")]
    private partial void LogSendFailed(Exception exception, Guid notificationId, int attempt, int maxAttempts);

    [LoggerMessage(Level = LogLevel.Error, Message = "Giving up notification {NotificationId}: user {UserId} has no contact (user.registered never arrived)")]
    private partial void LogNoContact(Guid notificationId, Guid userId);

    [LoggerMessage(Level = LogLevel.Error, Message = "Notification round failed; retrying on the next one")]
    private partial void LogRoundFailed(Exception exception);
}
