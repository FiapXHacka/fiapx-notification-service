using System.Diagnostics.Metrics;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Notifications;
using Microsoft.Extensions.DependencyInjection;
using Shouldly;

namespace FiapX.Notification.UnitTests.Notifications;

public sealed class RetryBackoffTests
{
    private static readonly NotificationOptions Defaults = new();

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 60)]
    [InlineData(3, 120)]
    public void The_wait_doubles_after_each_failure(int failures, int seconds) =>
        Defaults.RetryDelay(failures, jitter: 1).ShouldBe(TimeSpan.FromSeconds(seconds));

    [Fact]
    public void The_wait_is_capped()
    {
        Defaults.RetryDelay(10, jitter: 1).ShouldBe(TimeSpan.FromMinutes(10));
        Defaults.RetryDelay(int.MaxValue, jitter: 1).ShouldBe(TimeSpan.FromMinutes(10));
    }

    [Theory]
    [InlineData(0.0, 24)]
    [InlineData(0.8, 24)]
    [InlineData(1.2, 36)]
    [InlineData(5.0, 36)]
    public void Jitter_stays_within_20_percent(double jitter, int seconds) =>
        Defaults.RetryDelay(1, jitter).ShouldBe(TimeSpan.FromSeconds(seconds));

    [Fact]
    public void Failures_start_at_one() =>
        Should.Throw<ArgumentOutOfRangeException>(() => Defaults.RetryDelay(0, 1));

    [Fact]
    public void Outcomes_are_counted_by_status_and_type()
    {
        using var services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        using var metrics = new NotificationMetrics(services.GetRequiredService<IMeterFactory>());
        var seen = new List<(long Value, string? Status, string? Type)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, l) =>
        {
            if (instrument.Meter.Name == NotificationMetrics.MeterName && instrument.Name == "fiapx.notifications")
            {
                l.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, value, tags, _) =>
        {
            var dict = tags.ToArray().ToDictionary(t => t.Key, t => t.Value as string);
            seen.Add((value, dict.GetValueOrDefault("status"), dict.GetValueOrDefault("type")));
        });
        listener.Start();

        metrics.Record("retry", NotificationType.VideoFailed);
        metrics.Record("sent", NotificationType.VideoFailed);

        seen.ShouldBe([(1, "retry", "VIDEO_FAILED"), (1, "sent", "VIDEO_FAILED")]);
    }
}
