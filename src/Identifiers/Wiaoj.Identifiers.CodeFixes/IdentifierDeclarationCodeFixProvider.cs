using System.Collections.Immutable;
using System.Composition;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;

namespace Wiaoj.Identifiers.CodeFixes;

/// <summary>Repairs an empty identifier declaration without removing a user-defined member or parameter.</summary>
[ExportCodeFixProvider(LanguageNames.CSharp, Name = nameof(IdentifierDeclarationCodeFixProvider)), Shared]
public sealed class IdentifierDeclarationCodeFixProvider : CodeFixProvider {
    private const string Title = "Use readonly partial record struct";

    public override ImmutableArray<string> FixableDiagnosticIds => ["WIAOJID002"];

    public override FixAllProvider? GetFixAllProvider() => null;

    public override async Task RegisterCodeFixesAsync(CodeFixContext context) {
        SyntaxNode? root = await context.Document.GetSyntaxRootAsync(context.CancellationToken).ConfigureAwait(false);
        SemanticModel? model = await context.Document.GetSemanticModelAsync(context.CancellationToken).ConfigureAwait(false);
        if(root is null || model is null)
            return;

        foreach(Diagnostic diagnostic in context.Diagnostics) {
            if(!diagnostic.Location.IsInSource || diagnostic.Location.SourceTree != model.SyntaxTree)
                continue;

            var declaration = root.FindToken(diagnostic.Location.SourceSpan.Start).Parent?
                .FirstAncestorOrSelf<TypeDeclarationSyntax>();
            if(declaration is null || !CanFix(declaration, model, context))
                continue;

            context.RegisterCodeFix(CodeAction.Create(Title, _ => Task.FromResult(
                context.Document.WithSyntaxRoot(root.ReplaceNode(declaration, Fix(declaration)))), Title), diagnostic);
        }
    }

    private static bool CanFix(TypeDeclarationSyntax declaration, SemanticModel model, CodeFixContext context) {
        if(declaration is not StructDeclarationSyntax && !declaration.IsKind(SyntaxKind.RecordStructDeclaration))
            return false;

        if(declaration.ContainsDiagnostics || declaration.ContainsDirectives || declaration.ParameterList is not null ||
           declaration.TypeParameterList is not null || declaration.BaseList is not null || declaration.Members.Count != 0 ||
           declaration.AttributeLists.Sum(static list => list.Attributes.Count) != 1 ||
           declaration.Modifiers.Any(static token => token.Kind() is not
               (SyntaxKind.InternalKeyword or SyntaxKind.PublicKeyword or SyntaxKind.ReadOnlyKeyword or SyntaxKind.PartialKeyword)))
            return false;

        return model.GetDeclaredSymbol(declaration, context.CancellationToken) is {
            ContainingType: null,
            DeclaringSyntaxReferences.Length: 1
        };
    }

    private static RecordDeclarationSyntax Fix(TypeDeclarationSyntax original) {
        var declaration = (TypeDeclarationSyntax)original.WithoutLeadingTrivia();
        var modifiers = declaration.Modifiers;
        if(!modifiers.Any(SyntaxKind.ReadOnlyKeyword)) {
            int partialIndex = modifiers.IndexOf(SyntaxKind.PartialKeyword);
            modifiers = modifiers.Insert(partialIndex < 0 ? modifiers.Count : partialIndex, SyntaxFactory.Token(SyntaxKind.ReadOnlyKeyword));
        }

        if(!modifiers.Any(SyntaxKind.PartialKeyword))
            modifiers = modifiers.Add(SyntaxFactory.Token(SyntaxKind.PartialKeyword));

        RecordDeclarationSyntax record = declaration is RecordDeclarationSyntax existing
            ? existing
            : SyntaxFactory.RecordDeclaration(SyntaxKind.RecordStructDeclaration, SyntaxFactory.Token(SyntaxKind.RecordKeyword), declaration.Identifier)
                .WithClassOrStructKeyword(declaration.Keyword)
                .WithAttributeLists(declaration.AttributeLists)
                .WithOpenBraceToken(declaration.OpenBraceToken)
                .WithCloseBraceToken(declaration.CloseBraceToken)
                .WithSemicolonToken(declaration.SemicolonToken);

        return record.WithModifiers(modifiers)
            .WithLeadingTrivia(original.GetLeadingTrivia())
            .WithAdditionalAnnotations(Formatter.Annotation);
    }
}
