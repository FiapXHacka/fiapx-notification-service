using FiapX.Notification.Application.Email;
using Shouldly;

namespace FiapX.Notification.UnitTests.Email;

public class VideoFailedEmailTests
{
    private static readonly Guid VideoId = Guid.Parse("01936f5e-7f00-7aaa-8bbb-ccccdddd0001");

    // Every code of the AsyncAPI ErrorCode enum must have its own friendly text.
    [Theory]
    [InlineData("INVALID_VIDEO", "não é um vídeo válido")]
    [InlineData("VIDEO_TOO_LONG", "duração máxima")]
    [InlineData("VIDEO_TOO_LARGE", "tamanho máximo")]
    [InlineData("NO_FRAMES_EXTRACTED", "Não foi possível extrair")]
    [InlineData("PROCESSING_TIMEOUT", "tempo limite")]
    [InlineData("MAX_ATTEMPTS_EXCEEDED", "várias tentativas")]
    public void KnownCodes_UseTheFriendlyReason_AndKeepTheWorkerMessageAsDetail(string code, string reason)
    {
        var email = VideoFailedEmail.Build("ana@fiapx.dev", "Ana", VideoId, code, "mensagem do worker");

        email.Subject.ShouldBe(VideoFailedEmail.Subject);
        email.ToAddress.ShouldBe("ana@fiapx.dev");
        email.TextBody.ShouldContain(reason);
        email.TextBody.ShouldContain("Detalhe: mensagem do worker");
        email.TextBody.ShouldContain(VideoId.ToString());
        email.HtmlBody.ShouldContain(reason);
    }

    [Fact]
    public void UnknownCode_FallsBackToTheWorkerMessage()
    {
        var email = VideoFailedEmail.Build("ana@fiapx.dev", "Ana", VideoId, "SOMETHING_NEW", "o worker explica aqui");

        email.TextBody.ShouldContain("Motivo: o worker explica aqui");
        email.TextBody.ShouldNotContain("Detalhe:");
        email.TextBody.ShouldContain("SOMETHING_NEW");
    }

    [Fact]
    public void Html_EncodesEveryValueThatComesFromAnEvent()
    {
        var email = VideoFailedEmail.Build("x@fiapx.dev", "<script>alert(1)</script>", VideoId, "INVALID_VIDEO", "<b>oi</b>");

        email.HtmlBody.ShouldNotContain("<script>");
        email.HtmlBody.ShouldContain("&lt;script&gt;");
        email.HtmlBody.ShouldContain("&lt;b&gt;oi&lt;/b&gt;");
    }

    [Theory]
    [InlineData("", "Ana")]
    [InlineData("ana@fiapx.dev", " ")]
    public void Build_RequiresARecipient(string address, string name) =>
        Should.Throw<ArgumentException>(() => VideoFailedEmail.Build(address, name, VideoId, "INVALID_VIDEO", "x"));
}
