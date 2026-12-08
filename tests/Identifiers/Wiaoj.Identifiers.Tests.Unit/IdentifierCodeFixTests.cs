using System.Collections.Immutable;
using System.Composition.Hosting;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CodeActions;
using Microsoft.CodeAnalysis.CodeFixes;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Wiaoj.Identifiers.CodeFixes;
using Wiaoj.Identifiers.Generators;

namespace Wiaoj.Identifiers.Tests.Unit;

[Trait("Category", "Unit")]
[Trait("Feature", "Identifiers")]
public sealed class IdentifierCodeFixTests {
    private static readonly ImmutableArray<MetadataReference> References = [
        .. (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("Runtime references are unavailable."))
            .Split(Path.PathSeparator).Select(path => MetadataReference.CreateFromFile(path)),
        MetadataReference.CreateFromFile(typeof(IdCodec).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(Primitives.Snowflake.SnowflakeId).Assembly.Location)
    ];

    [Theory]
    [InlineData("public struct OrderId { }")]
    [InlineData("public partial record struct OrderId;")]
    [InlineData("public readonly record struct OrderId;")]
    public async Task Quick_fix_repairs_the_actual_diagnostic_and_emitted_ID_runs(string declaration) {
        using AdhocWorkspace workspace = new();
        Document original = CreateDocument(workspace, $$"""
            using Wiaoj.Identifiers;
            namespace Shop;
            // Declaration comment
            [Identifier("order", Codec = IdentifierCodec.Plain)]
            {{declaration}} // Existing trailing comment

            public static class Consumer {
                public static string UseIdentifier() {
                    var id = OrderId.From(new(61));
                    return OrderId.Parse(id.ToString()).ToString();
                }
            }
            """);

        (Diagnostic diagnostic, CodeAction action) = Assert.Single(await GetActionsAsync(original));
        SyntaxTree? originalTree = await original.GetSyntaxTreeAsync(TestContext.Current.CancellationToken);
        Assert.Same(originalTree, diagnostic.Location.SourceTree);
        Assert.Equal("OrderId", (await original.GetTextAsync(TestContext.Current.CancellationToken))
            .ToString(diagnostic.Location.SourceSpan));
        var change = Assert.Single((await action.GetOperationsAsync(TestContext.Current.CancellationToken))
            .OfType<ApplyChangesOperation>());
        Document changed = change.ChangedSolution.GetDocument(original.Id)
            ?? throw new InvalidOperationException("Quick Fix removed the original document.");
        SourceText fixedText = await changed.GetTextAsync(TestContext.Current.CancellationToken);
        Assert.Contains("public readonly partial record struct OrderId", fixedText.ToString());
        Assert.Contains("// Declaration comment", fixedText.ToString());
        Assert.Contains("// Existing trailing comment", fixedText.ToString());
        Assert.Contains("[Identifier(\"order\", Codec = IdentifierCodec.Plain)]", fixedText.ToString());

        // Reparse the text a user's IDE saves, not just the rewritten in-memory syntax node.
        (Compilation output, ImmutableArray<Diagnostic> diagnostics) = await GenerateAsync(original.WithText(fixedText));
        Assert.Empty(diagnostics);
        using MemoryStream dll = new();
        var emit = output.Emit(dll, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        dll.Position = 0;

        AssemblyLoadContext load = new("repaired-identifier", isCollectible: true);
        try {
            Assembly assembly = load.LoadFromStream(dll);
            MethodInfo? method = assembly.GetType("Shop.Consumer")?.GetMethod("UseIdentifier");
            Assert.NotNull(method);
            Assert.Equal("order_z", method.Invoke(null, null));
        }
        finally {
            load.Unload();
        }
    }

    [Theory]
    [InlineData("public struct OrderId { public int Custom; }")]
    [InlineData("public record struct OrderId(int Value);")]
    [InlineData("public partial struct OrderId { } public partial struct OrderId { }")]
    [InlineData("public struct OrderId<T> { }")]
    [InlineData("public ref struct OrderId { }")]
    [InlineData("public struct OrderId : System.IDisposable { }")]
    [InlineData("public record struct OrderId { public string Describe() => \"example\"; }")]
    public async Task Quick_fix_does_not_rewrite_declarations_with_unsafe_shapes(string declaration) {
        using AdhocWorkspace workspace = new();
        var document = CreateDocument(workspace, $$"""
            using Wiaoj.Identifiers;
            [Identifier("order")] {{declaration}}
            """);
        var (_, diagnostics) = await GenerateAsync(document);
        Assert.Contains(diagnostics, diagnostic => diagnostic.Id == "WIAOJID002");
        Assert.Empty(await GetActionsAsync(document));
    }

    private static Document CreateDocument(AdhocWorkspace workspace, string source) {
        var project = ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(), "Consumer", "Consumer",
            LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
            parseOptions: new CSharpParseOptions(LanguageVersion.Latest),
            metadataReferences: References);
        return workspace.AddDocument(workspace.AddProject(project).Id, "Ids.cs", SourceText.From(source));
    }

    private static async Task<(Compilation Output, ImmutableArray<Diagnostic> Diagnostics)> GenerateAsync(Document document) {
        Compilation compilation = await document.Project.GetCompilationAsync(TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("Missing C# workspace compilation.");
        CSharpGeneratorDriver.Create([new IdentifierGenerator().AsSourceGenerator()],
                parseOptions: (CSharpParseOptions?)document.Project.ParseOptions)
            .RunGeneratorsAndUpdateCompilation(compilation, out Compilation output, out var diagnostics,
                TestContext.Current.CancellationToken);
        return (output, diagnostics);
    }

    private static async Task<List<(Diagnostic, CodeAction)>> GetActionsAsync(Document document) {
        var (_, diagnostics) = await GenerateAsync(document);
        // Discover the MEF export the host loads instead of calling the provider constructor.
        using var composition = new ContainerConfiguration()
            .WithAssembly(typeof(IdentifierDeclarationCodeFixProvider).Assembly)
            .CreateContainer();
        CodeFixProvider provider = Assert.Single(composition.GetExports<CodeFixProvider>());
        List<(Diagnostic, CodeAction)> actions = [];
        foreach(Diagnostic diagnostic in diagnostics.Where(d => provider.FixableDiagnosticIds.Contains(d.Id))) {
            var context = new CodeFixContext(document, diagnostic, (action, _) => actions.Add((diagnostic, action)),
                TestContext.Current.CancellationToken);
            await provider.RegisterCodeFixesAsync(context);
        }

        return actions;
    }
}
