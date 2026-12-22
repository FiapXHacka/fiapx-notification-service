namespace FiapX.Notification.Application.Videos;

/// <summary>Data of <c>video.processing-failed</c> (fiapx/docs/contracts/asyncapi.yaml, schema fiapx/video.processing-failed/v1).</summary>
public sealed record VideoProcessingFailed(Guid VideoId, Guid UserId, string ErrorCode, string ErrorMessage, int? Attempt)
{
    public const string EventType = "video.processing-failed";
}

/// <summary>Data of <c>video.processed</c> (fiapx/docs/contracts/asyncapi.yaml, schema fiapx/video.processed/v1).</summary>
public sealed record VideoProcessed(Guid VideoId, Guid UserId, int? FrameCount)
{
    public const string EventType = "video.processed";
}
