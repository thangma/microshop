using Npgsql;

namespace Shop.Services.Search.Indexing;

/// <summary>
/// The fallback of docs/INFRA.md section 8: the same index, as a table of the <c>search</c> schema,
/// queried with PostgreSQL full-text search. It exists so the demo runs on a machine that cannot
/// afford an OpenSearch container, and it answers the same contract.
/// </summary>
public sealed class PostgresProductIndex : IProductIndex
{
    /// <summary>The schema this index owns; <c>deploy/postgres/init/01-init.sh</c> creates it.</summary>
    public const string Schema = "search";

    private const string _createTable = """
        CREATE SCHEMA IF NOT EXISTS search;
        CREATE TABLE IF NOT EXISTS search.products (
            product_id uuid PRIMARY KEY,
            sku text NOT NULL,
            name text NOT NULL,
            description text NOT NULL,
            category text NOT NULL,
            price numeric(12, 2) NOT NULL,
            currency text NOT NULL,
            version integer NOT NULL,
            search_vector tsvector GENERATED ALWAYS AS (
                to_tsvector('simple', coalesce(name, '') || ' ' || coalesce(description, ''))
            ) STORED
        );
        CREATE INDEX IF NOT EXISTS products_search_vector_idx ON search.products USING gin (search_vector);
        CREATE INDEX IF NOT EXISTS products_category_idx ON search.products (category);
        """;

    private readonly NpgsqlDataSource _dataSource;

    /// <summary>Creates the index over one data source.</summary>
    /// <param name="dataSource">Pooled connection factory of the <c>search_app</c> role.</param>
    public PostgresProductIndex(NpgsqlDataSource dataSource)
    {
        ArgumentNullException.ThrowIfNull(dataSource);

        _dataSource = dataSource;
    }

    /// <inheritdoc />
    public async Task EnsureIndexAsync(CancellationToken cancellationToken)
    {
        await using NpgsqlCommand command = _dataSource.CreateCommand(_createTable);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task UpsertAsync(ProductDocument document, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(document);

        // The `WHERE` of the conflict clause is the version rule of docs/CONTRACTS.md section 1: an
        // event at or below the stored version updates nothing, exactly like a refused index call.
        const string sql = """
            INSERT INTO search.products
                (product_id, sku, name, description, category, price, currency, version)
            VALUES
                (@product_id, @sku, @name, @description, @category, @price, @currency, @version)
            ON CONFLICT (product_id) DO UPDATE SET
                sku = excluded.sku,
                name = excluded.name,
                description = excluded.description,
                category = excluded.category,
                price = excluded.price,
                currency = excluded.currency,
                version = excluded.version
            WHERE search.products.version < excluded.version
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("product_id", document.ProductId);
        command.Parameters.AddWithValue("sku", document.Sku);
        command.Parameters.AddWithValue("name", document.Name);
        command.Parameters.AddWithValue("description", document.Description);
        command.Parameters.AddWithValue("category", document.Category);
        command.Parameters.AddWithValue("price", document.Price);
        command.Parameters.AddWithValue("currency", document.Currency);
        command.Parameters.AddWithValue("version", document.Version);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task DeleteAsync(Guid productId, int version, CancellationToken cancellationToken)
    {
        const string sql = "DELETE FROM search.products WHERE product_id = @product_id AND version < @version";

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);
        command.Parameters.AddWithValue("product_id", productId);
        command.Parameters.AddWithValue("version", version);

        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<ProductPage> SearchAsync(ProductSearchQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        bool hasText = !string.IsNullOrWhiteSpace(query.Text);
        bool hasCategory = !string.IsNullOrWhiteSpace(query.Category);

        // `websearch_to_tsquery` takes the words as a user typed them and never throws on quotes or
        // operators; the rank orders the page, the name breaks the ties deterministically.
        string sql = $"""
            SELECT product_id, sku, name, price, currency, rank, count(*) OVER () AS total
            FROM (
                SELECT p.*,
                       {(hasText ? "ts_rank(p.search_vector, websearch_to_tsquery('simple', @text))::float8" : "1.0::float8")} AS rank
                FROM search.products AS p
                WHERE {(hasText ? "p.search_vector @@ websearch_to_tsquery('simple', @text)" : "true")}
                  AND {(hasCategory ? "p.category = @category" : "true")}
            ) AS matches
            ORDER BY rank DESC, name ASC
            OFFSET @offset LIMIT @limit
            """;

        await using NpgsqlCommand command = _dataSource.CreateCommand(sql);

        if (hasText)
        {
            command.Parameters.AddWithValue("text", query.Text);
        }

        if (hasCategory)
        {
            command.Parameters.AddWithValue("category", query.Category);
        }

        command.Parameters.AddWithValue("offset", query.Offset);
        command.Parameters.AddWithValue("limit", query.PageSize);

        List<ProductHit> hits = [];
        long total = 0;

        await using NpgsqlDataReader reader = await command
            .ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            total = reader.GetInt64(6);
            hits.Add(new ProductHit(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetDecimal(3),
                reader.GetString(4),
                reader.GetDouble(5)));
        }

        return new ProductPage(hits, total);
    }

    /// <summary>Builds the connection string section name the host reads.</summary>
    /// <param name="connectionString">The connection string.</param>
    /// <returns>A pooled data source; the caller owns it.</returns>
    public static NpgsqlDataSource CreateDataSource(string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        var builder = new NpgsqlDataSourceBuilder(connectionString);
        builder.ConnectionStringBuilder.SearchPath = Schema;

        return builder.Build();
    }
}
