using FiapX.Notification.Application.Email;
using FiapX.Notification.Application.Messaging;
using FiapX.Notification.Infrastructure.Email;
using FiapX.Notification.Infrastructure.Messaging;
using FiapX.Notification.Infrastructure.Messaging.Handlers;
using FiapX.Notification.Infrastructure.Notifications;
using FiapX.Notification.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using AmazonSimpleEmailV2Client = Amazon.SimpleEmailV2.AmazonSimpleEmailServiceV2Client;
using IAmazonSimpleEmailServiceV2 = Amazon.SimpleEmailV2.IAmazonSimpleEmailServiceV2;

namespace FiapX.Notification.Infrastructure;

public static class DependencyInjection
{
    public const string ReadyTag = "ready";

    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.");
        services.AddDbContext<NotificationDbContext>(o => o
            .UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure())
            .UseSnakeCaseNamingConvention());

        services.AddOptions<RabbitMqOptions>()
            .Bind(configuration.GetSection(RabbitMqOptions.Section))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<RabbitMqConnection>();
        services.AddSingleton<MessageDispatcher>();
        services.AddScoped<IIntegrationEventHandler, UserRegisteredHandler>();
        services.AddScoped<IIntegrationEventHandler, VideoProcessingFailedHandler>();
        services.AddScoped<IIntegrationEventHandler, VideoProcessedHandler>();

        // E-mail is sent after the consumer commit, by a separate loop (ADR-0012).
        var emailProvider = configuration[$"{EmailOptions.Section}:Provider"]?.Trim();
        emailProvider = string.IsNullOrEmpty(emailProvider) ? "Smtp" : emailProvider;
        services.AddOptions<EmailOptions>()
            .Bind(configuration.GetSection(EmailOptions.Section))
            .Configure(options => options.Provider = emailProvider)
            .Validate(options =>
                string.Equals(options.Provider, "Smtp", StringComparison.OrdinalIgnoreCase)
                || string.Equals(options.Provider, "Ses", StringComparison.OrdinalIgnoreCase),
                "Email:Provider must be either 'Smtp' or 'Ses'.")
            .Validate(options =>
                !string.Equals(options.Provider, "Ses", StringComparison.OrdinalIgnoreCase)
                || !string.IsNullOrWhiteSpace(options.From),
                "Email:From is required when Email:Provider is 'Ses'.")
            .ValidateOnStart();
        if (string.Equals(emailProvider, "Smtp", StringComparison.OrdinalIgnoreCase))
        {
            services.AddOptions<SmtpOptions>()
                .Bind(configuration.GetSection(SmtpOptions.Section))
                .ValidateDataAnnotations()
                .ValidateOnStart();
            services.AddSingleton<IEmailSender, SmtpEmailSender>();
        }
        else if (string.Equals(emailProvider, "Ses", StringComparison.OrdinalIgnoreCase))
        {
            services.AddSingleton<IAmazonSimpleEmailServiceV2, AmazonSimpleEmailV2Client>();
            services.AddSingleton<IEmailSender, SesEmailSender>();
        }
        else
        {
            throw new InvalidOperationException("Email:Provider must be either 'Smtp' or 'Ses'.");
        }
        services.AddOptions<NotificationOptions>().Bind(configuration.GetSection(NotificationOptions.Section)).ValidateDataAnnotations().ValidateOnStart();
        services.AddHostedService<NotificationSender>();
        // Starts consuming only if at least one IIntegrationEventHandler is registered (see RabbitMqConsumer).
        services.AddHostedService<RabbitMqConsumer>();

        services.AddHealthChecks()
            .AddDbContextCheck<NotificationDbContext>("postgres", tags: [ReadyTag])
            // Degraded answers 200: a broker outage must not take every pod out of the load balancer, because the
            // service keeps working without it (system design 2.7). The timeout keeps the probe fast meanwhile.
            .AddCheck<RabbitMqHealthCheck>("rabbitmq", HealthStatus.Degraded, [ReadyTag], TimeSpan.FromSeconds(2));

        return services;
    }

    /// <summary>
    /// Applies pending EF Core migrations (Database:MigrateOnStartup, e.g. in docker-compose). Safe with several replicas
    /// starting together thanks to <see cref="MigrationLock"/> (the built-in Npgsql lock alone is not, see there).
    /// </summary>
    public static async Task MigrateDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<NotificationDbContext>().MigrateWithLockAsync(cancellationToken);
    }
}
