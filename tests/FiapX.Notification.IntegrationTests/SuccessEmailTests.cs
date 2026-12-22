using System.Text.Json;
using FiapX.Notification.Application.Email;
using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Messaging;
using FiapX.Notification.Infrastructure.Messaging.Handlers;
using FiapX.Notification.Infrastructure.Notifications;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Shouldly;

namespace FiapX.Notification.IntegrationTests;

/// <summary>Issue #5: video.processed sends an e-mail only when Notifications:NotifyOnSuccess is true.</summary>
[Collection(ApiCollection.Name)]
public class SuccessEmailTests(ApiFixture fixture)
{
    private static string NewEmail() => $"u{Guid.CreateVersion7():N}@fiapx.dev";

    [Fact]
    public async Task ProcessedVideo_WithFeatureFlagOff_AcksWithoutSendingEmail()
    {
        await using var broker = await Broker.ConnectAsync(fixture.RabbitMqUri());
        await broker.WaitForQueueAsync(RabbitMqTopology.Queue, TimeSpan.FromSeconds(30));

        var (userId, videoId, email) = (Guid.CreateVersion7(), Guid.CreateVersion7(), NewEmail());
        var messageId = Guid.CreateVersion7();

        await broker.PublishEventAsync(Guid.CreateVersion7(), "user.registered", new { userId, email, name = "Ana" });
        await Eventually.TrueAsync(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<NotificationDbContext>()
                .UserContacts.AnyAsync(c => c.UserId == userId);
        }, "contact projected");

        await broker.PublishEventAsync(messageId, "video.processed", new { videoId, userId, frameCount = 12 });

        await Eventually.TrueAsync(async () => await broker.MessageCountAsync(RabbitMqTopology.Queue) == 0, "message acked");
        (await broker.DeadLetteredAsync(RabbitMqTopology.DeadLetterQueue, messageId)).ShouldBeFalse();

        await using var checkScope = fixture.Factory.Services.CreateAsyncScope();
        var db = checkScope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        (await db.Notifications.AsNoTracking().AnyAsync(n => n.VideoId == videoId)).ShouldBeFalse();
        (await fixture.MailpitApi.MessagesToAsync(email)).ShouldBeEmpty();
    }

    [Fact]
    public async Task ProcessedVideo_WithFeatureFlagOn_SendsSuccessEmailToMailpit()
    {
        await using var broker = await Broker.ConnectAsync(fixture.RabbitMqUri());
        await broker.WaitForQueueAsync(RabbitMqTopology.Queue, TimeSpan.FromSeconds(30));

        var (userId, videoId, email) = (Guid.CreateVersion7(), Guid.CreateVersion7(), NewEmail());
        await broker.PublishEventAsync(Guid.CreateVersion7(), "user.registered", new { userId, email, name = "Bia" });
        await Eventually.TrueAsync(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<NotificationDbContext>()
                .UserContacts.AnyAsync(c => c.UserId == userId);
        }, "contact projected");

        await using (var scope = fixture.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            var time = scope.ServiceProvider.GetRequiredService<TimeProvider>();
            var handler = new VideoProcessedHandler(
                db,
                time,
                Options.Create(new NotificationOptions { NotifyOnSuccess = true }),
                NullLogger<VideoProcessedHandler>.Instance);

            using var json = JsonDocument.Parse(JsonSerializer.Serialize(new { videoId, userId, frameCount = 15 }));
            var envelope = new CloudEvent<JsonElement>
            {
                Id = Guid.CreateVersion7(),
                Source = "fiapx/video-processor",
                Type = "video.processed",
                Time = DateTimeOffset.UtcNow,
                Subject = $"videos/{videoId}",
                DataSchema = "fiapx/video.processed/v1",
                Data = json.RootElement.Clone(),
            };

            await handler.HandleAsync(new IntegrationEvent(envelope), CancellationToken.None);
        }

        await Eventually.TrueAsync(async () => (await fixture.MailpitApi.MessagesToAsync(email)).Count == 1, "e-mail in Mailpit");
        var summary = (await fixture.MailpitApi.MessagesToAsync(email)).Single();
        summary.Subject.ShouldBe(VideoCompletedEmail.Subject);
        summary.To.Single().Name.ShouldBe("Bia");
        var message = await fixture.MailpitApi.GetAsync(summary.Id);
        message.Text.ShouldContain($"/videos/{videoId}/download");
        message.Html.ShouldContain("Olá, Bia.");
    }
}
