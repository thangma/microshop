using System.Xml.Linq;

namespace Shop.ArchitectureTests.Solution;

/// <summary>
/// Reads the solution as declared: every csproj under <c>src/</c> and <c>tests/</c>, the
/// entries in <c>Directory.Packages.props</c>, and the project list of <c>Shop.sln</c>.
/// The rules then compare declared references, which is the level the boundaries live at.
/// </summary>
public static class SolutionModel
{
    private static readonly Lazy<string> LazyRepositoryRoot = new(FindRepositoryRoot);

    private static readonly Lazy<IReadOnlyList<ProjectModel>> LazyProductionProjects =
        new(() => LoadProjects("src"));

    private static readonly Lazy<IReadOnlyList<ProjectModel>> LazyTestProjects =
        new(() => LoadProjects("tests"));

    private static readonly Lazy<IReadOnlyList<PackageReference>> LazyCentralPackages =
        new(LoadCentralPackages);

    public static string RepositoryRoot => LazyRepositoryRoot.Value;

    /// <summary>Projects under <c>src/</c>: the code that ships.</summary>
    public static IReadOnlyList<ProjectModel> ProductionProjects => LazyProductionProjects.Value;

    /// <summary>Projects under <c>tests/</c>.</summary>
    public static IReadOnlyList<ProjectModel> TestProjects => LazyTestProjects.Value;

    /// <summary>Every project, production and test.</summary>
    public static IReadOnlyList<ProjectModel> AllProjects => [.. ProductionProjects, .. TestProjects];

    /// <summary>Package versions declared in <c>Directory.Packages.props</c>.</summary>
    public static IReadOnlyList<PackageReference> CentralPackages => LazyCentralPackages.Value;

    /// <summary>Project file names listed in <c>Shop.sln</c>.</summary>
    public static IReadOnlyList<string> ProjectsInSolutionFile()
    {
        string path = Path.Combine(RepositoryRoot, "Shop.sln");
        return File.ReadAllLines(path)
            .Where(line => line.StartsWith("Project(", StringComparison.Ordinal))
            .Select(line => line.Split('"'))
            .Where(parts => parts.Length >= 6 && parts[5].EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            .Select(parts => Path.GetFileNameWithoutExtension(parts[5].Replace('\\', Path.DirectorySeparatorChar)))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
    }

    public static ProjectModel LoadProject(string path)
    {
        XDocument document = XDocument.Load(path);

        List<string> projectReferences = document.Descendants()
            .Where(element => element.Name.LocalName == "ProjectReference")
            .Select(element => (string?)element.Attribute("Include"))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => Path.GetFileNameWithoutExtension(value!.Replace('\\', Path.DirectorySeparatorChar)))
            .ToList();

        List<PackageReference> packages = document.Descendants()
            .Where(element => element.Name.LocalName == "PackageReference")
            .Select(element => new PackageReference(
                (string)element.Attribute("Include")!,
                (string?)element.Attribute("Version")))
            .ToList();

        string relativePath = Path.GetRelativePath(RepositoryRoot, path).Replace(Path.DirectorySeparatorChar, '/');

        return new ProjectModel(Path.GetFileNameWithoutExtension(path), relativePath, projectReferences, packages);
    }

    private static IReadOnlyList<ProjectModel> LoadProjects(string folder)
    {
        string directory = Path.Combine(RepositoryRoot, folder);

        return Directory.EnumerateFiles(directory, "*.csproj", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .Select(LoadProject)
            .ToList();
    }

    private static IReadOnlyList<PackageReference> LoadCentralPackages()
    {
        string path = Path.Combine(RepositoryRoot, "Directory.Packages.props");

        return XDocument.Load(path).Descendants()
            .Where(element => element.Name.LocalName == "PackageVersion")
            .Select(element => new PackageReference(
                (string)element.Attribute("Include")!,
                (string?)element.Attribute("Version")))
            .ToList();
    }

    private static string FindRepositoryRoot()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Shop.sln")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException($"Shop.sln not found above {AppContext.BaseDirectory}");
    }
}
