namespace FiapX.Notification.Application.Contacts;

/// <summary>Data of <c>user.registered</c> (fiapx/docs/contracts/asyncapi.yaml, schema fiapx/user.registered/v1).</summary>
public sealed record UserRegistered(Guid UserId, string Email, string Name)
{
    public const string EventType = "user.registered";
}
