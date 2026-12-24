using System.Diagnostics.Metrics;
using FiapX.Notification.Domain;
using FiapX.Notification.Infrastructure.Persistence;

namespace FiapX.Notification.Infrastructure.Notifications;

/// <summary>
/// Meter <see cref="MeterName"/>: <c>fiapx.notifications{status, type}</c>, exported to Prometheus as
/// <c>fiapx_notifications_total</c>. <c>status</c> is <c>sent</c>, <c>retry</c> (a failed attempt that will be tried
/// again) or <c>failed</c> (given up). Recorded only after the transaction committed.
/// </summary>
public sealed class NotificationMetrics : IDisposable
{
    public const string MeterName = "FiapX.Notification";

    private readonly Meter _meter;
    private readonly Counter<long> _notifications;

    public NotificationMetrics(IMeterFactory meterFactory)
    {
        ArgumentNullException.ThrowIfNull(meterFactory);
        _meter = meterFactory.Create(MeterName);
        _notifications = _meter.CreateCounter<long>("fiapx.notifications", description: "Notification outcomes by status and type");
    }

    internal void Record(string status, NotificationType type) =>
        _notifications.Add(1,
            new KeyValuePair<string, object?>("status", status),
            new KeyValuePair<string, object?>("type", EnumNames.ToDatabase(type)));

    public void Dispose() => _meter.Dispose();
}
