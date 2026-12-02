namespace Shop.Services.Recommendation;

/// <summary>
/// Where the vectors come from (docs/INFRA.md section 3): a real model through Ollama, or the
/// deterministic fake the tests and the small-machine mode use.
/// </summary>
public sealed class EmbeddingsOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Embeddings";

    /// <summary>Provider name; see <see cref="EmbeddingProviders"/>.</summary>
    public string Provider { get; set; } = EmbeddingProviders.Fake;

    /// <summary>
    /// Vector length. pgvector stores a fixed width, so the model and the column must agree;
    /// <c>nomic-embed-text</c> answers 768 numbers.
    /// </summary>
    public int Dimensions { get; set; } = 768;
}

/// <summary>Where the Ollama server answers (<c>Ollama__Url</c>).</summary>
public sealed class OllamaOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Ollama";

    /// <summary>Base address, for example <c>http://ollama:11434</c>.</summary>
    public string Url { get; set; } = "http://localhost:11434";

    /// <summary>The model to pull and to ask for; <c>deploy/ollama/start.sh</c> pulls the same name.</summary>
    public string EmbeddingModel { get; set; } = "nomic-embed-text";

    /// <summary>How long one embedding may take: the first call loads the model into memory.</summary>
    public int TimeoutSeconds { get; set; } = 120;
}

/// <summary>The two providers.</summary>
public static class EmbeddingProviders
{
    /// <summary>Ollama, the real model (profile <c>ai</c>).</summary>
    public const string Ollama = "ollama";

    /// <summary>The deterministic fake: same text, same vector, no model.</summary>
    public const string Fake = "fake";

    /// <summary>Whether <paramref name="provider"/> is one this service implements.</summary>
    /// <param name="provider">Configured value.</param>
    /// <returns><c>true</c> for a known provider.</returns>
    public static bool IsKnown(string? provider) =>
        string.Equals(provider, Ollama, StringComparison.OrdinalIgnoreCase)
        || string.Equals(provider, Fake, StringComparison.OrdinalIgnoreCase);
}
