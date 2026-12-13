using System.ComponentModel.DataAnnotations;
using MailKit.Security;

namespace FiapX.Notification.Infrastructure.Email;

/// <summary>SMTP provider: Mailpit in docker-compose, the Amazon SES SMTP interface on AWS (ADR-0012).</summary>
public sealed class SmtpOptions
{
    public const string Section = "Smtp";

    [Required]
    public string Host { get; set; } = "localhost";

    [Range(1, 65535)]
    public int Port { get; set; } = 1025;

    /// <summary>Sender, e.g. <c>FIAP X &lt;no-reply@fiapx.local&gt;</c>.</summary>
    [Required]
    public string From { get; set; } = "FIAP X <no-reply@fiapx.local>";

    /// <summary>Empty for Mailpit; the SES SMTP credentials on AWS (from Secrets Manager, never from appsettings).</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    /// <summary>Auto uses STARTTLS when the server offers it (SES on 587) and plain SMTP otherwise (Mailpit).</summary>
    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.Auto;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}
