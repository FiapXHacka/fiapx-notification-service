using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace FiapX.Notification.Application.Email;

/// <summary>
/// Optional "your video is ready" e-mail (ADR-0012, issue #5), enabled by Notifications:NotifyOnSuccess.
/// </summary>
public static class VideoCompletedEmail
{
    public const string Subject = "Seu vídeo foi processado com sucesso";

    private static readonly HtmlEncoder Html = HtmlEncoder.Create(UnicodeRanges.All);

    public static EmailMessage Build(string toAddress, string toName, Guid videoId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(toName);

        var text = $"""
            Olá, {toName}.

            O processamento do seu vídeo foi concluído e o arquivo .zip com os frames já está disponível para download.

            Para baixar, acesse a plataforma e utilize o endpoint GET /videos/{videoId}/download.

            Código do vídeo: {videoId}

            Equipe FIAP X
            """;

        var name = Html.Encode(toName);
        var html = $"""
            <!doctype html>
            <html lang="pt-BR">
              <body style="font-family: Arial, sans-serif; color: #1f2933; line-height: 1.5">
                <p>Olá, {name}.</p>
                <p><strong>O processamento do seu vídeo foi concluído com sucesso!</strong></p>
                <p>O arquivo <code>.zip</code> com os frames já está pronto para download na plataforma (<code>GET /videos/{videoId}/download</code>).</p>
                <p style="color: #616e7c; font-size: 13px">
                  Código do vídeo: {videoId}
                </p>
                <p>Equipe FIAP X</p>
              </body>
            </html>
            """;

        return new EmailMessage(toAddress, toName, Subject, text, html);
    }
}
