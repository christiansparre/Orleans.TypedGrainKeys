using System.Reflection;
using System.Runtime.Loader;
using Orleans.TypedGrainKeys.Tests.Generator;
using Orleans.TypedGrainKeys.Tests.Keys;

namespace Orleans.TypedGrainKeys.Tests;

/// <summary>The runtime check of the names listed by <see cref="GrainKeyNameAttribute"/>.</summary>
public class GrainKeyNamesTests
{
    private static readonly Assembly ThisAssembly = typeof(GrainKeyNamesTests).Assembly;

    [Test]
    public async Task Lists_Generated_And_Hand_Written_Keys()
    {
        var names = GrainKeyNames.GetNames(ThisAssembly).Select(a => (a.Name, a.KeyType)).ToList();

        await Assert.That(names).Contains(("user", typeof(UserGrainKey)));
        await Assert.That(names).Contains(("hand-written", typeof(HandWrittenGrainKey)));
    }

    [Test]
    public async Task Hand_Written_Key_With_An_Invalid_Name_Is_Not_Listed()
    {
        var names = GrainKeyNames.GetNames(ThisAssembly).Select(a => a.KeyType);

        await Assert.That(names).DoesNotContain(typeof(InvalidNameGrainKey));
    }

    [Test]
    public async Task Unique_Names_Pass()
    {
        GrainKeyNames.EnsureUnique(ThisAssembly, ThisAssembly, typeof(GrainKeyNames).Assembly);
    }

    [Test]
    public async Task Duplicate_Names_Across_Assemblies_Throw()
    {
        var context = new AssemblyLoadContext(nameof(Duplicate_Names_Across_Assemblies_Throw), isCollectible: true);
        try
        {
            var contracts = Load(context, "RuntimeContracts", "namespace Contracts; [Orleans.GrainKey(\"user\")] public partial record UserKey(int Id);");
            var billing = Load(context, "RuntimeBilling", "namespace Billing; [Orleans.GrainKey(\"user\")] public partial record MemberKey(string Name);");

            var exception = Assert.Throws<InvalidOperationException>(() => GrainKeyNames.EnsureUnique(contracts, billing));

            await Assert.That(exception.Message).IsEqualTo(
                "Grain key names must be unique so keys of different types can't be mixed up. " +
                "'user' is used by 'Billing.MemberKey' (RuntimeBilling), 'Contracts.UserKey' (RuntimeContracts).");
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(AssemblyLoadContext context, string name, string source)
    {
        using var stream = new MemoryStream(GeneratorHarness.BuildLibraryImage(name, source));
        return context.LoadFromStream(stream);
    }
}
