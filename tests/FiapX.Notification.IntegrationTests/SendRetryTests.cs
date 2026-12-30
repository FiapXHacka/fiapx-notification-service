using System.Collections.Concurrent;
using FiapX.Notification.Application.Email;
using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Shouldly;

namespace FiapX.Notification.IntegrationTests;

/// <summary>
/// Issue #4 (ADR-0012): an SMTP outage neither loses the notification nor retries it in a tight loop. Each test runs
/// a host on its own database and without consumers, so the fixture's sender never touches its rows.
/// </summary>
[Collection(ApiCollection.Name)]
public sealed class SendRetryTests(ApiFixture fixture)
{
    private static readonly TimeSpan BaseDelay = TimeSpan.FromMilliseconds(400);

    private async Task<WebApplicationFactory<Program>> HostAsync(Action<IWebHostBuilder> configure)
    {
        var database = $"retry_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(fixture.Postgres.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"CREATE DATABASE {database}", admin);
            await create.ExecuteNonQueryAsync();
        }

        var factory = fixture.Factory.WithWebHostBuilder(builder =>
        {
            builder.UseSetting("ConnectionStrings:Postgres", fixture.PostgresConnectionString(database));
            builder.UseSetting("Notifications:RetryBaseDelay", BaseDelay.ToString());
            builder.UseSetting("Notifications:RetryMaxDelay", "00:00:05");
            builder.UseSetting("Notifications:PollInterval", "00:00:00.100");
            builder.ConfigureTestServices(services => services.RemoveAll<IIntegrationEventHandler>()); // no consumer
            configure(builder);
        });
        _ = factory.Server; // migrations run, the sender starts
        return factory;
    }

    private static async Task<Guid> QueueFailureEmailAsync(IServiceProvider services, string email)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        var (userId, now) = (Guid.CreateVersion7(), DateTimeOffset.UtcNow);
        var notification = UserNotification.VideoFailed(userId, Guid.CreateVersion7(), "INVALID_VIDEO", "inválido", now);
        db.UserContacts.Add(UserContact.Create(userId, email, "Ana", now));
        db.Notifications.Add(notification);
        await db.SaveChangesAsync();
        return notification.Id;
    }

    private static async Task<UserNotification> ReadAsync(IServiceProvider services, Guid id)
    {
        await using var scope = services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().Notifications.AsNoTracking().SingleAsync(n => n.Id == id);
    }

    [Fact]
    public async Task With_the_smtp_server_down_it_backs_off_and_gives_up_after_three_attempts()
    {
        // Nothing listens on port 1: every send fails to connect.
        await using var factory = await HostAsync(b => b.UseSetting("Smtp:Port", "1"));
        var started = DateTimeOffset.UtcNow;

        var id = await QueueFailureEmailAsync(factory.Services, $"u{Guid.CreateVersion7():N}@fiapx.dev");

        // After the first failure it stays PENDING, scheduled for later, with the error recorded.
        await Eventually.TrueAsync(async () => (await ReadAsync(factory.Services, id)).Attempts >= 1, "first attempt");
        var waiting = await ReadAsync(factory.Services, id);
        if (waiting.Status == NotificationStatus.Pending)
        {
            waiting.NextAttemptAt.ShouldNotBeNull();
            waiting.NextAttemptAt!.Value.ShouldBeGreaterThan(started);
            waiting.LastError.ShouldNotBeNullOrWhiteSpace();
        }

        await Eventually.TrueAsync(async () => (await ReadAsync(factory.Services, id)).Status == NotificationStatus.Failed, "given up");
        var failed = await ReadAsync(factory.Services, id);
        failed.Attempts.ShouldBe(3);
        failed.LastError.ShouldNotBeNullOrWhiteSpace();
        failed.NextAttemptAt.ShouldBeNull();
        failed.SentAt.ShouldBeNull();
        // Two waits between the three attempts: base + 2 × base, each at least 80% (jitter).
        (DateTimeOffset.UtcNow - started).ShouldBeGreaterThan((BaseDelay + (2 * BaseDelay)) * 0.8);
    }

    [Fact]
    public async Task When_the_smtp_server_comes_back_the_e_mail_is_sent_after_the_backoff()
    {
        var sender = new FlakySender(failures: 2);
        await using var factory = await HostAsync(b => b.ConfigureTestServices(s =>
        {
            s.RemoveAll<IEmailSender>();
            s.AddSingleton<IEmailSender>(sender);
        }));

        var email = $"u{Guid.CreateVersion7():N}@fiapx.dev";
        var id = await QueueFailureEmailAsync(factory.Services, email);

        await Eventually.TrueAsync(async () => (await ReadAsync(factory.Services, id)).Status == NotificationStatus.Sent, "sent");
        var sent = await ReadAsync(factory.Services, id);
        sent.Attempts.ShouldBe(3);
        sent.LastError.ShouldBeNull();
        sent.NextAttemptAt.ShouldBeNull();

        var calls = sender.Calls.ToArray();
        calls.Length.ShouldBe(3);
        sender.Delivered.ShouldBe([email]);
        // Backoff, not a tight loop: ~base, then ~2 × base between the attempts (jitter ±20%).
        (calls[1] - calls[0]).ShouldBeGreaterThan(BaseDelay * 0.8);
        (calls[2] - calls[1]).ShouldBeGreaterThan(2 * BaseDelay * 0.8);
    }

    private sealed class FlakySender(int failures) : IEmailSender
    {
        private int _failuresLeft = failures;

        public ConcurrentQueue<DateTimeOffset> Calls { get; } = new();

        public ConcurrentQueue<string> Delivered { get; } = new();

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            Calls.Enqueue(DateTimeOffset.UtcNow);
            if (Interlocked.Decrement(ref _failuresLeft) >= 0)
            {
                throw new IOException("SMTP 421 service not available");
            }

            Delivered.Enqueue(message.ToAddress);
            return Task.CompletedTask;
        }
    }
}
