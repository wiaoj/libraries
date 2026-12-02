using System.Text.Json;
using Wiaoj.Pagination.OpenApi.Tests.Integration.Fixtures;

namespace Wiaoj.Pagination.OpenApi.Tests.Integration;

public sealed class OffsetParameterTests(DocumentFixture fixture) : IClassFixture<DocumentFixture> {
    [Fact]
    public void AsParametersDocumentsCanonicalNamesAndDescriptions() {
        JsonElement[] parameters = fixture.Parameters("/offset-bound").EnumerateArray().ToArray();
        Assert.Equal(["page", "size"], parameters.Select(p => p.GetProperty("name").GetString()));
        Assert.All(parameters, p => Assert.Equal("query", p.GetProperty("in").GetString()));
        Assert.Contains("1-based", parameters[0].GetProperty("description").GetString());
        Assert.Contains("capped at 100", parameters[1].GetProperty("description").GetString());
        Assert.All(parameters, p => Assert.True(p.GetProperty("required").GetBoolean()));
    }

    [Fact]
    public void CustomDescriptionExampleAndHeaderArePreserved() {
        JsonElement[] parameters = fixture.Parameters("/offset-metadata").EnumerateArray().ToArray();
        JsonElement queryPage = Assert.Single(parameters, p => p.GetProperty("name").GetString() == "page");
        Assert.Equal("query", queryPage.GetProperty("in").GetString());
        Assert.Equal("Authored page description.", queryPage.GetProperty("description").GetString());
        Assert.Equal(7, queryPage.GetProperty("example").GetInt32());
        Assert.Equal("int64", queryPage.GetProperty("schema").GetProperty("format").GetString());
        JsonElement header = Assert.Single(parameters, p => p.GetProperty("in").GetString() == "header");
        Assert.Equal("Page", header.GetProperty("name").GetString());
    }

    [Fact]
    public void RewriteCanBeDisabledWithoutLosingDescriptions() {
        JsonElement[] parameters = fixture.Parameters("/offset-bound", fixture.PreserveCaseDocument).EnumerateArray().ToArray();
        Assert.Equal(["Page", "Size"], parameters.Select(p => p.GetProperty("name").GetString()));
        Assert.All(parameters, p => Assert.False(string.IsNullOrWhiteSpace(p.GetProperty("description").GetString())));
    }

    [Fact]
    public async Task CustomNamesMatchTheRuntimeBinding() {
        JsonElement[] parameters = fixture.Parameters("/offset-custom", fixture.CustomNamesDocument).EnumerateArray().ToArray();
        Assert.Equal(["pg", "perPage"], parameters.Select(p => p.GetProperty("name").GetString()));
        Assert.All(parameters, p => Assert.False(string.IsNullOrWhiteSpace(p.GetProperty("description").GetString())));

        using JsonDocument response = JsonDocument.Parse(await fixture.ReadAsync("/offset-custom?pg=3&perPage=7"));
        JsonElement metadata = response.RootElement.GetProperty("metadata");
        Assert.Equal(3, metadata.GetProperty("page").GetInt32());
        Assert.Equal(7, metadata.GetProperty("size").GetInt32());
    }
    [Fact]
    public async Task Long_binding_default_optional_parameters_and_OpenApi_agree() {
        var parameters = fixture.Parameters("/offset-long").EnumerateArray().ToArray();
        var page = Assert.Single(parameters, p => p.GetProperty("name").GetString() == "page");
        var size = Assert.Single(parameters, p => p.GetProperty("name").GetString() == "size");
        Assert.Equal("int64", page.GetProperty("schema").GetProperty("format").GetString());
        Assert.Equal("int32", size.GetProperty("schema").GetProperty("format").GetString());
        Assert.False(page.TryGetProperty("required", out var required) && required.GetBoolean());
        using var defaults = JsonDocument.Parse(await fixture.ReadAsync("/offset-long"));
        Assert.Equal(1, defaults.RootElement.GetProperty("metadata").GetProperty("page").GetInt64());
        using var large = JsonDocument.Parse(await fixture.ReadAsync("/offset-long?page=9223372036854775807&size=1"));
        Assert.Equal(long.MaxValue, large.RootElement.GetProperty("metadata").GetProperty("page").GetInt64());
        Assert.Equal(1, large.RootElement.GetProperty("metadata").GetProperty("size").GetInt32());
    }

    [Theory]
    [InlineData("/keyset")]
    [InlineData("/compact")]
    public void OffsetOptionsDoNotChangeOtherPaginationStyles(string path) {
        string expected = fixture.Parameters(path).GetRawText();
        Assert.Equal(expected, fixture.Parameters(path, fixture.PreserveCaseDocument).GetRawText());
        Assert.Equal(expected, fixture.Parameters(path, fixture.CustomNamesDocument).GetRawText());
    }

    [Fact]
    public void HeaderByItselfDoesNotSuppressThePagingQueryParameter() {
        JsonElement[] parameters = fixture.Parameters("/offset-header-only").EnumerateArray().ToArray();
        Assert.Contains(parameters, p => p.GetProperty("in").GetString() == "header"
            && p.GetProperty("name").GetString() == "Page");
        Assert.Equal(["page", "size"], parameters.Where(p => p.GetProperty("in").GetString() == "query")
            .Select(p => p.GetProperty("name").GetString()));
    }
}
