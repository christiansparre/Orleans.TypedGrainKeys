using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Orleans.TypedGrainKeys.Generators;

namespace Orleans.TypedGrainKeys.Tests.Generator;

/// <summary>The generated <c>[assembly: GrainKeyName]</c> list, and duplicate names across assemblies.</summary>
public class GrainKeyNameListTests
{
    private const string Contracts = """
        using Orleans;
        namespace Contracts;
        [GrainKey("user")] public partial record UserKey(System.Guid TenantId, int UserId);
        """;

    private const string Billing = """
        using Orleans;
        namespace Billing;
        [GrainKey("user")] public partial record MemberKey(System.Guid TenantId, string Name);
        """;

    [Test]
    public async Task Generated_Keys_Are_Listed_In_The_Assembly()
    {
        var run = GeneratorHarness.Run("""
            using Orleans;
            namespace App;
            [GrainKey("user")] public partial record UserKey(int Id);
            """);

        await Assert.That(run.CompilationErrors).IsEmpty();
        await Assert.That(run.GeneratedSources.Single())
            .Contains("[assembly: global::Orleans.GrainKeyNameAttribute(\"user\", typeof(global::App.UserKey))]");
    }

    [Test]
    [Arguments("public static string GrainKeyName => \"member\";")]
    [Arguments("public static string GrainKeyName { get; } = \"member\";")]
    [Arguments("public static string GrainKeyName { get { return \"member\"; } }")]
    [Arguments("public static string GrainKeyName => Names.Member;")]
    [Arguments("static string ITypedGrainKey<MemberKey>.GrainKeyName => \"member\";")]
    public async Task Hand_Written_Keys_With_A_Constant_Name_Are_Listed(string grainKeyName)
    {
        var run = GeneratorHarness.Run(HandWritten("public", grainKeyName));

        await Assert.That(run.CompilationErrors).IsEmpty();
        await Assert.That(run.GeneratedSources.Single())
            .Contains("[assembly: global::Orleans.GrainKeyNameAttribute(\"member\", typeof(global::App.MemberKey))]");
    }

    [Test]
    [Arguments("public", "public static string GrainKeyName => string.Concat(\"mem\", \"ber\");")]
    [Arguments("public", "public static string GrainKeyName => \"bad|name\";")]
    [Arguments("file", "public static string GrainKeyName => \"member\";")]
    public async Task Hand_Written_Keys_That_Cant_Be_Listed_Are_Skipped(string accessibility, string grainKeyName)
    {
        var run = GeneratorHarness.Run(HandWritten(accessibility, grainKeyName));

        await Assert.That(run.CompilationErrors).IsEmpty();
        await Assert.That(run.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task Private_Nested_Hand_Written_Keys_Are_Skipped()
    {
        var run = GeneratorHarness.Run($$"""
            {{HandWrittenUsings}}
            public class Outer
            {
                private record Key(int Id) : ITypedGrainKey<Key>
                {
                    public static string GrainKeyName => "key";
                    public static string Format(Key key) => TypedGrainKeyWriter.Create<Key>().Write(key.Id).Build();
                    public static Key Parse(string key) { using var reader = TypedGrainKeyReader.Create<Key>(key); return new Key(reader.ReadInt32()); }
                }
            }
            """);

        await Assert.That(run.CompilationErrors).IsEmpty();
        await Assert.That(run.GeneratedSources).IsEmpty();
    }

    [Test]
    public async Task Hand_Written_Key_With_The_Name_Of_A_Generated_Key_Is_Reported()
    {
        var diagnostics = await GeneratorHarness.Analyze(HandWritten("public", "public static string GrainKeyName => \"member\";") + """

            [GrainKey("member")] public partial record OtherKey(int Id);
            """);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["TGK010", "TGK010"]);
        await Assert.That(diagnostics.Select(d => d.GetMessage()))
            .Contains("Grain key 'MemberKey' has the name 'member', which is also used by 'App.OtherKey'. Give each key a unique name so their keys can't be mixed up.");
    }

    [Test]
    public async Task Key_With_The_Name_Of_A_Key_In_A_Referenced_Assembly_Is_Reported()
    {
        var contracts = GeneratorHarness.BuildLibrary("Contracts", Contracts);

        var diagnostics = await GeneratorHarness.Analyze("""
            using Orleans;
            namespace App;
            [GrainKey("user")] public partial record MemberKey(System.Guid TenantId, string Name);
            """, contracts);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["TGK010"]);
        await Assert.That(diagnostics[0].Location.IsInSource).IsTrue();
        await Assert.That(diagnostics[0].GetMessage())
            .IsEqualTo("Grain key 'MemberKey' has the name 'user', which is also used by 'Contracts.UserKey' in 'Contracts'. Give each key a unique name so their keys can't be mixed up.");
    }

    [Test]
    public async Task Keys_In_Sibling_Assemblies_With_The_Same_Name_Are_Reported_In_The_Host()
    {
        var contracts = GeneratorHarness.BuildLibrary("Contracts", Contracts);
        var billing = GeneratorHarness.BuildLibrary("Billing", Billing);

        var diagnostics = await GeneratorHarness.Analyze("namespace Host; public static class Program { }", contracts, billing);

        await Assert.That(diagnostics.Select(d => d.Id)).IsEquivalentTo(["TGK012"]);
        await Assert.That(diagnostics[0].Severity).IsEqualTo(DiagnosticSeverity.Error);
        await Assert.That(diagnostics[0].GetMessage())
            .IsEqualTo("The grain key name 'user' is used by 'Billing.MemberKey' in 'Billing', 'Contracts.UserKey' in 'Contracts'. Give each key a unique name so their keys can't be mixed up.");
    }

    [Test]
    public async Task Keys_From_A_Referenced_Assembly_Are_Not_Reported_Against_Themselves()
    {
        var contracts = GeneratorHarness.BuildLibrary("Contracts", Contracts);
        var services = GeneratorHarness.BuildLibrary("Services", """
            using Orleans;
            namespace Services;
            [GrainKey("order")] public partial record OrderKey(Contracts.UserKey User, int OrderId);
            """, contracts);

        // The host sees Contracts directly and through Services, and Services lists only its own key.
        var diagnostics = await GeneratorHarness.Analyze("namespace Host; public static class Program { }", contracts, services);

        await Assert.That(diagnostics).IsEmpty();
    }

    [Test]
    public async Task Caches_Hand_Written_Keys_When_An_Unrelated_File_Changes()
    {
        var compilation = GeneratorHarness.CreateCompilation(HandWritten("public", "public static string GrainKeyName => \"member\";"));

        var driver = GeneratorHarness.CreateDriver().RunGenerators(compilation);
        driver = driver.RunGenerators(compilation.AddSyntaxTrees(CSharpSyntaxTree.ParseText("namespace App; public class Unrelated { }")));

        var outputs = driver.StepReasons(GrainKeyGenerator.HandWrittenTrackingName);

        await Assert.That(outputs).IsNotEmpty();
        await Assert.That(outputs.All(reason => reason is IncrementalStepRunReason.Cached or IncrementalStepRunReason.Unchanged)).IsTrue();
    }

    private const string HandWrittenUsings = """
        using Orleans;
        namespace App;
        public static class Names { public const string Member = "member"; }
        """;

    private static string HandWritten(string accessibility, string grainKeyName) => $$"""
        {{HandWrittenUsings}}
        {{accessibility}} record MemberKey(int Id) : ITypedGrainKey<MemberKey>
        {
            {{grainKeyName}}
            public static string Format(MemberKey key) => TypedGrainKeyWriter.Create<MemberKey>().Write(key.Id).Build();
            public static MemberKey Parse(string key) { using var reader = TypedGrainKeyReader.Create<MemberKey>(key); return new MemberKey(reader.ReadInt32()); }
        }
        """;
}
