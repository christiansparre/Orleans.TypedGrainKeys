using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Orleans.TypedGrainKeys.Generators;

/// <summary>
/// Generates the encode/decode implementation for records marked with <c>[GrainKey]</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class GrainKeyGenerator : IIncrementalGenerator
{
    internal const string GrainKeyAttributeName = "Orleans.GrainKeyAttribute";

    internal const string TypedGrainKeyInterfaceMetadataName = "Orleans.ITypedGrainKey`1";

    /// <summary>The name of the parsing step, used by tests to verify incremental caching.</summary>
    public const string TrackingName = "GrainKeys";

    /// <summary>The name of the step that finds hand-written keys, used by tests to verify incremental caching.</summary>
    public const string HandWrittenTrackingName = "HandWrittenGrainKeys";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var results = context.SyntaxProvider.ForAttributeWithMetadataName(
            GrainKeyAttributeName,
            predicate: static (node, _) => node is TypeDeclarationSyntax,
            transform: static (ctx, ct) => Parse(ctx, ct))
            .WithTrackingName(TrackingName);

        context.RegisterSourceOutput(results, static (spc, result) =>
        {
            foreach (var diagnostic in result.Diagnostics)
            {
                spc.ReportDiagnostic(diagnostic.ToDiagnostic());
            }

            if (result.Key is { } key)
            {
                spc.AddSource($"{key.FullyQualifiedName.Replace("global::", "")}.GrainKey.g.cs", GrainKeyEmitter.Emit(key));
            }
        });

        // Hand-written keys get no implementation, only an entry in the assembly's list of grain key names.
        var handWritten = context.SyntaxProvider.CreateSyntaxProvider(
            predicate: static (node, _) => node is PropertyDeclarationSyntax { Identifier.ValueText: "GrainKeyName" } property
                && property.Modifiers.Any(SyntaxKind.StaticKeyword),
            transform: static (ctx, ct) => ParseHandWritten(ctx, ct))
            .Where(static key => key is not null)
            .WithTrackingName(HandWrittenTrackingName);

        context.RegisterSourceOutput(handWritten, static (spc, key) =>
            spc.AddSource(key!.HintName, GrainKeyEmitter.EmitNameAttribute(key)));
    }

    /// <summary>
    /// Finds a hand-written <c>ITypedGrainKey&lt;T&gt;</c> whose <c>GrainKeyName</c> returns a constant, and that an
    /// assembly attribute can refer to. Anything else is skipped: its author can add the attribute by hand.
    /// </summary>
    private static HandWrittenKeyModel? ParseHandWritten(GeneratorSyntaxContext context, CancellationToken cancellationToken)
    {
        var property = (PropertyDeclarationSyntax)context.Node;
        if (context.SemanticModel.GetDeclaredSymbol(property, cancellationToken) is not IPropertySymbol { IsStatic: true, Type.SpecialType: SpecialType.System_String } symbol)
        {
            return null;
        }

        var type = symbol.ContainingType;
        var typedGrainKey = context.SemanticModel.Compilation.GetTypeByMetadataName(TypedGrainKeyInterfaceMetadataName);
        if (typedGrainKey is null
            || !IsReachableFromAssemblyAttribute(type)
            || type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == GrainKeyAttributeName)
            || !type.AllInterfaces.Any(i => SymbolEqualityComparer.Default.Equals(i.OriginalDefinition, typedGrainKey)
                && SymbolEqualityComparer.Default.Equals(i.TypeArguments[0], type)))
        {
            return null;
        }

        var expression = property.ExpressionBody?.Expression
            ?? property.Initializer?.Value
            ?? property.AccessorList?.Accessors.FirstOrDefault(a => a.IsKind(SyntaxKind.GetAccessorDeclaration)) switch
            {
                { ExpressionBody: { } body } => body.Expression,
                { Body.Statements: { Count: 1 } statements } when statements[0] is ReturnStatementSyntax { Expression: { } returned } => returned,
                _ => null
            };

        if (expression is null
            || context.SemanticModel.GetConstantValue(expression, cancellationToken) is not { HasValue: true, Value: string name }
            || !IsValidName(name))
        {
            return null;
        }

        var fullyQualifiedName = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
        return new HandWrittenKeyModel(fullyQualifiedName, name, $"{fullyQualifiedName.Replace("global::", "")}.GrainKeyName.g.cs");
    }

    /// <summary>Whether <c>typeof</c> in an assembly attribute can name the type: it must not be generic, file-local or private.</summary>
    private static bool IsReachableFromAssemblyAttribute(INamedTypeSymbol type)
    {
        for (var current = type; current is not null; current = current.ContainingType)
        {
            if (current.IsGenericType
                || current.IsFileLocal
                || current.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Internal or Accessibility.ProtectedOrInternal))
            {
                return false;
            }
        }

        return true;
    }

    private static ParseResult Parse(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken)
    {
        var symbol = (INamedTypeSymbol)context.TargetSymbol;
        var syntax = (TypeDeclarationSyntax)context.TargetNode;
        var location = syntax.Identifier.GetLocation();
        var diagnostics = new List<DiagnosticModel>();

        void Report(DiagnosticDescriptor descriptor, Location? at, params string[] arguments) =>
            diagnostics.Add(new DiagnosticModel(descriptor, at, new EquatableArray<string>(arguments)));

        if (!symbol.IsRecord)
        {
            Report(DiagnosticDescriptors.NotARecord, location, symbol.Name);
            return Failed(diagnostics);
        }

        // A missing name argument is already a compiler error, so there's nothing to add.
        var attribute = context.Attributes[0];
        if (attribute.ConstructorArguments.Length != 1)
        {
            return Failed(diagnostics);
        }

        var grainKeyName = attribute.ConstructorArguments[0].Value as string;
        if (!IsValidName(grainKeyName))
        {
            var nameLocation = attribute.ApplicationSyntaxReference?.GetSyntax(cancellationToken) is AttributeSyntax { ArgumentList.Arguments: { Count: > 0 } arguments }
                ? arguments[0].GetLocation()
                : location;
            Report(DiagnosticDescriptors.InvalidName, nameLocation, grainKeyName ?? "null", symbol.Name);
        }

        if (!syntax.Modifiers.Any(SyntaxKind.PartialKeyword))
        {
            Report(DiagnosticDescriptors.NotPartial, location, symbol.Name);
        }

        if (symbol.ContainingType is not null)
        {
            Report(DiagnosticDescriptors.UnsupportedDeclaration, location, symbol.Name, "nested inside another type");
        }

        if (symbol.IsGenericType)
        {
            Report(DiagnosticDescriptors.UnsupportedDeclaration, location, symbol.Name, "generic");
        }

        if (symbol.IsAbstract)
        {
            Report(DiagnosticDescriptors.UnsupportedDeclaration, location, symbol.Name, "abstract");
        }

        var parameters = GetPositionalParameters(symbol, context.SemanticModel.Compilation, cancellationToken);
        if (parameters.Count == 0)
        {
            Report(DiagnosticDescriptors.NoParameters, location, symbol.Name);
        }

        var parts = new List<PartModel>();
        foreach (var parameter in parameters)
        {
            var kind = Classify(parameter.Type);
            if (kind is null)
            {
                Report(
                    DiagnosticDescriptors.UnsupportedPartType,
                    parameter.Locations.FirstOrDefault() ?? location,
                    parameter.Name,
                    symbol.Name,
                    parameter.Type.ToDisplayString());
                continue;
            }

            parts.Add(new PartModel(
                EscapeIdentifier(parameter.Name),
                kind.Value,
                parameter.Type.WithNullableAnnotation(NullableAnnotation.NotAnnotated).ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)));
        }

        if (diagnostics.Count > 0)
        {
            return Failed(diagnostics);
        }

        var key = new KeyModel(
            Namespace: symbol.ContainingNamespace.IsGlobalNamespace ? null : symbol.ContainingNamespace.ToDisplayString(),
            Name: symbol.Name,
            FullyQualifiedName: symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            GrainKeyName: grainKeyName!,
            IsPublic: symbol.DeclaredAccessibility == Accessibility.Public,
            IsValueType: symbol.IsValueType,
            IsReadOnly: symbol.IsReadOnly,
            Parts: new EquatableArray<PartModel>(parts));

        return new ParseResult(key, new EquatableArray<DiagnosticModel>([]));
    }

    private static ParseResult Failed(List<DiagnosticModel> diagnostics) =>
        new(null, new EquatableArray<DiagnosticModel>(diagnostics));

    /// <summary>
    /// Finds the parameters of the record's primary constructor, from whichever partial declaration has the parameter list.
    /// </summary>
    private static IReadOnlyList<IParameterSymbol> GetPositionalParameters(INamedTypeSymbol symbol, Compilation compilation, CancellationToken cancellationToken)
    {
        foreach (var reference in symbol.DeclaringSyntaxReferences)
        {
            if (reference.GetSyntax(cancellationToken) is not RecordDeclarationSyntax { ParameterList: { } parameterList })
            {
                continue;
            }

            var semanticModel = compilation.GetSemanticModel(parameterList.SyntaxTree);
            return parameterList.Parameters
                .Select(p => semanticModel.GetDeclaredSymbol(p, cancellationToken))
                .OfType<IParameterSymbol>()
                .ToList();
        }

        return [];
    }

    private static PartKind? Classify(ITypeSymbol type)
    {
        if (type.IsReferenceType && type.NullableAnnotation == NullableAnnotation.Annotated)
        {
            return null;
        }

        switch (type.SpecialType)
        {
            case SpecialType.System_String: return PartKind.String;
            case SpecialType.System_Int32: return PartKind.Int32;
            case SpecialType.System_Int64: return PartKind.Int64;
            case SpecialType.System_Boolean: return PartKind.Boolean;
            case SpecialType.System_DateTime: return PartKind.DateTime;
            case SpecialType.System_Nullable_T: return null;
        }

        if (type.TypeKind == TypeKind.Enum)
        {
            return PartKind.Enum;
        }

        if (type.ContainingNamespace is { Name: "System", ContainingNamespace.IsGlobalNamespace: true })
        {
            switch (type.MetadataName)
            {
                case "Guid": return PartKind.Guid;
                case "DateTimeOffset": return PartKind.DateTimeOffset;
                case "DateOnly": return PartKind.DateOnly;
                case "TimeOnly": return PartKind.TimeOnly;
                case "TimeSpan": return PartKind.TimeSpan;
            }
        }

        if (type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T)
        {
            return null;
        }

        var isGrainKey = type.GetAttributes().Any(a => a.AttributeClass?.ToDisplayString() == GrainKeyAttributeName);
        return isGrainKey ? PartKind.Nested : null;
    }

    /// <summary>Keep in sync with <c>GrainKeyFormat.GetValidName</c> in the library.</summary>
    internal static bool IsValidName(string? name) =>
        !string.IsNullOrEmpty(name) && name!.All(c => c is (>= 'a' and <= 'z') or (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-' or '_' or '.');

    private static string EscapeIdentifier(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;
}
