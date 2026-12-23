namespace FiapX.Notification.Infrastructure.Email;

public sealed class EmailOptions
{
    public const string Section = "Email";

    public string Provider { get; set; } = "Smtp";

    public string From { get; set; } = string.Empty;
}
