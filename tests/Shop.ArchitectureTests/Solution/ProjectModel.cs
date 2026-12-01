namespace Shop.ArchitectureTests.Solution;

/// <summary>One declared package, either on a project or centrally.</summary>
/// <param name="Id">Package id.</param>
/// <param name="Version">Exact version, or null when the version is central.</param>
public sealed record PackageReference(string Id, string? Version);

/// <summary>A project file as declared on disk: its references, nothing inferred.</summary>
/// <param name="Name">Assembly/project name, which is the csproj file name.</param>
/// <param name="RelativePath">Repository-relative path, for readable failures.</param>
/// <param name="ProjectReferences">Assembly names this project references.</param>
/// <param name="PackageReferences">Packages this project references.</param>
public sealed record ProjectModel(
    string Name,
    string RelativePath,
    IReadOnlyList<string> ProjectReferences,
    IReadOnlyList<PackageReference> PackageReferences)
{
    public bool IsModule => Name.StartsWith("Shop.Modules.", StringComparison.Ordinal);

    public bool IsModuleImplementation => IsModule && !Name.EndsWith(".PublicApi", StringComparison.Ordinal);

    public bool IsService => Name.StartsWith("Shop.Services.", StringComparison.Ordinal);

    public bool IsHost => Name is "Shop.Core" or "Shop.Gateway" or "Shop.Bff.Web" or "Shop.Bff.Mobile";

    public bool IsEdge => Name is "Shop.Gateway" or "Shop.Bff.Web" or "Shop.Bff.Mobile";
}
