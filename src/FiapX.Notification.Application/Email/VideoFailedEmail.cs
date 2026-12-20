using System.Text.Encodings.Web;
using System.Text.Unicode;

namespace FiapX.Notification.Application.Email;

/// <summary>
/// The "we could not process your video" e-mail (RF-05, ADR-0012). The reason is a friendly text per error code;
/// the worker's own message (already user-safe) is added as the detail. Codes the template does not know yet
/// fall back to that message, so a new code in the contract never produces an empty e-mail.
/// </summary>
public static class VideoFailedEmail
{
    public const string Subject = "Não conseguimos processar o seu vídeo";

    // Escapes only what HTML needs (<, >, &, quotes); accented letters stay readable in the source of the e-mail.
    private static readonly HtmlEncoder Html = HtmlEncoder.Create(UnicodeRanges.All);

    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        ["INVALID_VIDEO"] = "O arquivo enviado não é um vídeo válido ou está corrompido. Confira o arquivo e envie de novo (formatos aceitos: mp4, avi, mov e mkv).",
        ["VIDEO_TOO_LONG"] = "O vídeo passa da duração máxima aceita (10 minutos). Envie um trecho menor.",
        ["VIDEO_TOO_LARGE"] = "O arquivo passa do tamanho máximo aceito (500 MB). Envie uma versão menor ou mais comprimida.",
        ["NO_FRAMES_EXTRACTED"] = "Não foi possível extrair nenhuma imagem do vídeo. Ele pode estar vazio ou ser curto demais.",
        ["PROCESSING_TIMEOUT"] = "O processamento passou do tempo limite. Tente enviar um vídeo mais curto.",
        ["MAX_ATTEMPTS_EXCEEDED"] = "Tivemos uma instabilidade e não conseguimos concluir o processamento depois de várias tentativas. Envie o vídeo de novo em alguns minutos.",
    };

    /// <summary>Friendly reason for an error code, or the worker's message for an unknown code.</summary>
    public static string ReasonFor(string errorCode, string errorMessage) =>
        Reasons.TryGetValue(errorCode, out var reason) ? reason : errorMessage;

    public static EmailMessage Build(string toAddress, string toName, Guid videoId, string errorCode, string errorMessage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toAddress);
        ArgumentException.ThrowIfNullOrWhiteSpace(toName);

        var reason = ReasonFor(errorCode, errorMessage);
        var showDetail = Reasons.ContainsKey(errorCode) && !string.IsNullOrWhiteSpace(errorMessage);

        var text = $"""
            Olá, {toName}.

            Não conseguimos processar o seu vídeo.

            Motivo: {reason}
            {(showDetail ? $"Detalhe: {errorMessage}\n" : string.Empty)}
            Código do vídeo: {videoId}
            Código do erro: {errorCode}

            Equipe FIAP X
            """;

        // Every value that comes from an event is encoded: names and messages are user or worker input.
        var name = Html.Encode(toName);
        var html = $"""
            <!doctype html>
            <html lang="pt-BR">
              <body style="font-family: Arial, sans-serif; color: #1f2933; line-height: 1.5">
                <p>Olá, {name}.</p>
                <p><strong>Não conseguimos processar o seu vídeo.</strong></p>
                <p><strong>Motivo:</strong> {Html.Encode(reason)}</p>
                {(showDetail ? $"<p><strong>Detalhe:</strong> {Html.Encode(errorMessage)}</p>" : string.Empty)}
                <p style="color: #616e7c; font-size: 13px">
                  Código do vídeo: {videoId}<br>
                  Código do erro: {Html.Encode(errorCode)}
                </p>
                <p>Equipe FIAP X</p>
              </body>
            </html>
            """;

        return new EmailMessage(toAddress, toName, Subject, text, html);
    }
}
