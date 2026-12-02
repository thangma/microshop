using System.Text.Json;

namespace Shop.Services.Recommendation.Embeddings;

/// <summary>
/// Ollama's <c>/api/embeddings</c>, the real model (docs/INFRA.md section 3). One call per product
/// event; the first call after a restart also loads the model, which is why the client allows two
/// minutes (docs/QUESTIONS.md Q25).
/// </summary>
public sealed class OllamaEmbeddingProvider : IEmbeddingProvider
{
    private readonly HttpClient _client;
    private readonly OllamaOptions _options;
    private readonly int _dimensions;

    /// <summary>Creates the provider.</summary>
    /// <param name="client">Client whose base address is the Ollama server.</param>
    /// <param name="options">Model name.</param>
    /// <param name="dimensions">Width the vector column was created with.</param>
    public OllamaEmbeddingProvider(HttpClient client, OllamaOptions options, int dimensions)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);

        _client = client;
        _options = options;
        _dimensions = dimensions;
    }

    /// <inheritdoc />
    public int Dimensions => _dimensions;

    /// <inheritdoc />
    public async Task<IReadOnlyList<float>> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/embeddings")
        {
            Content = JsonContent.Create(new { model = _options.EmbeddingModel, prompt = text ?? string.Empty }),
        };

        using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            string error = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            throw new HttpRequestException(
                $"Ollama refused to embed with model '{_options.EmbeddingModel}': {(int)response.StatusCode} {error}",
                null,
                response.StatusCode);
        }

        await using Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using JsonDocument parsed = await JsonDocument
            .ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        if (!parsed.RootElement.TryGetProperty("embedding", out JsonElement embedding))
        {
            throw new InvalidOperationException("Ollama answered without an 'embedding' property.");
        }

        var vector = new float[embedding.GetArrayLength()];

        for (int index = 0; index < vector.Length; index++)
        {
            vector[index] = embedding[index].GetSingle();
        }

        if (vector.Length != _dimensions)
        {
            // A model change without a migration would store vectors of the wrong width; failing here
            // names both numbers instead of failing inside PostgreSQL.
            throw new InvalidOperationException(
                $"Model '{_options.EmbeddingModel}' answered {vector.Length} dimensions but Embeddings__Dimensions says {_dimensions}.");
        }

        return vector;
    }
}
