namespace Wiaoj.Http.Tests.Unit;

public sealed class PackageBoundaryTests {
    [Fact]
    public void Core_assembly_has_no_aspnetcore_reference_or_exported_adapter_types() {
        var assembly = typeof(EntityTag).Assembly;
        Assert.DoesNotContain(assembly.GetReferencedAssemblies(), name =>
            name.Name?.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(assembly.GetExportedTypes(), type =>
            type.Name is "ConditionalGet" or "HeaderDictionaryExtensions" or "QueryCollectionExtensions");
    }
}
