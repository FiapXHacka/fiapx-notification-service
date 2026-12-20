namespace FiapX.Notification.Application.Email;

/// <summary>An e-mail ready to send: both a plain-text and an HTML body, so every client shows something readable.</summary>
public sealed record EmailMessage(string ToAddress, string ToName, string Subject, string TextBody, string HtmlBody);

/// <summary>Port to the e-mail provider (SMTP: Mailpit locally, Amazon SES on AWS).</summary>
public interface IEmailSender
{
    /// <summary>Returns once the provider accepted the message; throws when it did not.</summary>
    Task SendAsync(EmailMessage message, CancellationToken cancellationToken);
}
