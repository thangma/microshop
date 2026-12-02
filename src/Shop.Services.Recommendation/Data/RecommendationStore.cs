using System.Globalization;
using Npgsql;

namespace Shop.Services.Recommendation.Data;

/// <summary>
/// The vectors, in pgvector (docs/ARCHITECTURE.md section 5: schema <c>reco</c>, role <c>reco_app</c>).
/// Written with plain SQL: a vector is a string cast to <c>vector</c>, which keeps the service free of
/// a client package and lets the same statement carry the upsert rule.
/// </summary>
public sealed class RecommendationStore
{
    /// <summary>The schema this service owns; <c>deploy/postgres/init/01-init.sh</c> creates it.</summary>
    public const string Schema = "reco";

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Creates the store.</summary>
    /// <param name="dataSource">Pooled connections of the <c>reco_app</c> role.</param>
    public RecommendationStore(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        _dataSource = dataSource;
    }

    /// <summary>Creates the tables and the index. Idempotent, so start-up can run it.</summary>
    /// <param name="dimensions">Vector width of the configured provider.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the schema is up to date.</returns>
    public async Task InitializeAsync(int dimensions, CancellationToken cancellationToken)
    {
        string sql = FormattableString.Invariant($"""
            CREATE SCHEMA IF NOT EXISTS reco;
            CREATE TABLE IF NOT EXISTS reco.product_vectors (
                product_id uuid PRIMARY KEY,
                sku text NOT NULL,
                name text NOT NULL,
                category text NOT NULL,
                price numeric(12,2) NOT NULL,
                currency text NOT NULL,
                version integer NOT NULL,
                embedding vector({dimensions}) NOT NULL
            );
            CREATE INDEX IF NOT EXISTS product_vectors_embedding_idx
                ON reco.product_vectors USING hnsw (embedding vector_cosine_ops);
            CREATE TABLE IF NOT EXISTS reco.product_purchases (
                product_id uuid PRIMARY KEY,
                units integer NOT NULL DEFAULT 0,
                orders integer NOT NULL DEFAULT 0,
                updated_at timestamptz NOT NULL DEFAULT now()
            );
            """);

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Whether a product has a vector at all.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns><c>true</c> when the product is indexed.</returns>
    public async Task<bool> ContainsAsync(Guid productId, CancellationToken cancellationToken)
    {
        const string sql = "SELECT EXISTS (SELECT 1 FROM reco.product_vectors WHERE product_id = @product_id)";

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("product_id", productId);

        object? scalar = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);

        return scalar is true;
    }

    /// <summary>Builds the pooled data source of the <c>reco_app</c> role.</summary>
    /// <param name="connectionString">The connection string.</param>
    /// <returns>A data source; the caller owns it.</returns>
    public static NpgsqlDataSource CreateDataSource(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var builder = new NpgsqlDataSourceBuilder(connectionString);
        // `reco` first, `public` kept on the path: the `vector` type of the extension lives there.
        builder.ConnectionStringBuilder.SearchPath = $"{Schema}, public";

        return builder.Build();
    }

    /// <summary>Stores the vector, ignoring it when a newer version is already there.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="sku">Stock keeping unit.</param>
    /// <param name="name">Display name.</param>
    /// <param name="category">Category, used to explain a neighbour.</param>
    /// <param name="price">Price, so a card needs no second call.</param>
    /// <param name="currency">Currency of <paramref name="price"/>.</param>
    /// <param name="version">Catalog version of the product.</param>
    /// <param name="embedding">The vector.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the row is written.</returns>
    public async Task UpsertAsync(
        Guid productId,
        string sku,
        string name,
        string category,
        decimal price,
        string currency,
        int version,
        IReadOnlyList<float> embedding,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(embedding);

        // The `WHERE` of the conflict clause is the version rule of CONTRACTS section 1.
        const string sql = """
            INSERT INTO reco.product_vectors (product_id, sku, name, category, price, currency, version, embedding)
            VALUES (@product_id, @sku, @name, @category, @price, @currency, @version, @embedding::vector)
            ON CONFLICT (product_id) DO UPDATE SET
                sku = excluded.sku,
                name = excluded.name,
                category = excluded.category,
                price = excluded.price,
                currency = excluded.currency,
                version = excluded.version,
                embedding = excluded.embedding
            WHERE reco.product_vectors.version < excluded.version
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("product_id", productId);
        command.Parameters.AddWithValue("sku", sku);
        command.Parameters.AddWithValue("name", name);
        command.Parameters.AddWithValue("category", category);
        command.Parameters.AddWithValue("price", price);
        command.Parameters.AddWithValue("currency", currency);
        command.Parameters.AddWithValue("version", version);
        command.Parameters.AddWithValue("embedding", Literal(embedding));

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes a deleted product's vector, and the views it collected.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the rows are gone.</returns>
    public async Task DeleteAsync(Guid productId, CancellationToken cancellationToken)
    {
        const string sql = """
            DELETE FROM reco.product_vectors WHERE product_id = @product_id;
            DELETE FROM reco.product_purchases WHERE product_id = @product_id;
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("product_id", productId);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Records what a confirmed order bought.</summary>
    /// <param name="productId">Product id.</param>
    /// <param name="units">Units of that product.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when the counter moved.</returns>
    public async Task RecordPurchaseAsync(Guid productId, int units, CancellationToken cancellationToken)
    {
        const string sql = """
            INSERT INTO reco.product_purchases (product_id, units, orders)
            VALUES (@product_id, @units, 1)
            ON CONFLICT (product_id) DO UPDATE SET
                units = reco.product_purchases.units + excluded.units,
                orders = reco.product_purchases.orders + 1,
                updated_at = now()
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("product_id", productId);
        command.Parameters.AddWithValue("units", units);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Finds the nearest neighbours of one product.</summary>
    /// <param name="productId">The product to compare against.</param>
    /// <param name="limit">How many neighbours to answer.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The neighbours, best first; empty when the product is not indexed.</returns>
    public async Task<IReadOnlyList<Neighbour>> SimilarAsync(
        Guid productId,
        int limit,
        CancellationToken cancellationToken)
    {
        // Cosine distance `<=>` is 0 for the same direction; the answer adds a small popularity term
        // so a product people actually buy wins a tie against an equally similar one nobody wants.
        const string sql = """
            SELECT v.product_id,
                   v.sku,
                   v.name,
                   v.category,
                   v.price,
                   v.currency,
                   1 - (v.embedding <=> target.embedding) AS similarity,
                   coalesce(purchases.units, 0) AS units
            FROM reco.product_vectors AS v
            CROSS JOIN (SELECT embedding FROM reco.product_vectors WHERE product_id = @product_id) AS target
            LEFT JOIN reco.product_purchases AS purchases ON purchases.product_id = v.product_id
            WHERE v.product_id <> @product_id
            ORDER BY (v.embedding <=> target.embedding) - 0.02 * LEAST(coalesce(purchases.units, 0), 10) ASC
            LIMIT @limit
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("product_id", productId);
        command.Parameters.AddWithValue("limit", limit);

        List<Neighbour> neighbours = [];

        await using NpgsqlDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            neighbours.Add(new Neighbour(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetDecimal(4),
                reader.GetString(5),
                reader.GetDouble(6),
                reader.GetInt32(7)));
        }

        return neighbours;
    }

    /// <summary>Embeds a float vector as pgvector's text form.</summary>
    /// <param name="embedding">The vector.</param>
    /// <returns><c>[0.1,0.2,...]</c>.</returns>
    internal static string Literal(IReadOnlyList<float> embedding) =>
        FormattableString.Invariant($"[{string.Join(",", embedding.Select(value => value.ToString("R", CultureInfo.InvariantCulture)))}]");
}

/// <summary>One product close to another, with the numbers the endpoint explains it with.</summary>
/// <param name="ProductId">Neighbour id.</param>
/// <param name="Name">Neighbour name.</param>
/// <param name="Category">Neighbour category.</param>
/// <param name="Similarity">Cosine similarity, 1 for the same direction.</param>
/// <param name="Units">Units of it that confirmed orders bought.</param>
/// <summary>A product near the queried one, with everything a product card shows.</summary>
/// <param name="ProductId">Product id.</param>
/// <param name="Sku">Stock keeping unit.</param>
/// <param name="Name">Display name.</param>
/// <param name="Category">Category.</param>
/// <param name="Price">Price in <paramref name="Currency"/>.</param>
/// <param name="Currency">ISO-like currency code.</param>
/// <param name="Similarity">Cosine similarity to the queried product.</param>
/// <param name="Units">Units confirmed orders bought.</param>
public sealed record Neighbour(
    Guid ProductId,
    string Sku,
    string Name,
    string Category,
    decimal Price,
    string Currency,
    double Similarity,
    int Units);
