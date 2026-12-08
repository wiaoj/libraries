using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Wiaoj.Identifiers.Generators;

/// <summary>
/// Generates the members of every <c>readonly partial record struct</c> marked with <c>[Identifier("prefix")]</c>.
/// </summary>
[Generator(LanguageNames.CSharp)]
public sealed class IdentifierGenerator : IIncrementalGenerator {
    private const string AttributeName = "Wiaoj.Identifiers.IdentifierAttribute";
    private const int MaxPrefixLength = 32;

    public void Initialize(IncrementalGeneratorInitializationContext context) {
        var inspections = context.SyntaxProvider.ForAttributeWithMetadataName(
            AttributeName,
            static (node, _) => node is TypeDeclarationSyntax,
            static (context, cancellationToken) => Inspect(context, cancellationToken));

        // A code fix needs the real source tree, not a reconstructed external-file location.
        context.RegisterSourceOutput(inspections.Where(static inspected => inspected.WrongShapeLocation is not null),
            static (output, inspected) => output.ReportDiagnostic(
                Diagnostic.Create(Diagnostics.WrongShape, inspected.WrongShapeLocation, inspected.Target.Name)));
        context.RegisterSourceOutput(inspections.Select(static (inspected, _) => inspected.Target).Collect(),
            static (output, all) => Emit(output, all));
    }

    private static (IdentifierTarget Target, Location? WrongShapeLocation) Inspect(GeneratorAttributeSyntaxContext context, CancellationToken cancellationToken) {
        INamedTypeSymbol symbol = (INamedTypeSymbol)context.TargetSymbol;
        AttributeData attribute = context.Attributes[0];
        string? prefix = attribute.ConstructorArguments.Length == 1 ? attribute.ConstructorArguments[0].Value as string : null;
        LocationInfo location = LocationInfo.From(context.TargetNode.GetLocation());

        List<DiagnosticInfo> diagnostics = [];
        IdentifierValueKind kind = IdentifierValueKind.Snowflake;
        IdentifierCodecKind codec = IdentifierCodecKind.Current;
        foreach(KeyValuePair<string, TypedConstant> argument in attribute.NamedArguments) {
            if(argument.Value.Value is not int selected) {
                continue;
            }

            if(argument.Key == "Kind") {
                kind = (IdentifierValueKind)selected;
            } else if(argument.Key == "Codec") {
                codec = (IdentifierCodecKind)selected;
            }
        }

        if(codec is not (IdentifierCodecKind.Current or IdentifierCodecKind.Plain)) {
            diagnostics.Add(new DiagnosticInfo(Diagnostics.InvalidCodec, location, symbol.Name));
        }

        if(kind is not (IdentifierValueKind.Snowflake or IdentifierValueKind.Guid or IdentifierValueKind.GuidV7)) {
            diagnostics.Add(new DiagnosticInfo(Diagnostics.InvalidKind, location, symbol.Name));
        }

        if(!IsValidPrefix(prefix)) {
            diagnostics.Add(new DiagnosticInfo(Diagnostics.InvalidPrefix, location, symbol.Name, prefix ?? "null"));
        }

        if(symbol.ContainingType is not null || symbol.TypeParameters.Length > 0) {
            diagnostics.Add(new DiagnosticInfo(Diagnostics.NestedOrGeneric, location, symbol.Name));
        }

        bool wrongShape = !IsReadonlyPartialRecordStruct(symbol, cancellationToken);

        bool hasRawTryFromCollision = HasRawTryFromCollision(symbol, context.SemanticModel.Compilation, kind);
        string ns = symbol.ContainingNamespace.IsGlobalNamespace ? "" : symbol.ContainingNamespace.ToDisplayString();
        string accessibility = symbol.DeclaredAccessibility == Accessibility.Public ? "public" : "internal";

        return (new IdentifierTarget(ns, symbol.Name, accessibility, prefix ?? "", kind, codec, location, wrongShape, hasRawTryFromCollision,
            new EquatableArray<DiagnosticInfo>([.. diagnostics])),
            wrongShape ? ((TypeDeclarationSyntax)context.TargetNode).Identifier.GetLocation() : null);
    }

    // Check the merged type symbol, so aliases and members in other partial declarations are included.
    private static bool HasRawTryFromCollision(INamedTypeSymbol symbol, Compilation compilation, IdentifierValueKind kind) {
        bool snowflake = kind == IdentifierValueKind.Snowflake;
        string name = snowflake ? "TryFromSnowflake" : "TryFromGuid";
        INamedTypeSymbol? raw = compilation.GetTypeByMetadataName(
            snowflake ? "Wiaoj.Primitives.Snowflake.SnowflakeId" : "System.Guid");

        foreach(ISymbol member in symbol.GetMembers(name)) {
            if(member is not IMethodSymbol method ||
               (method.Arity == 0 && method.Parameters.Length == 2 &&
                method.Parameters[0].RefKind == RefKind.None &&
                // C# does not allow overloads that differ only by ref/out/in.
                method.Parameters[1].RefKind != RefKind.None &&
                SymbolEqualityComparer.Default.Equals(method.Parameters[0].Type, raw) &&
                SymbolEqualityComparer.Default.Equals(method.Parameters[1].Type, symbol))) {
                return true;
            }
        }

        return false;
    }

    /// <summary>Every declaration must be a <c>readonly partial record struct</c> with no parameter list of its own.</summary>
    private static bool IsReadonlyPartialRecordStruct(INamedTypeSymbol symbol, CancellationToken cancellationToken) {
        foreach(SyntaxReference reference in symbol.DeclaringSyntaxReferences) {
            if(reference.GetSyntax(cancellationToken) is not RecordDeclarationSyntax record
               || !record.ClassOrStructKeyword.IsKind(SyntaxKind.StructKeyword)
               || !record.Modifiers.Any(SyntaxKind.PartialKeyword)
               || !record.Modifiers.Any(SyntaxKind.ReadOnlyKeyword)
               || record.ParameterList is not null) {
                return false;
            }
        }

        return symbol.DeclaringSyntaxReferences.Length > 0;
    }

    /// <summary>The same rule as <c>IdCodec.IsValidPrefix</c>, which the generator cannot reference.</summary>
    internal static bool IsValidPrefix(string? prefix) {
        if(string.IsNullOrEmpty(prefix) || prefix!.Length > MaxPrefixLength || prefix[0] is < 'a' or > 'z' || prefix[prefix.Length - 1] == '_') {
            return false;
        }

        for(int i = 1; i < prefix.Length; i++) {
            char c = prefix[i];
            bool allowed = c is (>= 'a' and <= 'z') or (>= '0' and <= '9') || (c == '_' && prefix[i - 1] != '_');
            if(!allowed) {
                return false;
            }
        }

        return true;
    }

    private static void Emit(SourceProductionContext output, ImmutableArray<IdentifierTarget> targets) {
        HashSet<string> seen = [];
        foreach(IGrouping<string, IdentifierTarget> group in targets.Where(t => IsValidPrefix(t.Prefix)).GroupBy(t => t.Prefix)) {
            if(group.Count() > 1) {
                string names = string.Join(", ", group.Select(t => t.FullName).OrderBy(n => n, System.StringComparer.Ordinal));
                foreach(IdentifierTarget target in group) {
                    output.ReportDiagnostic(Diagnostic.Create(Diagnostics.DuplicatePrefix, target.Location.ToLocation(), target.Prefix, names));
                }
            }
        }

        foreach(IdentifierTarget target in targets) {
            foreach(DiagnosticInfo diagnostic in target.Diagnostics) {
                output.ReportDiagnostic(diagnostic.ToDiagnostic());
            }

            // A struct the rules refuse gets no members: the diagnostic is the one error, not a cascade from invalid code.
            if(target.WrongShape || target.Diagnostics.Count > 0 || !seen.Add(target.FullName)) {
                continue;
            }

            output.AddSource($"{target.FullName}.Identifier.g.cs", SourceText.From(IdentifierEmitter.Emit(target), System.Text.Encoding.UTF8));
        }
    }
}
