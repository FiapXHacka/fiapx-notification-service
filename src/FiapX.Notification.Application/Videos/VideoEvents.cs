namespace FiapX.Notification.Application.Videos;

/// <summary>Data of <c>video.processing-failed</c> (fiapx/docs/contracts/asyncapi.yaml, schema fiapx/video.processing-failed/v1).</summary>
public sealed record VideoProcessingFailed(Guid VideoId, Guid UserId, string ErrorCode, string ErrorMessage, int? Attempt)
{
    public const string EventType = "video.processing-failed";
}

/// <summary><c>video.processed</c>. Its data is only read once the success e-mail exists (issue #5).</summary>
public static class VideoProcessed
{
    public const string EventType = "video.processed";
}
