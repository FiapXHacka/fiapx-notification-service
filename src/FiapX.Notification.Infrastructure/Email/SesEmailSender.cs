using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using FiapX.Notification.Application.Email;
using Microsoft.Extensions.Options;

namespace FiapX.Notification.Infrastructure.Email;

public sealed class SesEmailSender(
    IAmazonSimpleEmailServiceV2 client,
    IOptions<EmailOptions> options) : IEmailSender
{
    public async Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        var request = new SendEmailRequest
        {
            FromEmailAddress = options.Value.From,
            Destination = new Destination { ToAddresses = [message.ToAddress] },
            Content = new EmailContent
            {
                Simple = new Message
                {
                    Subject = new Content { Data = message.Subject, Charset = "UTF-8" },
                    Body = new Body
                    {
                        Text = new Content { Data = message.TextBody, Charset = "UTF-8" },
                        Html = new Content { Data = message.HtmlBody, Charset = "UTF-8" },
                    },
                },
            },
        };

        await client.SendEmailAsync(request, cancellationToken);
    }
}
