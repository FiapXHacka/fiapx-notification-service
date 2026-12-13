using System.Net.Http.Json;
using System.Text.Json.Serialization;

namespace FiapX.Notification.IntegrationTests;

/// <summary>Reads what the service sent, through the Mailpit HTTP API (the same inbox shown in the demo).</summary>
public sealed class Mailpit(Uri baseAddress) : IDisposable
{
    private readonly HttpClient _http = new() { BaseAddress = baseAddress };

    public async Task<IReadOnlyList<Summary>> MessagesToAsync(string address)
    {
        var result = await _http.GetFromJsonAsync<SearchResult>($"/api/v1/search?query={Uri.EscapeDataString($"to:\"{address}\"")}");
        return result?.Messages ?? [];
    }

    public async Task<Message> GetAsync(string id) =>
        (await _http.GetFromJsonAsync<Message>($"/api/v1/message/{id}"))!;

    public void Dispose() => _http.Dispose();

    public sealed record SearchResult([property: JsonPropertyName("messages")] IReadOnlyList<Summary> Messages);

    public sealed record Summary(
        [property: JsonPropertyName("ID")] string Id,
        [property: JsonPropertyName("Subject")] string Subject,
        [property: JsonPropertyName("To")] IReadOnlyList<Address> To);

    public sealed record Address([property: JsonPropertyName("Address")] string Email, [property: JsonPropertyName("Name")] string Name);

    public sealed record Message(
        [property: JsonPropertyName("Subject")] string Subject,
        [property: JsonPropertyName("Text")] string Text,
        [property: JsonPropertyName("HTML")] string Html);
}
