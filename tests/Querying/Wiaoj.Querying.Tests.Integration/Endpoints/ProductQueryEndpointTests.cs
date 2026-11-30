using Microsoft.AspNetCore.Mvc;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using Wiaoj.Querying.Tests.Integration.Builders;
using Wiaoj.Querying.Tests.Integration.Fixtures;

namespace Wiaoj.Querying.Tests.Integration.Endpoints;

/// <summary>
/// End-to-end integration test suite verifying querying, filtering, sorting, searching,
/// security limits, and problem details generation over HTTP endpoints.
/// </summary>
[Trait("Category", "Integration")]
[Trait("Feature", "EndToEndQuerying")]
public class ProductQueryEndpointTests(TestApplicationFixture fixture) : IClassFixture<TestApplicationFixture> {
    protected readonly HttpClient Client = fixture.Client;

    public sealed class EqualityAndComparisonFiltering(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Filter_Products_By_Single_Equality_Condition() {
            // Arrange
            string url = QueryBuilder.Create()
                .Where("category", QueryOperator.Equal, "Electronics")
                .BuildUrl("/api/v1/products");

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(4, items.Count); // Laptop (2500), Keyboard (150), Mouse (80), Monitor (450)
            Assert.All(items, item => Assert.Equal("Electronics", item.Category));
        }

        [Fact]
        public async Task Should_Filter_Products_By_Comparison_Operator() {
            // Arrange: price >= 300
            string url = QueryBuilder.Create()
                .Where("price", QueryOperator.GreaterThanOrEqual, 300)
                .BuildUrl("/api/v1/products");

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(4, items.Count); // Laptop (2500), Monitor (450), Desk (600), Chair (300)
            Assert.All(items, item => Assert.True(item.Price >= 300));
        }

        [Fact]
        public async Task Should_Filter_Products_By_Multiple_Combined_Conditions() {
            // Arrange: Electronics + Active + price >= 150
            string url = QueryBuilder.Create()
                .Where("category", QueryOperator.Equal, "Electronics")
                .Where("status", QueryOperator.Equal, "Active")
                .Where("price", QueryOperator.GreaterThanOrEqual, 150)
                .BuildUrl("/api/v1/products");

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(2, items.Count); // Gaming Laptop X (2500) and Mechanical Keyboard (150)
            Assert.All(items, item => {
                Assert.Equal("Electronics", item.Category);
                Assert.Equal("Active", item.Status);
                Assert.True(item.Price >= 150);
            });
        }
    }

    public sealed class CollectionAndRangeFiltering(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Filter_Products_By_In_Collection_Operator() {
            // Arrange: status IN (Inactive, Pending)
            string url = "/api/v1/products?status[in]=Inactive,Pending";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(3, items.Count); // Mouse (Inactive), Stool (Pending), Monitor (Pending)
            Assert.All(items, item => Assert.Contains(item.Status, new[] { "Inactive", "Pending" }));
        }

        [Fact]
        public async Task Should_Filter_Products_By_Between_Range_Operator() {
            // Arrange: price BETWEEN 120 and 450
            string url = "/api/v1/products?price[between]=120..450";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(4, items.Count); // Keyboard (150), Chair (300), Stool (120), Monitor (450)
            Assert.All(items, item => Assert.True(item.Price is >= 120m and <= 450m));
        }

        [Fact]
        public async Task Should_Filter_Products_By_DateTime_Comparison() {
            // Arrange: createdAt >= 2026-02-01
            string url = "/api/v1/products?createdAt[gte]=2026-02-01T00:00:00Z";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(4, items.Count); // Chair (Feb 1), Desk (Feb 15), Stool (Mar 1), Monitor (Mar 10)
            Assert.All(items, item => Assert.True(item.CreatedAt >= new DateTime(2026, 2, 1, 0, 0, 0, DateTimeKind.Utc)));
        }
    }

    public sealed class NullAndPresenceFiltering(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Filter_Non_Deleted_Products_With_IsNull() {
            // Arrange: deletedAt[isNull]
            string url = "/api/v1/products?deletedAt[isNull]";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(5, items.Count); // 2 products are deleted, 5 are active
            Assert.All(items, item => Assert.Null(item.DeletedAt));
        }

        [Fact]
        public async Task Should_Filter_Deleted_Products_With_IsNotNull() {
            // Arrange: deletedAt[isNotNull]
            string url = "/api/v1/products?deletedAt[isNotNull]";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(2, items.Count); // Mouse and Desk
            Assert.All(items, item => Assert.NotNull(item.DeletedAt));
        }
    }

    public sealed class FreeTextSearch(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Theory]
        [InlineData("Desk", 1, "Standing Desk")]
        [InlineData("Gaming", 2, null)] // Laptop & Monitor
        [InlineData("furniture", 3, null)] // Search across category
        public async Task Should_Search_Products_Across_Multiple_Columns(
            string searchTerm,
            int expectedCount,
            string? expectedSingleName) {
            // Arrange
            string url = QueryBuilder.Create()
                .Search(searchTerm)
                .BuildUrl("/api/v1/products");

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(expectedCount, items.Count);

            if(expectedSingleName != null) {
                Assert.Equal(expectedSingleName, items[0].Name);
            }
        }
    }

    public sealed class SortingAndOrdering(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Sort_Products_Ascending_And_Descending() {
            // Arrange: Sort by price descending
            string url = "/api/v1/products?sort=-price";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(2500m, items.First().Price);
            Assert.Equal(80m, items.Last().Price);
        }

        [Fact]
        public async Task Should_Support_Multi_Field_Sorting() {
            // Arrange: Sort by createdAt ascending, then price descending
            string url = "/api/v1/products?sort=createdAt,-price";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(1, items[0].Id); // Oldest created item
        }
    }

    public sealed class CombinedScenarios(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Execute_Search_Filter_And_Sort_Simultaneously() {
            // Arrange: Search "Gaming", Category=Electronics, Price >= 200, Sort=-price, deletedAt[isNull]
            string url = "/api/v1/products?q=Gaming&category=Electronics&price[gte]=200&deletedAt[isNull]&sort=-price";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(2, items.Count); // Gaming Laptop X (2500) and 4K Gaming Monitor (450)
            Assert.Equal(2500m, items[0].Price);
            Assert.Equal(450m, items[1].Price);
        }
    }

    public sealed class ValidationAndProblemDetails(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Return_Http_400_ValidationProblem_When_Field_Is_Not_Filterable() {
            // Arrange: "InternalSecret" is not in schema
            string url = "/api/v1/products?InternalSecret[eq]=123";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert: Must return HTTP 400 Bad Request
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("InternalSecret"));
        }

        [Fact]
        public async Task Should_Return_Http_400_When_Sort_Field_Is_Not_Allowed() {
            // Arrange: "Category" is not registered for sorting in schema
            string url = "/api/v1/products?sort=Category";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("Category"));
        }

        [Fact]
        public async Task Should_Return_Http_400_When_Filter_Limit_Is_Exceeded() {
            // Arrange: MaxFilters limit is 5; sending 6 filters
            string url = "/api/v1/products?id=1&price=100&category=Electronics&status=Active&name=Laptop&createdAt=2026-01-01";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("$")); // Global limit error key
        }

        [Fact]
        public async Task Should_Return_Http_400_When_Numeric_Value_Is_Malformed() {
            // Arrange: Price value is not a valid number
            string url = "/api/v1/products?price[gte]=not_a_valid_number";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("price"));
        }
    }

    /// <summary>
    /// Tests for MaxFilterValueLength / MaxSearchTermLength, both left at their schema defaults
    /// (512 and 256 respectively) by <see cref="TestApplicationFixture"/>'s 3-argument ConfigureLimits call.
    /// </summary>
    public sealed class ValueLengthLimits(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Return_Http_400_When_Filter_Value_Exceeds_MaxFilterValueLength() {
            // Arrange: 513 characters, one over the default 512-character limit
            string oversizedValue = new('x', 513);
            string url = QueryBuilder.Create()
                .Where("category", QueryOperator.Equal, oversizedValue)
                .BuildUrl("/api/v1/products");

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("category"));
        }

        [Fact]
        public async Task Should_Accept_Filter_Value_At_Exactly_MaxFilterValueLength() {
            // Arrange: exactly 512 characters — the boundary itself must still be accepted
            string boundaryValue = new('x', 512);
            string url = QueryBuilder.Create()
                .Where("category", QueryOperator.Equal, boundaryValue)
                .BuildUrl("/api/v1/products");

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert: no matching product, but the request itself is valid — not a 400
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        [Fact]
        public async Task Should_Return_Http_400_When_Search_Term_Exceeds_MaxSearchTermLength() {
            // Arrange: 257 characters, one over the default 256-character limit
            string oversizedTerm = new('x', 257);
            string url = QueryBuilder.Create()
                .Search(oversizedTerm)
                .BuildUrl("/api/v1/products");

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("q"));
        }
    }

    public sealed class HttpQueryPayloadEndpoints(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Filter_Products_Using_Http_Query_Method_With_Json_Body() {
            // Arrange: HTTP QUERY + application/json body (Price >= 300 AND Category == Electronics)
            const string jsonPayload = """
            {
              "sort": "-price",
              "filters": [
                { "field": "category", "op": "eq", "value": "Electronics" },
                { "field": "price", "op": "gte", "value": 300 }
              ]
            }
            """;

            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            // Act
            HttpResponseMessage response = await this.Client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(2, items.Count); // Gaming Laptop X (2500) and 4K Gaming Monitor (450)
            Assert.Equal(2500m, items[0].Price);
            Assert.Equal(450m, items[1].Price);
            Assert.All(items, x => Assert.Equal("Electronics", x.Category));
        }

        [Fact]
        public async Task Should_Filter_Products_Using_Http_Query_Method_With_PlainText_Bracket_Body() {
            // Arrange: HTTP QUERY + text/plain body
            const string textPayload = "category=Furniture&price[gte]=300&sort=-price";

            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent(textPayload, Encoding.UTF8, "text/plain")
            };

            // Act
            HttpResponseMessage response = await this.Client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(2, items.Count); // Standing Desk (600) and Office Chair (300)
            Assert.Equal(600m, items[0].Price);
            Assert.Equal(300m, items[1].Price);
        }

        [Fact]
        public async Task Should_Return_415_And_AcceptQuery_Header_When_Sending_Unsupported_ContentType() {
            // Arrange: HTTP QUERY with application/xml body
            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent("<query></query>", Encoding.UTF8, "application/xml")
            };

            // Act
            HttpResponseMessage response = await this.Client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
            Assert.True(response.Headers.Contains("Accept-Query"));
        }

        [Fact]
        public async Task Should_Return_400_BadRequest_When_Json_Payload_Has_Syntax_Errors() {
            // Arrange: Malformed JSON syntax (unclosed brace)
            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent("{\"q\": \"laptop\"", Encoding.UTF8, "application/json")
            };

            // Act
            HttpResponseMessage response = await this.Client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        [Fact]
        public async Task Should_Filter_Products_Using_Http_Post_Method_With_Json_Body() {
            // Arrange: POST is mapped alongside GET and QUERY; the same binder pipeline should apply
            const string jsonPayload = """
            {
              "sort": "-price",
              "filters": [
                { "field": "category", "op": "eq", "value": "Electronics" },
                { "field": "price", "op": "gte", "value": 300 }
              ]
            }
            """;

            using HttpRequestMessage request = new(HttpMethod.Post, "/api/v1/products") {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            // Act
            HttpResponseMessage response = await this.Client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert: same result as the equivalent QUERY test — Gaming Laptop X and 4K Gaming Monitor
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);

            Assert.NotNull(items);
            Assert.Equal(2, items.Count);
            Assert.Equal(2500m, items[0].Price);
            Assert.Equal(450m, items[1].Price);
            Assert.All(items, x => Assert.Equal("Electronics", x.Category));
        }

        [Fact]
        public async Task Should_Return_Http_400_When_Json_Body_Field_Is_Not_Filterable() {
            // Arrange: same "field not in schema" scenario as the query-string ValidationAndProblemDetails
            // tests, but exercised through the JSON request-body path instead — proving validation applies
            // to both binding routes, not just the query-string one.
            const string jsonPayload = """{"filters":[{"field":"InternalSecret","op":"eq","value":"123"}]}""";

            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            // Act
            HttpResponseMessage response = await this.Client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);

            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("InternalSecret"));
        }

        [Theory]
        [InlineData("colour", "Blue", """{"colour":"Blue"}""")]
        [InlineData("price", "not-a-price", """{"price":"not-a-price"}""")]
        public async Task Should_Validate_Json_Shorthand_And_Query_String_Identically(
            string field, string value, string json) {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            using HttpResponseMessage getResponse = await this.Client.GetAsync(
                $"/api/v1/products?{field}={value}", cancellationToken);
            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            using HttpResponseMessage queryResponse = await this.Client.SendAsync(request, cancellationToken);

            Assert.Equal(HttpStatusCode.BadRequest, getResponse.StatusCode);
            Assert.Equal(getResponse.StatusCode, queryResponse.StatusCode);
            Assert.Equal(getResponse.Content.Headers.ContentType, queryResponse.Content.Headers.ContentType);
            ValidationProblemDetails? getProblem =
                await getResponse.Content.ReadFromJsonAsync<ValidationProblemDetails>(cancellationToken);
            ValidationProblemDetails? queryProblem =
                await queryResponse.Content.ReadFromJsonAsync<ValidationProblemDetails>(cancellationToken);
            Assert.NotNull(getProblem);
            Assert.NotNull(queryProblem);
            Assert.Equal(getProblem.Status, queryProblem.Status);
            Assert.Equal(getProblem.Title, queryProblem.Title);
            Assert.Equal(getProblem.Errors.Keys, queryProblem.Errors.Keys);
            Assert.Equal(getProblem.Errors[field], queryProblem.Errors[field]);
        }

        [Fact]
        public async Task Should_Filter_Products_Using_Json_Shorthand_Alongside_Explicit_Filters() {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            const string json = """
            {"category":"Electronics","sort":"-price","filters":[{"field":"price","op":"gte","value":300}]}
            """;
            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            using HttpResponseMessage response = await this.Client.SendAsync(request, cancellationToken);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(cancellationToken);
            Assert.NotNull(items);
            Assert.Equal([2500m, 450m], items.Select(item => item.Price));
            Assert.All(items, item => Assert.Equal("Electronics", item.Category));
        }

        [Fact]
        public async Task Should_Gracefully_Reject_Json_Body_Exceeding_The_Parser_Size_Limit() {
            // Arrange: 70,000 chars comfortably exceeds JsonQueryParser's internal 64 KB UTF-8 ceiling
            string oversizedValue = new('x', 70_000);
            string jsonPayload = $$"""{"filters":[{"field":"category","op":"eq","value":"{{oversizedValue}}"}]}""";

            using HttpRequestMessage request = new(new HttpMethod("QUERY"), "/api/v1/products") {
                Content = new StringContent(jsonPayload, Encoding.UTF8, "application/json")
            };

            // Act
            HttpResponseMessage response = await this.Client.SendAsync(request, TestContext.Current.CancellationToken);

            // Assert: a clean client error, not a crash or a timeout — now caught early by the binder's
            // own MaxPayloadBytes check (65,536 bytes) rather than late by JsonQueryParser's internal one
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
        }
    }

    public sealed class EndpointParameterOverrides(TestApplicationFixture fixture) : ProductQueryEndpointTests(fixture) {
        [Fact]
        public async Task Should_Ignore_Endpoint_Specified_Parameters_And_Pass_Validation() {
            // Arrange: "format" and "delimiter" are ignored on /api/v1/products/export
            string url = "/api/v1/products/export?category=Electronics&format=csv&delimiter=pipe";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert: Endpoint-ignored parameters are stripped and pass validation with 200 OK
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);
            Assert.NotNull(items);
            Assert.Equal(4, items.Count);
            Assert.All(items, item => Assert.Equal("Electronics", item.Category));
        }

        [Fact]
        public async Task Should_Fail_Validation_On_Default_Endpoint_When_Parameter_Not_Ignored() {
            // Arrange: /api/v1/products does NOT ignore "format", so "format" causes FieldNotFilterable
            string url = "/api/v1/products?category=Electronics&format=csv";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert: ValidationProblemDetails with 400 Bad Request
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            ValidationProblemDetails? problem = await response.Content.ReadFromJsonAsync<ValidationProblemDetails>(TestContext.Current.CancellationToken);
            Assert.NotNull(problem);
            Assert.True(problem.Errors.ContainsKey("format"));
        }

        [Fact]
        public async Task Should_Inherit_RouteGroup_Ignored_Parameters_Over_Http() {
            // Arrange: Route group /api/v1/grouped-products ignores "format"
            string url = "/api/v1/grouped-products?category=Electronics&format=json";

            // Act
            HttpResponseMessage response = await this.Client.GetAsync(url, TestContext.Current.CancellationToken);

            // Assert: Route group convention ignores "format", returns 200 OK
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            List<Product>? items = await response.Content.ReadFromJsonAsync<List<Product>>(TestContext.Current.CancellationToken);
            Assert.NotNull(items);
            Assert.Equal(4, items.Count);
            Assert.All(items, item => Assert.Equal("Electronics", item.Category));
        }
    }
}