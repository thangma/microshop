namespace Shop.Services.Search;

/// <summary>
/// How the service answers a query (docs/INFRA.md section 3): the OpenSearch index the events feed,
/// or PostgreSQL full-text search for the small-machine mode that has no search container.
/// </summary>
public sealed class SearchOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "Search";

    /// <summary>Backend name; see <see cref="SearchBackends"/>.</summary>
    public string Backend { get; set; } = SearchBackends.OpenSearch;

    /// <summary>Index name, and the table name of the fallback.</summary>
    public string IndexName { get; set; } = "products";
}

/// <summary>Where the OpenSearch cluster answers (<c>OpenSearch__Url</c>, docs/INFRA.md section 3).</summary>
public sealed class OpenSearchOptions
{
    /// <summary>Configuration section.</summary>
    public const string SectionName = "OpenSearch";

    /// <summary>Base address of the cluster, for example <c>http://opensearch:9200</c>.</summary>
    public string Url { get; set; } = "http://localhost:9200";
}

/// <summary>The two backends of <see cref="SearchOptions.Backend"/>.</summary>
public static class SearchBackends
{
    /// <summary>OpenSearch, the default.</summary>
    public const string OpenSearch = "opensearch";

    /// <summary>PostgreSQL full-text search, the fallback of docs/INFRA.md section 8.</summary>
    public const string Postgres = "postgres";

    /// <summary>Whether <paramref name="backend"/> names a backend this service implements.</summary>
    /// <param name="backend">Configured value.</param>
    /// <returns><c>true</c> for a known backend.</returns>
    public static bool IsKnown(string? backend) =>
        string.Equals(backend, OpenSearch, StringComparison.OrdinalIgnoreCase)
        || string.Equals(backend, Postgres, StringComparison.OrdinalIgnoreCase);
}
