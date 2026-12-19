using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Messaging;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace FiapX.Notification.IntegrationTests;

/// <summary>Issue #2: user.registered → user_contacts, idempotent and safe against out-of-order delivery.</summary>
[Collection(ApiCollection.Name)]
public class UserContactProjectionTests(ApiFixture fixture)
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    private async Task<Broker> ConnectAsync()
    {
        var broker = await Broker.ConnectAsync(fixture.RabbitMqUri());
        await broker.WaitForQueueAsync(RabbitMqTopology.Queue, TimeSpan.FromSeconds(30));
        return broker;
    }

    private async Task<UserContact?> ContactAsync(Guid userId)
    {
        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        return await db.UserContacts.AsNoTracking().FirstOrDefaultAsync(c => c.UserId == userId);
    }

    private async Task WaitUntilProcessedAsync(Broker broker, Guid messageId)
    {
        await Eventually.TrueAsync(async () =>
        {
            await using var scope = fixture.Factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
            return await db.InboxMessages.AnyAsync(m => m.MessageId == messageId);
        }, $"message {messageId} processed");
        (await broker.MessageCountAsync(RabbitMqTopology.Queue)).ShouldBe(0u);
    }

    [Fact]
    public async Task UserRegistered_CreatesTheContact_WithTheEventTime()
    {
        await using var broker = await ConnectAsync();
        var userId = Guid.CreateVersion7();
        var messageId = Guid.CreateVersion7();
        var inBrasilia = T0.ToOffset(TimeSpan.FromHours(-3)); // any offset is valid in a CloudEvent

        await broker.PublishEventAsync(messageId, "user.registered", new { userId, email = " ana@fiapx.dev ", name = "Ana" }, inBrasilia);
        await WaitUntilProcessedAsync(broker, messageId);

        var contact = (await ContactAsync(userId)).ShouldNotBeNull();
        contact.Email.ShouldBe("ana@fiapx.dev");
        contact.Name.ShouldBe("Ana");
        contact.UpdatedAt.ShouldBe(T0);
    }

    [Fact]
    public async Task NewerEvent_UpdatesTheContact()
    {
        await using var broker = await ConnectAsync();
        var userId = Guid.CreateVersion7();
        var first = Guid.CreateVersion7();
        var second = Guid.CreateVersion7();

        await broker.PublishEventAsync(first, "user.registered", new { userId, email = "ana@fiapx.dev", name = "Ana" }, T0);
        await WaitUntilProcessedAsync(broker, first);
        await broker.PublishEventAsync(second, "user.registered", new { userId, email = "ana.souza@fiapx.dev", name = "Ana Souza" }, T0.AddMinutes(1));
        await WaitUntilProcessedAsync(broker, second);

        var contact = (await ContactAsync(userId)).ShouldNotBeNull();
        contact.Email.ShouldBe("ana.souza@fiapx.dev");
        contact.UpdatedAt.ShouldBe(T0.AddMinutes(1));
    }

    [Fact]
    public async Task OlderEventArrivingLate_DoesNotOverwriteTheContact_AndIsAcked()
    {
        await using var broker = await ConnectAsync();
        var userId = Guid.CreateVersion7();
        var newer = Guid.CreateVersion7();
        var older = Guid.CreateVersion7();

        await broker.PublishEventAsync(newer, "user.registered", new { userId, email = "new@fiapx.dev", name = "New" }, T0.AddMinutes(5));
        await WaitUntilProcessedAsync(broker, newer);
        await broker.PublishEventAsync(older, "user.registered", new { userId, email = "old@fiapx.dev", name = "Old" }, T0);
        await WaitUntilProcessedAsync(broker, older);

        var contact = (await ContactAsync(userId)).ShouldNotBeNull();
        contact.Email.ShouldBe("new@fiapx.dev");
        (await broker.DeadLetteredAsync(RabbitMqTopology.DeadLetterQueue, older)).ShouldBeFalse();
    }

    [Fact]
    public async Task ConcurrentMessagesForTheSameUser_EndWithTheNewestData_WithoutRetries()
    {
        await using var broker = await ConnectAsync();
        var userId = Guid.CreateVersion7();
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.CreateVersion7()).ToList();

        // ConsumerConcurrency=4: the four run at once. A read-then-write would collide on the primary key or let an
        // older event commit last (lost update).
        await Task.WhenAll(ids.Select((id, i) =>
            broker.PublishEventAsync(id, "user.registered", new { userId, email = $"u{i}@fiapx.dev", name = "U" }, T0.AddSeconds(i))));
        foreach (var id in ids)
        {
            await WaitUntilProcessedAsync(broker, id);
        }

        var contact = (await ContactAsync(userId)).ShouldNotBeNull();
        contact.Email.ShouldBe("u3@fiapx.dev", "the newest event wins whatever the processing order");
        ids.ShouldAllBe(id => CountingUserRegisteredHandler.Attempts[id] == 1, "the upsert never conflicts, so nothing is retried");
        foreach (var id in ids)
        {
            (await broker.DeadLetteredAsync(RabbitMqTopology.DeadLetterQueue, id)).ShouldBeFalse();
        }
    }
}
