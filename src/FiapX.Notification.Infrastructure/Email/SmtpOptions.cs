using System.ComponentModel.DataAnnotations;
using MailKit.Security;

namespace FiapX.Notification.Infrastructure.Email;

/// <summary>SMTP settings for local Mailpit and other SMTP providers.</summary>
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

    /// <summary>Optional SMTP authentication; not used by the SES API provider.</summary>
    public string? Username { get; set; }

    public string? Password { get; set; }

    /// <summary>Auto uses STARTTLS when the server offers it and plain SMTP otherwise.</summary>
    public SecureSocketOptions Security { get; set; } = SecureSocketOptions.Auto;

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);
}
