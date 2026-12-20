using FiapX.Notification.Application.Email;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Messaging;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace FiapX.Notification.IntegrationTests;

/// <summary>Issue #3: video.processing-failed → one e-mail in Mailpit, sent after the consumer commit (ADR-0012).</summary>
[Collection(ApiCollection.Name)]
public class FailureEmailTests(ApiFixture fixture)
{
    private async Task<Broker> ConnectAsync()
    {
        var broker = await Broker.ConnectAsync(fixture.RabbitMqUri());
        await broker.WaitForQueueAsync(RabbitMqTopology.Queue, TimeSpan.FromSeconds(30));
        return broker;
    }

    private async Task<List<UserNotification>> NotificationsAsync(Guid videoId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        return await db.Notifications.AsNoTracking().Where(n => n.VideoId == videoId).ToListAsync();
    }

    private static async Task RegisterAsync(Broker broker, Guid userId, string email, string name) =>
        await broker.PublishEventAsync(Guid.CreateVersion7(), "user.registered", new { userId, email, name });

    private static Task FailAsync(Broker broker, Guid videoId, Guid userId, string errorCode = "VIDEO_TOO_LONG", Guid? messageId = null) =>
        broker.PublishEventAsync(messageId ?? Guid.CreateVersion7(), "video.processing-failed",
            new { videoId, userId, errorCode, errorMessage = "o vídeo tem 601 s; o limite é 600 s", attempt = 1 });

    private static string NewEmail() => $"u{Guid.CreateVersion7():N}@fiapx.dev";

    [Fact]
    public async Task FailedVideo_SendsOneEmailWithTheFriendlyReason()
    {
        await using var broker = await ConnectAsync();
        var (userId, videoId, email) = (Guid.CreateVersion7(), Guid.CreateVersion7(), NewEmail());
        await RegisterAsync(broker, userId, email, "Ana");
        await Eventually.TrueAsync(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().UserContacts.AnyAsync(c => c.UserId == userId);
        }, "contact projected");

        await FailAsync(broker, videoId, userId);

        await Eventually.TrueAsync(async () => (await fixture.MailpitApi.MessagesToAsync(email)).Count == 1, "e-mail in Mailpit");
        var summary = (await fixture.MailpitApi.MessagesToAsync(email)).Single();
        summary.Subject.ShouldBe(VideoFailedEmail.Subject);
        summary.To.Single().Name.ShouldBe("Ana");
        var message = await fixture.MailpitApi.GetAsync(summary.Id);
        message.Text.ShouldContain("duração máxima");
        message.Text.ShouldContain(videoId.ToString());
        message.Html.ShouldContain("Olá, Ana.");

        await Eventually.TrueAsync(async () => (await NotificationsAsync(videoId)).Single().Status == NotificationStatus.Sent, "marked SENT");
        var notification = (await NotificationsAsync(videoId)).Single();
        notification.ErrorCode.ShouldBe("VIDEO_TOO_LONG");
        notification.Attempts.ShouldBe(1);
        notification.SentAt.ShouldNotBeNull();
    }

    [Fact]
    public async Task SeveralFailureEventsForTheSameVideo_SendOnlyOneEmail()
    {
        await using var broker = await ConnectAsync();
        var (userId, videoId, email) = (Guid.CreateVersion7(), Guid.CreateVersion7(), NewEmail());
        await RegisterAsync(broker, userId, email, "Bia");

        // Different message ids (e.g. the worker and the reconciler), handled at the same time.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => FailAsync(broker, videoId, userId)));

        await Eventually.TrueAsync(async () => (await NotificationsAsync(videoId)).SingleOrDefault()?.Status == NotificationStatus.Sent, "sent");
        await Eventually.TrueAsync(async () => await broker.MessageCountAsync(RabbitMqTopology.Queue) == 0, "all acked");
        await Task.Delay(TimeSpan.FromSeconds(1)); // a second e-mail, if any, would show up meanwhile
        (await fixture.MailpitApi.MessagesToAsync(email)).Count.ShouldBe(1);
        (await NotificationsAsync(videoId)).Count.ShouldBe(1);
    }

    [Fact]
    public async Task FailureBeforeTheContact_IsAckedAndSentWhenTheContactArrives()
    {
        await using var broker = await ConnectAsync();
        var (userId, videoId, email) = (Guid.CreateVersion7(), Guid.CreateVersion7(), NewEmail());
        var messageId = Guid.CreateVersion7();

        await FailAsync(broker, videoId, userId, "INVALID_VIDEO", messageId);

        // Acked and waiting, not requeued nor dead-lettered.
        await Eventually.TrueAsync(async () => (await NotificationsAsync(videoId)).Count == 1, "notification recorded");
        (await broker.MessageCountAsync(RabbitMqTopology.Queue)).ShouldBe(0u);
        (await broker.DeadLetteredAsync(RabbitMqTopology.DeadLetterQueue, messageId)).ShouldBeFalse();
        (await NotificationsAsync(videoId)).Single().Status.ShouldBe(NotificationStatus.Pending);

        await RegisterAsync(broker, userId, email, "Caio");

        await Eventually.TrueAsync(async () => (await fixture.MailpitApi.MessagesToAsync(email)).Count == 1, "e-mail after the contact arrived");
        var message = await fixture.MailpitApi.GetAsync((await fixture.MailpitApi.MessagesToAsync(email)).Single().Id);
        message.Text.ShouldContain("não é um vídeo válido");
    }

    [Fact]
    public async Task ContactThatNeverArrives_GivesUpAfterTheTimeout()
    {
        await using var broker = await ConnectAsync();
        var (userId, videoId) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        await FailAsync(broker, videoId, userId);

        await Eventually.TrueAsync(async () => (await NotificationsAsync(videoId)).SingleOrDefault()?.Status == NotificationStatus.Failed,
            "given up");
        var notification = (await NotificationsAsync(videoId)).Single();
        notification.Attempts.ShouldBe(0, "nothing was sent");
        notification.LastError.ShouldNotBeNull().ShouldContain("no contact");
    }

    [Fact]
    public async Task InvalidFailureEvent_GoesToTheDlq()
    {
        await using var broker = await ConnectAsync();
        var messageId = Guid.CreateVersion7();

        await broker.PublishEventAsync(messageId, "video.processing-failed",
            new { videoId = Guid.CreateVersion7(), userId = Guid.CreateVersion7(), errorCode = "", errorMessage = "x" });

        await Eventually.TrueAsync(() => broker.DeadLetteredAsync(RabbitMqTopology.DeadLetterQueue, messageId), "rejected to the DLQ");
    }

    [Fact]
    public async Task VideoProcessed_IsAckedWithoutAnEmail()
    {
        await using var broker = await ConnectAsync();
        var (messageId, videoId) = (Guid.CreateVersion7(), Guid.CreateVersion7());

        await broker.PublishEventAsync(messageId, "video.processed", new
        {
            videoId, userId = Guid.CreateVersion7(), frameCount = 3,
            result = new { bucket = "b", key = "k" },
        });

        await Eventually.TrueAsync(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().InboxMessages.AnyAsync(m => m.MessageId == messageId);
        }, "acked through the inbox");
        (await broker.DeadLetteredAsync(RabbitMqTopology.DeadLetterQueue, messageId)).ShouldBeFalse();
        (await NotificationsAsync(videoId)).ShouldBeEmpty();
    }
}
