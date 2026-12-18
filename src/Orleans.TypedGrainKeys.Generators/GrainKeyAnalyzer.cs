using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Orleans.TypedGrainKeys.Generators;

/// <summary>
/// Reports grain key names used by more than one key (TGK010 on a key in this project, TGK012 when only referenced
/// assemblies clash), and string keys passed to <c>IGrainFactory.GetGrain</c> for grain interfaces that have a typed key (TGK011).
/// </summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GrainKeyAnalyzer : DiagnosticAnalyzer
{
    internal const string GrainKeyNameAttributeName = "Orleans.GrainKeyNameAttribute";

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics { get; } =
        [DiagnosticDescriptors.DuplicateName, DiagnosticDescriptors.StringKeyForTypedGrain, DiagnosticDescriptors.DuplicateNameInReferences];

    public override void Initialize(AnalysisContext context)
    {
        // Generated code, like the GetGrain extensions, legitimately passes the encoded string.
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();
        context.RegisterCompilationStartAction(OnCompilationStart);
    }

    private static void OnCompilationStart(CompilationStartAnalysisContext context)
    {
        var compilation = context.Compilation;
        var grainKeyAttribute = compilation.GetTypeByMetadataName(GrainKeyGenerator.GrainKeyAttributeName);
        var grainWithTypedKey = compilation.GetTypeByMetadataName(TypedKeyGrainGenerator.TypedKeyInterfaceMetadataName);
        var grainFactory = compilation.GetTypeByMetadataName("Orleans.IGrainFactory");

        if (grainKeyAttribute is not null)
        {
            var names = new ConcurrentBag<(string Name, INamedTypeSymbol Key)>();

            context.RegisterSymbolAction(symbolContext =>
            {
                var key = (INamedTypeSymbol)symbolContext.Symbol;
                var attribute = key.GetAttributes().FirstOrDefault(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, grainKeyAttribute));
                if (attribute is { ConstructorArguments.Length: 1 } && attribute.ConstructorArguments[0].Value is string name)
                {
                    names.Add((name, key));
                }
            }, SymbolKind.NamedType);

            var grainKeyNameAttribute = compilation.GetTypeByMetadataName(GrainKeyNameAttributeName);
            context.RegisterCompilationEndAction(endContext => ReportDuplicateNames(endContext, names, grainKeyNameAttribute));
        }

        if (grainWithTypedKey is not null && grainFactory is not null)
        {
            context.RegisterOperationAction(
                operationContext => AnalyzeInvocation(operationContext, grainFactory, grainWithTypedKey),
                OperationKind.Invocation);
        }
    }

    /// <summary>
    /// Reports names used by more than one key. The keys come from <c>[GrainKey]</c> types in this project, and from the
    /// <c>[assembly: GrainKeyName]</c> lists of this project (which include its hand-written keys) and of every referenced
    /// assembly. A host project references every key assembly, so it sees clashes between projects that don't reference each other.
    /// </summary>
    private static void ReportDuplicateNames(
        CompilationAnalysisContext context,
        ConcurrentBag<(string Name, INamedTypeSymbol Key)> sourceKeys,
        INamedTypeSymbol? grainKeyNameAttribute)
    {
        var compilation = context.Compilation;
        var keys = sourceKeys.ToList();

        if (grainKeyNameAttribute is not null)
        {
            keys.AddRange(ReadNameList(compilation.Assembly, grainKeyNameAttribute));

            // Only assemblies built against this library can list key names, so skip reading the attributes of the rest.
            var libraryName = grainKeyNameAttribute.ContainingAssembly.Identity.Name;
            foreach (var assembly in compilation.SourceModule.ReferencedAssemblySymbols)
            {
                context.CancellationToken.ThrowIfCancellationRequested();
                if (assembly.Modules.Any(m => m.ReferencedAssemblies.Any(r => r.Name == libraryName)))
                {
                    keys.AddRange(ReadNameList(assembly, grainKeyNameAttribute));
                }
            }
        }

        var duplicates = keys
            .Distinct(NameAndKeyComparer.Instance)
            .GroupBy(k => k.Name, System.StringComparer.Ordinal)
            .Where(g => g.Count() > 1);

        foreach (var group in duplicates)
        {
            var groupKeys = group.Select(k => k.Key).OrderBy(Quote, System.StringComparer.Ordinal).ToList();
            var local = groupKeys.Where(k => SymbolEqualityComparer.Default.Equals(k.ContainingAssembly, compilation.Assembly)).ToList();

            foreach (var key in local)
            {
                var others = string.Join(", ", groupKeys.Where(k => !SymbolEqualityComparer.Default.Equals(k, key)).Select(Quote));
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DuplicateName, key.Locations.FirstOrDefault(l => l.IsInSource), key.Name, group.Key, others));
            }

            if (local.Count == 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    DiagnosticDescriptors.DuplicateNameInReferences, Location.None, group.Key, string.Join(", ", groupKeys.Select(Quote))));
            }
        }

        // A key in another assembly also names that assembly.
        string Quote(INamedTypeSymbol key) =>
            SymbolEqualityComparer.Default.Equals(key.ContainingAssembly, compilation.Assembly)
                ? $"'{key.ToDisplayString()}'"
                : $"'{key.ToDisplayString()}' in '{key.ContainingAssembly.Identity.Name}'";
    }

    private static IEnumerable<(string Name, INamedTypeSymbol Key)> ReadNameList(IAssemblySymbol assembly, INamedTypeSymbol grainKeyNameAttribute) =>
        assembly.GetAttributes()
            .Where(a => SymbolEqualityComparer.Default.Equals(a.AttributeClass, grainKeyNameAttribute)
                && a.ConstructorArguments.Length == 2
                && a.ConstructorArguments[0].Value is string
                && a.ConstructorArguments[1].Value is INamedTypeSymbol)
            .Select(a => ((string)a.ConstructorArguments[0].Value!, (INamedTypeSymbol)a.ConstructorArguments[1].Value!));

    private sealed class NameAndKeyComparer : IEqualityComparer<(string Name, INamedTypeSymbol Key)>
    {
        public static readonly NameAndKeyComparer Instance = new();

        public bool Equals((string Name, INamedTypeSymbol Key) x, (string Name, INamedTypeSymbol Key) y) =>
            x.Name == y.Name && SymbolEqualityComparer.Default.Equals(x.Key, y.Key);

        public int GetHashCode((string Name, INamedTypeSymbol Key) obj) =>
            unchecked(obj.Name.GetHashCode() * 31 + SymbolEqualityComparer.Default.GetHashCode(obj.Key));
    }

    private static void AnalyzeInvocation(OperationAnalysisContext context, INamedTypeSymbol grainFactory, INamedTypeSymbol grainWithTypedKey)
    {
        var method = ((IInvocationOperation)context.Operation).TargetMethod;

        if (method.Name != "GetGrain"
            || method.TypeArguments.Length != 1
            || method.Parameters.Length == 0
            || method.Parameters[0].Type.SpecialType != SpecialType.System_String)
        {
            return;
        }

        var containingType = method.ContainingType;
        if (!SymbolEqualityComparer.Default.Equals(containingType, grainFactory)
            && !containingType.AllInterfaces.Contains(grainFactory, SymbolEqualityComparer.Default))
        {
            return;
        }

        // Only concrete grain interfaces; a type parameter is checked where it's instantiated.
        if (method.TypeArguments[0] is not INamedTypeSymbol grainInterface)
        {
            return;
        }

        var typedKey = grainInterface.AllInterfaces
            .Append(grainInterface)
            .FirstOrDefault(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, grainWithTypedKey));

        if (typedKey is null)
        {
            return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            DiagnosticDescriptors.StringKeyForTypedGrain,
            context.Operation.Syntax.GetLocation(),
            grainInterface.ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat),
            typedKey.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.CSharpShortErrorMessageFormat)));
    }
}
