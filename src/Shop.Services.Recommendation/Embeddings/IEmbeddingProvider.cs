namespace Shop.Services.Recommendation.Embeddings;

/// <summary>
/// Turns text into a vector. Two implementations: Ollama for a real model, and a deterministic fake
/// that needs no container and no network (docs/INFRA.md section 8, mode without profile <c>ai</c>).
/// </summary>
public interface IEmbeddingProvider
{
    /// <summary>The configured vector length; the stored column has the same width.</summary>
    int Dimensions { get; }

    /// <summary>Embeds one text.</summary>
    /// <param name="text">The text to embed.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Exactly <see cref="Dimensions"/> numbers.</returns>
    Task<IReadOnlyList<float>> EmbedAsync(string text, CancellationToken cancellationToken);
}
