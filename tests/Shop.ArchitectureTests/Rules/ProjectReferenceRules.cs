using Shop.ArchitectureTests.Solution;

namespace Shop.ArchitectureTests.Rules;

/// <summary>
/// CONVENTIONS section 4, rules 1 to 7: which project may reference which.
/// Pure functions over the declared model, so a synthetic graph can prove that a violation
/// is detected without committing the violation (see ProjectReferenceRulesTests).
/// </summary>
public static class ProjectReferenceRules
{
    /// <summary>Every rule that applies to shipping code.</summary>
    public static IReadOnlyList<string> CheckProduction(IReadOnlyList<ProjectModel> productionProjects)
    {
        ArgumentNullException.ThrowIfNull(productionProjects);

        return
        [
            .. ModulesMustNotReferenceOtherModules(productionProjects),
            .. ModulesMustNotReferenceServicesOrHosts(productionProjects),
            .. ServicesMustNotReferenceModulesServicesOrCore(productionProjects),
            .. MessagesMustReferenceNothing(productionProjects),
            .. BuildingBlocksMustNotReferenceModulesServicesOrHosts(productionProjects),
            .. OnlyCoreReferencesModuleImplementations(productionProjects),
            .. NobodyReferencesEdgeProjects(productionProjects),
        ];
    }

    /// <summary>Rule 1: a module implementation may only see another module through its PublicApi.</summary>
    public static IReadOnlyList<string> ModulesMustNotReferenceOtherModules(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        List<string> violations = [];

        foreach (ProjectModel module in projects.Where(project => project.IsModuleImplementation))
        {
            foreach (string reference in module.ProjectReferences.Where(reference =>
                         IsModuleImplementation(reference) && !string.Equals(reference, module.Name, StringComparison.Ordinal)))
            {
                violations.Add($"{module.RelativePath} references {reference}; modules may only reference another module's PublicApi project");
            }
        }

        return violations;
    }

    /// <summary>Rule 2: modules never see services, the gateway, the BFFs or Core.</summary>
    public static IReadOnlyList<string> ModulesMustNotReferenceServicesOrHosts(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        List<string> violations = [];

        foreach (ProjectModel module in projects.Where(project => project.IsModule))
        {
            foreach (string reference in module.ProjectReferences.Where(reference => IsService(reference) || IsEdge(reference) || reference == "Shop.Core"))
            {
                violations.Add($"{module.RelativePath} references {reference}; modules may not reference services or hosts");
            }
        }

        return violations;
    }

    /// <summary>Rule 3: a service is a leaf: no modules, no other services, no Core.</summary>
    public static IReadOnlyList<string> ServicesMustNotReferenceModulesServicesOrCore(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        List<string> violations = [];

        foreach (ProjectModel service in projects.Where(project => project.IsService))
        {
            foreach (string reference in service.ProjectReferences.Where(reference =>
                         IsModule(reference)
                         || (IsService(reference) && !string.Equals(reference, service.Name, StringComparison.Ordinal))
                         || reference == "Shop.Core"))
            {
                violations.Add($"{service.RelativePath} references {reference}; services may only reference Messages and BuildingBlocks");
            }
        }

        return violations;
    }

    /// <summary>Rule 4: <c>Shop.Messages</c> is records only and references nothing from the solution.</summary>
    public static IReadOnlyList<string> MessagesMustReferenceNothing(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        ProjectModel? messages = projects.FirstOrDefault(project => project.Name == "Shop.Messages");
        if (messages is null)
        {
            return ["Shop.Messages project not found"];
        }

        return messages.ProjectReferences
            .Select(reference => $"{messages.RelativePath} references {reference}; Shop.Messages must reference nothing")
            .ToList();
    }

    /// <summary>Rule 5: BuildingBlocks is cross-cutting setup and knows no module, service or host.</summary>
    public static IReadOnlyList<string> BuildingBlocksMustNotReferenceModulesServicesOrHosts(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        ProjectModel? buildingBlocks = projects.FirstOrDefault(project => project.Name == "Shop.BuildingBlocks");
        if (buildingBlocks is null)
        {
            return ["Shop.BuildingBlocks project not found"];
        }

        return buildingBlocks.ProjectReferences
            .Where(reference => IsModule(reference) || IsService(reference) || IsHost(reference))
            .Select(reference => $"{buildingBlocks.RelativePath} references {reference}; BuildingBlocks must stay free of modules, services and hosts")
            .ToList();
    }

    /// <summary>Rule 6: only <c>Shop.Core</c> composes module implementations.</summary>
    public static IReadOnlyList<string> OnlyCoreReferencesModuleImplementations(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        List<string> violations = [];

        foreach (ProjectModel project in projects.Where(project => project.Name != "Shop.Core"))
        {
            foreach (string reference in project.ProjectReferences.Where(IsModuleImplementation))
            {
                violations.Add($"{project.RelativePath} references {reference}; only Shop.Core may reference module implementations");
            }
        }

        return violations;
    }

    /// <summary>
    /// Rule 7: nothing in the shipping graph references the edge projects; they are the entry points.
    /// A test project may reference one, because hosting a BFF or the gateway in-process is how its
    /// endpoints and its resilience are tested (docs/QUESTIONS.md Q18).
    /// </summary>
    public static IReadOnlyList<string> NobodyReferencesEdgeProjects(IReadOnlyList<ProjectModel> projects)
    {
        ArgumentNullException.ThrowIfNull(projects);

        List<string> violations = [];

        foreach (ProjectModel project in projects.Where(project =>
                     !project.RelativePath.StartsWith("tests/", StringComparison.Ordinal)))
        {
            foreach (string reference in project.ProjectReferences.Where(reference =>
                         IsEdge(reference) && !string.Equals(reference, project.Name, StringComparison.Ordinal)))
            {
                violations.Add($"{project.RelativePath} references {reference}; Shop.Gateway and Shop.Bff.* are never referenced");
            }
        }

        return violations;
    }

    private static bool IsModule(string projectName) =>
        projectName.StartsWith("Shop.Modules.", StringComparison.Ordinal);

    private static bool IsModuleImplementation(string projectName) =>
        IsModule(projectName) && !projectName.EndsWith(".PublicApi", StringComparison.Ordinal);

    private static bool IsService(string projectName) =>
        projectName.StartsWith("Shop.Services.", StringComparison.Ordinal);

    private static bool IsEdge(string projectName) =>
        projectName is "Shop.Gateway" or "Shop.Bff.Web" or "Shop.Bff.Mobile";

    private static bool IsHost(string projectName) =>
        IsEdge(projectName) || projectName is "Shop.Core";
}
