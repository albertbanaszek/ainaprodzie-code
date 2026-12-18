using ArchUnitNET.Domain;
using ArchUnitNET.Fluent;
using ArchUnitNET.Loader;
using ArchUnitNET.xUnit;
using static ArchUnitNET.Fluent.ArchRuleDefinition;
using Architecture = ArchUnitNET.Domain.Architecture;

namespace Retrofit.Tests;

public class ArchitectureTests
{
    private static readonly Architecture Architecture =
        new ArchLoader().LoadAssemblies(typeof(Program).Assembly).Build();

    private static IObjectProvider<IType> Namespace(string name) =>
        Types().That().ResideInNamespaceOrBelow($"Retrofit.{name}").As(name);

    private static IObjectProvider<IType> PlatformExcept(params string[] allowed) =>
        Types().That().ResideInNamespaceOrBelow("Retrofit.Platform")
            .And().DoNotHaveFullNameMatching($@"^Retrofit\.Platform\.({string.Join("|", allowed)})(\+.*)?$")
            .As("Platform types outside the allowlist");

    private static IObjectProvider<IType> Named(string ns, params string[] names) =>
        Types().That().HaveFullNameMatching($@"^Retrofit\.{ns}\.({string.Join("|", names)})(\+.*)?$")
            .As($"{ns} types outside the allowlist");

    private static IObjectProvider<IType> NamespaceExcept(string ns, params string[] allowed) =>
        Types().That().ResideInNamespaceOrBelow($"Retrofit.{ns}")
            .And().DoNotHaveFullNameMatching($@"^Retrofit\.{ns}\.({string.Join("|", allowed)})(\+.*)?$")
            .As($"{ns} types outside the allowlist");

    // Every feature namespace now holds types, so a rule that matches none fails instead of passing vacuously.
    private static void Holds(ArchRule<IType> rule) => rule.Check(Architecture);

    [Fact]
    public void FeatureBoundariesFollowTheAllowlist()
    {
        string[] platformShared = ["ProblemException", "FieldError", "Validations", "RefusalLog", "JavaText", "InstantConverter", "RequestBodyReader"];
        var platform = Namespace("Platform");
        var auth = Namespace("Auth");
        var organization = Namespace("Organization");
        var ticket = Namespace("Ticket");

        // Platform depends on no feature.
        Holds(Types().That().Are(platform).Should().NotDependOnAny(auth).AndShould().NotDependOnAny(organization)
            .AndShould().NotDependOnAny(ticket));

        // Auth: only the shared Platform types, nothing from Organization or Ticket.
        Holds(Types().That().Are(auth).Should().NotDependOnAny(PlatformExcept(platformShared))
            .AndShould().NotDependOnAny(organization).AndShould().NotDependOnAny(ticket));

        // Organization: the shared Platform types plus Role, AuthProblems and SignedInUser from Auth.
        Holds(Types().That().Are(organization).Should().NotDependOnAny(PlatformExcept(platformShared))
            .AndShould().NotDependOnAny(NamespaceExcept("Auth", "Role", "AuthProblems", "SignedInUser"))
            .AndShould().NotDependOnAny(ticket));

        // Ticket: the shared Platform types plus Caller and CallerLookup from Organization, nothing from Auth.
        Holds(Types().That().Are(ticket).Should().NotDependOnAny(PlatformExcept(platformShared))
            .AndShould().NotDependOnAny(NamespaceExcept("Organization", "Caller", "CallerLookup"))
            .AndShould().NotDependOnAny(auth));

        // Nothing depends on Ticket.
        Holds(Types().That().AreNot(ticket).Should().NotDependOnAny(ticket));
    }

    [Fact]
    public void TheBoundaryRulesMatchTypesAndSeeTheDependenciesTheyForbid()
    {
        foreach (var feature in new[] { "Platform", "Auth", "Organization", "Ticket" })
        {
            Assert.NotEmpty(Namespace(feature).GetObjects(Architecture));
        }

        Assert.NotEmpty(PlatformExcept("ProblemException").GetObjects(Architecture));
        Assert.NotEmpty(Named("Organization", "Caller", "CallerLookup").GetObjects(Architecture));

        // Ticket really depends on Caller, so forbidding it must fail: the rules would otherwise pass for any input.
        var forbidden = Types().That().Are(Namespace("Ticket")).Should().NotDependOnAny(Named("Organization", "Caller", "CallerLookup"));
        Assert.ThrowsAny<Exception>(() => forbidden.Check(Architecture));
    }

    [Fact]
    public void EveryTypeIsInternal()
    {
        Types().That().ResideInAssembly(typeof(Program).Assembly).And().AreNotNested()
            .Should().BeInternal().Check(Architecture);
    }
}
