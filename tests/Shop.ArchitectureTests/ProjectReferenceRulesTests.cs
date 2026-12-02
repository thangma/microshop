using Shop.ArchitectureTests.Rules;
using Shop.ArchitectureTests.Solution;
using Shouldly;
using Xunit;

namespace Shop.ArchitectureTests;

[Trait("Category", "Architecture")]
public sealed class ProjectReferenceRulesTests
{
    [Fact]
    public void CheckProduction_RealSolution_HasNoViolation()
    {
        IReadOnlyList<string> violations = ProjectReferenceRules.CheckProduction(SolutionModel.ProductionProjects);

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void NobodyReferencesEdgeProjects_AppliesToTheShippingGraphOnly()
    {
        IReadOnlyList<string> violations = ProjectReferenceRules.NobodyReferencesEdgeProjects(SolutionModel.AllProjects);

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    // The synthetic graphs below prove the rules actually fail. CONVENTIONS asks for evidence
    // that a forbidden reference is caught; committing a real violation to prove it would break
    // the build, so the violation is built in memory instead.

    [Fact]
    public void ModulesMustNotReferenceOtherModules_WhenOneModuleReferencesAnother_ReportsIt()
    {
        IReadOnlyList<ProjectModel> projects =
        [
            Project("Shop.Modules.Cart", "Shop.BuildingBlocks", "Shop.Messages", "Shop.Modules.Ordering"),
            Project("Shop.Modules.Ordering", "Shop.BuildingBlocks", "Shop.Messages"),
        ];

        IReadOnlyList<string> violations = ProjectReferenceRules.ModulesMustNotReferenceOtherModules(projects);

        violations.ShouldHaveSingleItem().ShouldContain("Shop.Modules.Ordering");
    }

    [Fact]
    public void ModulesMustNotReferenceOtherModules_WhenOnlyPublicApiIsReferenced_AllowsIt()
    {
        IReadOnlyList<ProjectModel> projects =
        [
            Project("Shop.Modules.Cart", "Shop.Modules.Catalog.PublicApi"),
            Project("Shop.Modules.Catalog", "Shop.BuildingBlocks"),
        ];

        ProjectReferenceRules.ModulesMustNotReferenceOtherModules(projects).ShouldBeEmpty();
    }

    [Fact]
    public void OnlyCoreReferencesModuleImplementations_WhenBffReferencesACatalog_ReportsIt()
    {
        IReadOnlyList<ProjectModel> projects =
        [
            Project("Shop.Core", "Shop.Modules.Catalog"),
            Project("Shop.Bff.Web", "Shop.Modules.Catalog"),
        ];

        IReadOnlyList<string> violations = ProjectReferenceRules.OnlyCoreReferencesModuleImplementations(projects);

        violations.ShouldHaveSingleItem().ShouldContain("Shop.Bff.Web");
    }

    [Fact]
    public void ServicesMustNotReferenceModulesServicesOrCore_WhenServiceReferencesCore_ReportsIt()
    {
        IReadOnlyList<ProjectModel> projects =
        [
            Project("Shop.Services.Payment", "Shop.Messages", "Shop.Core"),
            Project("Shop.Services.Search", "Shop.Messages", "Shop.Services.Payment"),
        ];

        IReadOnlyList<string> violations = ProjectReferenceRules.ServicesMustNotReferenceModulesServicesOrCore(projects);

        violations.Count.ShouldBe(2);
        violations.ShouldContain(violation => violation.Contains("Shop.Core", StringComparison.Ordinal));
        violations.ShouldContain(violation => violation.Contains("Shop.Services.Payment", StringComparison.Ordinal));
    }

    [Fact]
    public void MessagesMustReferenceNothing_WhenItReferencesBuildingBlocks_ReportsIt()
    {
        IReadOnlyList<ProjectModel> projects = [Project("Shop.Messages", "Shop.BuildingBlocks")];

        ProjectReferenceRules.MessagesMustReferenceNothing(projects).ShouldHaveSingleItem();
    }

    [Fact]
    public void BuildingBlocksMustNotReferenceModules_WhenItReferencesAModule_ReportsIt()
    {
        IReadOnlyList<ProjectModel> projects =
        [
            Project("Shop.BuildingBlocks", "Shop.Messages", "Shop.Modules.Catalog"),
            Project("Shop.Messages"),
        ];

        ProjectReferenceRules.BuildingBlocksMustNotReferenceModulesServicesOrHosts(projects)
            .ShouldHaveSingleItem()
            .ShouldContain("Shop.Modules.Catalog");
    }

    [Fact]
    public void NobodyReferencesEdgeProjects_WhenSomethingReferencesTheGateway_ReportsIt()
    {
        IReadOnlyList<ProjectModel> projects =
        [
            Project("Shop.Bff.Web", "Shop.BuildingBlocks"),
            Project("Shop.E2E", "Shop.Gateway"),
        ];

        ProjectReferenceRules.NobodyReferencesEdgeProjects(projects)
            .ShouldHaveSingleItem()
            .ShouldContain("Shop.Gateway");
    }

    [Fact]
    public void NobodyReferencesEdgeProjects_WhenATestProjectHostsAnEdgeProject_AllowsIt()
    {
        var tests = new ProjectModel(
            "Shop.Bff.Tests",
            "tests/Shop.Bff.Tests/Shop.Bff.Tests.csproj",
            ["Shop.Bff.Web", "Shop.Bff.Mobile"],
            []);

        ProjectReferenceRules.NobodyReferencesEdgeProjects([tests]).ShouldBeEmpty();
    }

    private static ProjectModel Project(string name, params string[] projectReferences) =>
        new(name, $"src/{name}/{name}.csproj", projectReferences, []);
}
