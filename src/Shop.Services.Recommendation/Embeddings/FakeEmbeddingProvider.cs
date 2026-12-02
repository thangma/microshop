using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Shop.Services.Recommendation.Embeddings;

/// <summary>
/// A deterministic embedding: the same text always produces the same vector, and a text that shares
/// words with another lands nearby. It is a hash, not a model - the point is that the pipeline,
/// pgvector and the query can be tested without Ollama, and that the demo answers something sensible
/// on a machine that cannot run one (docs/QUESTIONS.md Q25).
/// </summary>
public sealed class FakeEmbeddingProvider : IEmbeddingProvider
{
    private readonly int _dimensions;

    /// <summary>Creates the provider.</summary>
    /// <param name="dimensions">Vector length, from <c>Embeddings__Dimensions</c>.</param>
    public FakeEmbeddingProvider(int dimensions)
    {
        _dimensions = dimensions;
    }

    /// <inheritdoc />
    public int Dimensions => _dimensions;

    /// <inheritdoc />
    public Task<IReadOnlyList<float>> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        float[] vector = new float[_dimensions];

        // Each word contributes to its own hashed bucket, so shared words pull two texts together and
        // the result stays stable across processes and runs.
        foreach (string word in (text ?? string.Empty).Split(
                     [' ', ',', '.', ';', ':', '\n', '\r', '\t', '(', ')', '[', ']', '/'],
                     StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string normalised = word.ToLowerInvariant();
            byte[] digest = SHA256.HashData(Encoding.UTF8.GetBytes(normalised));
            int bucket = (int)(BinaryPrimitives.ReadUInt32LittleEndian(digest) % (uint)_dimensions);

            vector[bucket] += BinaryPrimitives.ReadUInt16LittleEndian(digest.AsSpan(4)) % 2 == 0 ? 1f : -1f;
        }

        // Cosine distance is scale free, but a zero vector has no direction at all: an empty text
        // still needs a unit vector, and the first dimension is as good a direction as any.
        double norm = Math.Sqrt(vector.Sum(value => value * value));

        if (norm < double.Epsilon)
        {
            vector[0] = 1f;

            return Task.FromResult<IReadOnlyList<float>>(vector);
        }

        for (int index = 0; index < vector.Length; index++)
        {
            vector[index] = (float)(vector[index] / norm);
        }

        return Task.FromResult<IReadOnlyList<float>>(vector);
    }
}
