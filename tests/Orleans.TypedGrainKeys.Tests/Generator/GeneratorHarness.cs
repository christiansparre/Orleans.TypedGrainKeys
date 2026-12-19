using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Orleans.TypedGrainKeys.Generators;

namespace Orleans.TypedGrainKeys.Tests.Generator;

/// <summary>Runs the generators over a source snippet and compiles the result.</summary>
internal static class GeneratorHarness
{
    private static readonly CSharpParseOptions ParseOptions = new(LanguageVersion.Latest);

    // Leave out this test assembly: its own keys are listed in its [assembly: GrainKeyName] attributes, and the analyzer
    // would report the snippets' keys as clashing with them.
    private static readonly MetadataReference[] References =
        ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!)
            .Split(Path.PathSeparator)
            .Where(path => !string.Equals(path, typeof(GeneratorHarness).Assembly.Location, StringComparison.OrdinalIgnoreCase))
            .Append(typeof(GrainKeyAttribute).Assembly.Location)
            .Append(typeof(Grain).Assembly.Location)
            .Append(typeof(Grain<object>).Assembly.Location)
            .Distinct()
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToArray();

    public static GeneratorRun Run(string source)
    {
        var compilation = CreateCompilation(source);

        var driver = CreateDriver().RunGeneratorsAndUpdateCompilation(compilation, out var output, out var generatorDiagnostics);

        return new GeneratorRun(
            generatorDiagnostics,
            output.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToImmutableArray(),
            driver.GetRunResult().Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString()).ToImmutableArray());
    }

    /// <summary>Runs the generators as a project that generates XML docs would, and returns the documentation warnings in the generated code.</summary>
    public static ImmutableArray<Diagnostic> DocumentationWarnings(string source)
    {
        var parseOptions = ParseOptions.WithDocumentationMode(DocumentationMode.Diagnose);
        var compilation = CreateCompilation("").RemoveAllSyntaxTrees().AddSyntaxTrees(CSharpSyntaxTree.ParseText(source, parseOptions));

        CreateDriver(parseOptions).RunGeneratorsAndUpdateCompilation(compilation, out var output, out _);

        // CS1570 to CS1591 are the compiler's XML documentation warnings.
        return output.GetDiagnostics()
            .Where(d => !compilation.ContainsSyntaxTree(d.Location.SourceTree!) && string.CompareOrdinal(d.Id, "CS1570") >= 0 && string.CompareOrdinal(d.Id, "CS1591") <= 0)
            .ToImmutableArray();
    }

    /// <summary>
    /// Runs the generators, then the analyzer over the generated compilation, and returns the analyzer's diagnostics.
    /// <paramref name="references"/> are extra assemblies, such as ones built with <see cref="BuildLibrary"/>.
    /// </summary>
    public static async Task<ImmutableArray<Diagnostic>> Analyze(string source, params MetadataReference[] references)
    {
        CreateDriver().RunGeneratorsAndUpdateCompilation(CreateCompilation(source, references: references), out var output, out _);

        return await output
            .WithAnalyzers([new GrainKeyAnalyzer()])
            .GetAnalyzerDiagnosticsAsync();
    }

    /// <summary>Runs the generators over <paramref name="source"/> and builds it into an assembly that other snippets can reference.</summary>
    public static MetadataReference BuildLibrary(string assemblyName, string source, params MetadataReference[] references) =>
        MetadataReference.CreateFromImage(BuildLibraryImage(assemblyName, source, references));

    /// <summary>Like <see cref="BuildLibrary"/>, but returns the assembly's bytes, so a test can load it.</summary>
    public static byte[] BuildLibraryImage(string assemblyName, string source, params MetadataReference[] references)
    {
        CreateDriver().RunGeneratorsAndUpdateCompilation(CreateCompilation(source, assemblyName, references), out var output, out _);

        using var stream = new MemoryStream();
        var result = output.Emit(stream);
        if (!result.Success)
        {
            throw new InvalidOperationException($"{assemblyName} doesn't compile: {string.Join(Environment.NewLine, result.Diagnostics)}");
        }

        return stream.ToArray();
    }

    public static CSharpCompilation CreateCompilation(string source, string assemblyName = "GeneratorTests", params MetadataReference[] references) => CSharpCompilation.Create(
        assemblyName,
        [CSharpSyntaxTree.ParseText(source, ParseOptions)],
        References.Concat(references),
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

    public static GeneratorDriver CreateDriver(CSharpParseOptions? parseOptions = null) => CSharpGeneratorDriver.Create(
        generators: [new GrainKeyGenerator().AsSourceGenerator(), new TypedKeyGrainGenerator().AsSourceGenerator()],
        parseOptions: parseOptions ?? ParseOptions,
        driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.None, trackIncrementalGeneratorSteps: true));
}

internal sealed record GeneratorRun(
    ImmutableArray<Diagnostic> GeneratorDiagnostics,
    ImmutableArray<Diagnostic> CompilationErrors,
    ImmutableArray<string> GeneratedSources);

internal static class GeneratorDriverExtensions
{
    /// <summary>The reasons for every output of the tracked step <paramref name="trackingName"/> in the last run.</summary>
    public static List<IncrementalStepRunReason> StepReasons(this GeneratorDriver driver, string trackingName) =>
        driver.GetRunResult().Results
            .SelectMany(r => r.TrackedSteps)
            .Where(step => step.Key == trackingName)
            .SelectMany(step => step.Value)
            .SelectMany(step => step.Outputs)
            .Select(output => output.Reason)
            .ToList();
}
