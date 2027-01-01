using System.Reflection;
using System.Xml.Linq;
using Kepler.Configuration;

namespace Kepler.Core.Tests;

/// <summary>Goal G5: dependencies point inward, and the core knows only the .NET base library.</summary>
public class ArchitectureTests
{
    /// <summary>The project references each source project may have. Anything else is a violation.</summary>
    private static readonly Dictionary<string, string[]> AllowedProjects = new()
    {
        ["Kepler.Core"] = [],
        ["Kepler.Hessian"] = ["Kepler.Core"],
        ["Kepler.Sockets"] = ["Kepler.Core"],
        // For the tests of an application. No node uses it
        ["Kepler.ContractCheck"] = ["Kepler.Core"],
        // The one permitted adapter-to-adapter reference: registry nodes are bare Hessian 1 objects (spec § Tourist map)
        ["Kepler.ZooKeeper"] = ["Kepler.Core", "Kepler.Hessian"],
        ["Kepler.Hosting"] = ["Kepler.Core", "Kepler.Hessian", "Kepler.Sockets", "Kepler.ZooKeeper"],
    };

    /// <summary>
    /// The packages each source project may have, as name prefixes. A project that is not listed may have none
    /// (PRD § Constraints).
    /// </summary>
    private static readonly Dictionary<string, string[]> AllowedPackages = new()
    {
        ["Kepler.Hessian"] = ["Microsoft.Extensions."],
        ["Kepler.Sockets"] = ["Microsoft.Extensions."],
        ["Kepler.ZooKeeper"] = ["Microsoft.Extensions.", "Medallion.ZooKeeperNetEx"],
        ["Kepler.Hosting"] = ["Microsoft.Extensions."],
    };

    /// <summary>Parts of the base library that are technology, so they belong in an adapter.</summary>
    private static readonly string[] ForbiddenInCore = ["System.Net", "System.IO.Pipelines", "System.Text.Json", "System.Xml", "System.Private.Xml"];

    [Fact]
    public void Core_uses_only_the_base_library() =>
        Assert.Empty(CoreViolations(typeof(Settings).Assembly.GetReferencedAssemblies()));

    [Fact]
    public void Core_check_rejects_a_package_and_a_socket()
    {
        AssemblyName[] planted = [new("System.Runtime"), new("Microsoft.Extensions.Configuration.Abstractions"), new("System.Net.Sockets")];

        Assert.Equal(["Microsoft.Extensions.Configuration.Abstractions", "System.Net.Sockets"], CoreViolations(planted));
    }

    [Fact]
    public void Projects_reference_only_what_the_dependency_rule_allows()
    {
        var projects = Directory.GetFiles(Repository.PathOf("dotnet", "src"), "*.csproj", SearchOption.AllDirectories);

        Assert.NotEmpty(projects);
        Assert.Empty(projects.SelectMany(path => ProjectViolations(Path.GetFileNameWithoutExtension(path), XDocument.Load(path))));
    }

    [Theory]
    [InlineData("Kepler.Core", """<Project><ItemGroup><PackageReference Include="Polly" /></ItemGroup></Project>""", "Kepler.Core -> Polly")]
    [InlineData("Kepler.Core", """<Project><ItemGroup><ProjectReference Include="../Kepler.Hessian/Kepler.Hessian.csproj" /></ItemGroup></Project>""", "Kepler.Core -> Kepler.Hessian")]
    [InlineData("Kepler.Sockets", """<Project><ItemGroup><ProjectReference Include="..\Kepler.Hessian\Kepler.Hessian.csproj" /></ItemGroup></Project>""", "Kepler.Sockets -> Kepler.Hessian")]
    [InlineData("Kepler.Sockets", """<Project><ItemGroup><PackageReference Include="DotNetty.Transport" /></ItemGroup></Project>""", "Kepler.Sockets -> DotNetty.Transport")]
    [InlineData("Kepler.Unlisted", "<Project />", "Kepler.Unlisted is not in the dependency rule")]
    public void Project_check_rejects_a_planted_violation(string project, string xml, string expected) =>
        Assert.Equal([expected], ProjectViolations(project, XDocument.Parse(xml)));

    private static string[] CoreViolations(IEnumerable<AssemblyName> references)
    {
        var framework = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        return [.. references.Select(reference => reference.Name!)
            .Where(name => !File.Exists(Path.Combine(framework, name + ".dll"))
                || ForbiddenInCore.Any(prefix => name == prefix || name.StartsWith(prefix + ".", StringComparison.Ordinal)))];
    }

    private static IEnumerable<string> ProjectViolations(string project, XDocument xml)
    {
        if (!AllowedProjects.TryGetValue(project, out var allowed))
        {
            return [$"{project} is not in the dependency rule"];
        }

        var projects = Includes(xml, "ProjectReference").Select(path => Path.GetFileNameWithoutExtension(path.Replace('\\', '/'))).Except(allowed);
        var prefixes = AllowedPackages.GetValueOrDefault(project, []);
        var packages = Includes(xml, "PackageReference").Where(package => !prefixes.Any(prefix => package.StartsWith(prefix, StringComparison.Ordinal)));
        return projects.Concat(packages).Select(reference => $"{project} -> {reference}");
    }

    private static IEnumerable<string> Includes(XDocument xml, string element) =>
        xml.Descendants(element).Select(node => node.Attribute("Include")!.Value);
}
