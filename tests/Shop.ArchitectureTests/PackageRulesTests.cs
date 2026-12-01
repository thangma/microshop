using Shop.ArchitectureTests.Rules;
using Shop.ArchitectureTests.Solution;
using Shouldly;
using Xunit;

namespace Shop.ArchitectureTests;

[Trait("Category", "Architecture")]
public sealed class PackageRulesTests
{
    [Fact]
    public void CheckCentralPackages_RealFile_HasNoBannedPackage()
    {
        IReadOnlyList<string> violations = PackageRules.CheckCentralPackages(SolutionModel.CentralPackages);

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void CheckProjectPackages_RealSolution_HasNoBannedPackage()
    {
        IReadOnlyList<string> violations = PackageRules.CheckProjectPackages(SolutionModel.AllProjects);

        violations.ShouldBeEmpty(string.Join(Environment.NewLine, violations));
    }

    [Theory]
    [InlineData("MassTransit")]
    [InlineData("MassTransit.RabbitMQ")]
    [InlineData("MediatR")]
    [InlineData("AutoMapper")]
    public void FindBannedPackages_WhenPackageIsBanned_ReportsIt(string packageId)
    {
        IReadOnlyList<string> violations = PackageRules.FindBannedPackages([new PackageReference(packageId, "9.0.0")]);

        violations.ShouldHaveSingleItem().ShouldContain(packageId);
    }

    [Theory]
    [InlineData("8.0.0")]
    [InlineData("8.1.0")]
    [InlineData("9.0.0-beta.1")]
    public void FindBannedPackages_WhenFluentAssertionsIsEightOrNewer_ReportsIt(string version)
    {
        IReadOnlyList<string> violations =
            PackageRules.FindBannedPackages([new PackageReference("FluentAssertions", version)]);

        violations.ShouldHaveSingleItem().ShouldContain("FluentAssertions");
    }

    [Theory]
    [InlineData("6.12.0")]
    [InlineData("7.0.0")]
    public void FindBannedPackages_WhenFluentAssertionsIsOlderThanEight_AllowsIt(string version)
    {
        PackageRules.FindBannedPackages([new PackageReference("FluentAssertions", version)]).ShouldBeEmpty();
    }

    [Fact]
    public void FindBannedPackages_WhenPackageIsAllowed_ReturnsNothing()
    {
        PackageRules.FindBannedPackages(
            [
                new PackageReference("WolverineFx", "6.66.1"),
                new PackageReference("Shouldly", "4.3.0"),
                new PackageReference("xunit", "2.9.3"),
            ]).ShouldBeEmpty();
    }

    [Fact]
    public void IsMajorVersionAtLeast_WhenVersionIsMissing_ReturnsFalse()
    {
        PackageRules.IsMajorVersionAtLeast(null, 8).ShouldBeFalse();
        PackageRules.IsMajorVersionAtLeast("not-a-version", 8).ShouldBeFalse();
    }
}
