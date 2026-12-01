using Shop.ArchitectureTests.Solution;

namespace Shop.ArchitectureTests.Rules;

/// <summary>
/// Rule 8: no commercial or source-available-restricted package (CONVENTIONS section 2).
/// `FluentAssertions` is allowed below version 8 and banned from 8 on.
/// </summary>
public static class PackageRules
{
    private static readonly string[] BannedPrefixes = ["MassTransit", "MediatR", "AutoMapper"];

    private static readonly string[] CheckedSources = ["Directory.Packages.props"];

    public static IReadOnlyList<string> FindBannedPackages(IEnumerable<PackageReference> packages)
    {
        ArgumentNullException.ThrowIfNull(packages);

        List<string> violations = [];

        foreach (PackageReference package in packages)
        {
            if (BannedPrefixes.Any(prefix => package.Id.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                violations.Add($"{package.Id} {package.Version} is banned by CONVENTIONS section 2");
            }
            else if (package.Id.StartsWith("FluentAssertions", StringComparison.OrdinalIgnoreCase)
                     && IsMajorVersionAtLeast(package.Version, 8))
            {
                violations.Add($"{package.Id} {package.Version} is banned from version 8 on (CONVENTIONS section 2)");
            }
        }

        return violations;
    }

    public static IReadOnlyList<string> CheckProjectPackages(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        return
        [
            .. projects.SelectMany(project => FindBannedPackages(project.PackageReferences)
                .Select(violation => $"{project.RelativePath}: {violation}")),
        ];
    }

    public static IReadOnlyList<string> CheckCentralPackages(IReadOnlyList<PackageReference> centralPackages)
    {
        ArgumentNullException.ThrowIfNull(centralPackages);

        return
        [
            .. FindBannedPackages(centralPackages).Select(violation => $"{CheckedSources[0]}: {violation}"),
        ];
    }

    public static bool IsMajorVersionAtLeast(string? version, int major)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return false;
        }

        string core = version.Split('-', 2)[0];

        return Version.TryParse(core, out Version? parsed) && parsed.Major >= major;
    }
}
