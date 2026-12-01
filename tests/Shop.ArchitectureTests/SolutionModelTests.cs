using Shop.ArchitectureTests.Solution;
using Shouldly;
using Xunit;

namespace Shop.ArchitectureTests;

/// <summary>
/// Guards the loader itself: if the tests silently found no projects, every rule above would
/// pass for the wrong reason.
/// </summary>
[Trait("Category", "Architecture")]
public sealed class SolutionModelTests
{
    [Fact]
    public void ProductionProjects_ContainEveryComponentFromTheLayout()
    {
        string[] expected =
        [
            "Shop.BuildingBlocks",
            "Shop.Bff.Mobile",
            "Shop.Bff.Web",
            "Shop.Core",
            "Shop.Gateway",
            "Shop.Messages",
            "Shop.Modules.Cart",
            "Shop.Modules.Catalog",
            "Shop.Modules.Catalog.PublicApi",
            "Shop.Modules.Ordering",
            "Shop.Services.Payment",
            "Shop.Services.Recommendation",
            "Shop.Services.Search",
        ];

        SolutionModel.ProductionProjects
            .Select(project => project.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ShouldBe(expected.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void ProjectsInSolutionFile_MatchesProjectsOnDisk()
    {
        string[] onDisk = SolutionModel.AllProjects
            .Select(project => project.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        SolutionModel.ProjectsInSolutionFile().ShouldBe(onDisk);
    }

    [Fact]
    public void CentralPackages_AreParsedWithExactVersions()
    {
        IReadOnlyList<PackageReference> packages = SolutionModel.CentralPackages;

        packages.ShouldNotBeEmpty();
        packages.ShouldAllBe(package => !string.IsNullOrWhiteSpace(package.Version));
        packages.ShouldContain(package => package.Id == "WolverineFx");
    }

    [Fact]
    public void LoadProject_ReadsProjectAndPackageReferences()
    {
        string path = Path.Combine(
            SolutionModel.RepositoryRoot, "src", "Shop.BuildingBlocks", "Shop.BuildingBlocks.csproj");

        ProjectModel project = SolutionModel.LoadProject(path);

        project.Name.ShouldBe("Shop.BuildingBlocks");
        project.ProjectReferences.ShouldContain("Shop.Messages");
        project.PackageReferences.ShouldContain(package => package.Id == "WolverineFx");
        project.PackageReferences.ShouldAllBe(package => package.Version == null);
    }
}
