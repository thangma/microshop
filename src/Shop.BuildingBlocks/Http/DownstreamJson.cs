using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Shop.BuildingBlocks.Http;

/// <summary>Reading a downstream answer as JSON, for the aggregating endpoints of the BFFs.</summary>
public static class DownstreamJson
{
    /// <summary>Sends a GET and parses the body, keeping the status so a caller can still answer 404.</summary>
    /// <param name="client">The downstream client, already carrying the token and the resilience.</param>
    /// <param name="path">Path below the downstream's base address.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The status and, for a success, the parsed body.</returns>
    public static async Task<(HttpStatusCode Status, JsonDocument? Body)> GetAsync(
        HttpClient client,
        string path,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        using HttpResponseMessage response = await client.GetAsync(path, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            return (response.StatusCode, null);
        }

        JsonDocument document = await response.Content.ReadFromJsonAsync<JsonDocument>(cancellationToken)
            .ConfigureAwait(false)
            ?? JsonDocument.Parse("null");

        return (response.StatusCode, document);
    }

    /// <summary>Reads a string property, or <c>null</c> when the downstream left it out.</summary>
    /// <param name="element">The JSON object.</param>
    /// <param name="name">Property name.</param>
    /// <returns>The value or <c>null</c>.</returns>
    public static string? AsString(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    /// <summary>Reads a decimal property, or <c>0</c> when the downstream left it out.</summary>
    /// <param name="element">The JSON object.</param>
    /// <param name="name">Property name.</param>
    /// <returns>The value or <c>0</c>.</returns>
    public static decimal AsDecimal(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : 0m;

    /// <summary>Reads a guid property, or <see cref="Guid.Empty"/> when the downstream left it out.</summary>
    /// <param name="element">The JSON object.</param>
    /// <param name="name">Property name.</param>
    /// <returns>The value or <see cref="Guid.Empty"/>.</returns>
    public static Guid AsGuid(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.String
        && value.TryGetGuid(out Guid parsed)
            ? parsed
            : Guid.Empty;

    /// <summary>Reads an array property, or an empty sequence when the downstream left it out.</summary>
    /// <param name="element">The JSON object.</param>
    /// <param name="name">Property name.</param>
    /// <returns>The items of the array.</returns>
    public static IEnumerable<JsonElement> AsArray(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(name, out JsonElement value)
        && value.ValueKind == JsonValueKind.Array
            ? value.EnumerateArray()
            : [];
}
