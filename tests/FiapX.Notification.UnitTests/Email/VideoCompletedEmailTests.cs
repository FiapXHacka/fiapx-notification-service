using FiapX.Notification.Application.Email;
using Shouldly;

namespace FiapX.Notification.UnitTests.Email;

public sealed class VideoCompletedEmailTests
{
    [Fact]
    public void Build_includes_user_name_video_id_and_download_instruction()
    {
        var videoId = Guid.NewGuid();

        var email = VideoCompletedEmail.Build("ana@example.com", "Ana <Silva>", videoId);

        email.ToAddress.ShouldBe("ana@example.com");
        email.Subject.ShouldBe(VideoCompletedEmail.Subject);
        email.TextBody.ShouldContain("Ana <Silva>");
        email.TextBody.ShouldContain(videoId.ToString());
        email.TextBody.ShouldContain($"/videos/{videoId}/download");
        email.HtmlBody.ShouldContain("Ana &lt;Silva&gt;");
        email.HtmlBody.ShouldContain(videoId.ToString());
    }
}
