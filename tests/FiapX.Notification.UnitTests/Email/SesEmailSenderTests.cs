using Amazon.SimpleEmailV2;
using Amazon.SimpleEmailV2.Model;
using FiapX.Notification.Application.Email;
using FiapX.Notification.Infrastructure.Email;
using Microsoft.Extensions.Options;
using NSubstitute;
using Shouldly;

namespace FiapX.Notification.UnitTests.Email;

public class SesEmailSenderTests
{
    [Fact]
    public async Task SendAsync_SendsTextAndHtmlThroughSesApi()
    {
        var client = Substitute.For<IAmazonSimpleEmailServiceV2>();
        client.SendEmailAsync(Arg.Any<SendEmailRequest>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(new SendEmailResponse()));
        var sender = new SesEmailSender(
            client,
            Options.Create(new EmailOptions { Provider = "Ses", From = "no-reply@example.com" }));
        using var cancellation = new CancellationTokenSource();
        var message = new EmailMessage(
            "ana@example.com",
            "Ana",
            "Falha no processamento",
            "Texto",
            "<p>HTML</p>");

        await sender.SendAsync(message, cancellation.Token);

        await client.Received(1).SendEmailAsync(
            Arg.Is<SendEmailRequest>(request =>
                request.FromEmailAddress == "no-reply@example.com"
                && request.Destination.ToAddresses.Contains("ana@example.com")
                && request.Content.Simple.Subject.Data == "Falha no processamento"
                && request.Content.Simple.Body.Text.Data == "Texto"
                && request.Content.Simple.Body.Html.Data == "<p>HTML</p>"),
            cancellation.Token);
    }
}
