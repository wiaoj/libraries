using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using System.Reflection;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Wiaoj.Querying.AspNetCore;
using Wiaoj.Querying.AspNetCore.Binders;

namespace Wiaoj.Querying.OpenApi;

/// <summary>
/// Publishes the filter, sort and search surface a schema-validated endpoint actually accepts.
/// </summary>
/// <remarks>
/// <para>
/// <c>QueryRequest</c> binds through <c>BindAsync</c>, which document generation treats as opaque: an
/// endpoint accepting one documents <b>no</b> query parameters at all. So a generated document says the
/// endpoint takes nothing, while in reality it takes a filter language over a fixed set of fields.
/// </para>
/// <para>
/// The schema knows exactly which fields are filterable, which are sortable, and which operators each one
/// permits — it must, in order to reject anything else. This asks it, and writes the same rules into the
/// document, so what is published and what is enforced come from one source.
/// </para>
/// <para>
/// It also follows the application's configuration rather than the schema's defaults: field names as the
/// schema publishes them (through a naming policy when one is configured), types from the field's CLR type,
/// and the same ignored-parameter rules the validation filter applies — so a parameter the validator would
/// skip is not advertised, and one it accepts is not missing.
/// </para>
/// </remarks>
internal sealed class QueryValidationOperationTransformer(QueryOpenApiOptions options) : IOpenApiOperationTransformer {
    private static readonly MethodInfo DescribeFieldsMethod =
        typeof(QuerySchema<>).GetMethod(nameof(QuerySchema<object>.DescribeFields))!;

    public QueryValidationOperationTransformer() : this(new QueryOpenApiOptions()) { }

    public Task TransformAsync(
        OpenApiOperation operation,
        OpenApiOperationTransformerContext context,
        CancellationToken cancellationToken) {

        QueryValidationEndpointMetadata? metadata = context.Description.ActionDescriptor.EndpointMetadata
            .OfType<QueryValidationEndpointMetadata>()
            .LastOrDefault();

        if(metadata is null) {
            return Task.CompletedTask;
        }

        object? schema = ResolveSchema(context, metadata);
        IReadOnlyList<QueryFieldDescriptor> fields = schema is null ? [] : DescribeFields(schema);

        bool supportsSearch = schema is not null && (bool)schema.GetType().GetProperty(nameof(QuerySchema<object>.SupportsSearch))!.GetValue(schema)!;
        if(fields.Count == 0 && !supportsSearch) {
            // A schema exposing nothing accepts nothing; inventing parameters would be worse than silence.
            return Task.CompletedTask;
        }

        QueryValidationEndpointOptions? endpointOptions = context.Description.ActionDescriptor.EndpointMetadata
            .OfType<QueryValidationEndpointOptions>()
            .LastOrDefault();

        Func<string, bool> isIgnored = BuildIgnoreRule(context, schema!, endpointOptions);

        operation.Parameters ??= [];

        string method = context.Description.HttpMethod ?? string.Empty;
        bool describesBody = (HttpMethods.IsPost(method) || HttpMethods.IsQuery(method)) && endpointOptions?.DescribeBody != false;
        bool describeParameters = !describesBody || options.RequestBodyDescription == QueryRequestBodyDescription.BodyAndQueryParameters;

        // A limit of zero means the caller may send none, so none is advertised.
        if(describeParameters) {
            if(ReadLimit(schema!, nameof(QuerySchema<object>.MaxFilterCount)) > 0) {
                DescribeFilters(operation, fields, isIgnored, endpointOptions);
            }

            if(ReadLimit(schema!, nameof(QuerySchema<object>.MaxSortFieldsCount)) > 0) {
                DescribeSort(operation, fields, isIgnored, endpointOptions);
            }

            if(supportsSearch) {
                DescribeSearch(operation, endpointOptions);
            }
        }

        DescribeValidationFailure(operation);

        IReadOnlyList<string> mediaTypes = QueryPayloadMediaTypes.Resolve(context.ApplicationServices);

        if(describesBody) {
            DescribeRequestBody(operation, schema!, fields, isIgnored, mediaTypes, supportsSearch);
            DescribeBodyFailures(operation, mediaTypes);
        }

        if(EndpointAcceptsQuery(context)) {
            DescribeAcceptQuery(operation, mediaTypes);
        }

        options.ConfigureOperation?.Invoke(operation, fields);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Adds one query parameter per filterable field, named the way callers write it.
    /// </summary>
    private void DescribeFilters(
        OpenApiOperation operation,
        IReadOnlyList<QueryFieldDescriptor> fields,
        Func<string, bool> isIgnored,
        QueryValidationEndpointOptions? endpointOptions) {

        foreach(QueryFieldDescriptor field in fields) {
            if(!field.IsFilterable || isIgnored(field.Name)) {
                continue;
            }

            // Flat form arrays are interoperable; deepObject does not define arrays nested inside an object.
            IEnumerable<OpenApiParameter> parameters = field.AllowsRepeatedFilters ? OperatorFilters(field) : options.FilterStyle switch {
                QueryFilterStyle.DeepObject => [DeepObjectFilter(field)],
                QueryFilterStyle.OperatorParameters => OperatorFilters(field),
                _ => [ProseFilter(field)]
            };

            foreach(OpenApiParameter parameter in parameters) {
                if(HasParameter(operation, parameter.Name!, endpointOptions)) {
                    continue;
                }

                options.ConfigureFilter?.Invoke(field, parameter);
                operation.Parameters!.Add(parameter);
            }
        }
    }

    /// <summary>
    /// Describes each permitted operator as its own parameter: the bare name for equality, <c>field[op]</c> for the rest.
    /// </summary>
    private static IEnumerable<OpenApiParameter> OperatorFilters(QueryFieldDescriptor field) {
        foreach(QueryOperator queryOperator in field.AllowedOperators) {
            string name = queryOperator == QueryOperator.Equal
                ? field.Name
                : $"{field.Name}[{QuerySyntax.GetOperatorToken(queryOperator)}]";

            string condition = queryOperator == QueryOperator.Equal
                ? $"{field.Name} equals the value."
                : $"{field.Name} {QuerySyntax.GetOperatorToken(queryOperator)} the value.";

            IOpenApiSchema scalar = OperatorSchema(queryOperator, field.Type);
            string description = IsEqualityOnly(field) ? field.Description ?? condition
                : field.Description is null ? $"Filter: {condition}" : $"{field.Description} Filter: {condition}";
            if(field.AllowsRepeatedFilters) {
                description += " Repeat the parameter to require all supplied conditions.";
            }

            OpenApiParameter parameter = new() {
                Name = name,
                In = ParameterLocation.Query,
                Required = false,
                Description = description,
                Schema = field.AllowsRepeatedFilters
                    ? new OpenApiSchema { Type = JsonSchemaType.Array, Items = scalar }
                    : scalar
            };
            if(field.AllowsRepeatedFilters) {
                parameter.Style = ParameterStyle.Form;
                parameter.Explode = true;
            }
            yield return parameter;
        }
    }

    private static bool IsEqualityOnly(QueryFieldDescriptor field) =>
        field.AllowedOperators.Count == 1 && field.AllowedOperators[0] == QueryOperator.Equal;

    private static OpenApiParameter ProseFilter(QueryFieldDescriptor field) {
        string operators = field.AllowedOperators.Count == 0
            ? "no operators configured"
            : string.Join(", ", field.AllowedOperators.Select(QuerySyntax.GetOperatorToken));

        string usage =
            $"Write `{field.Name}=value` for equality, or `{field.Name}[op]=value` where op is one of: {operators}.";

        return new OpenApiParameter {
            Name = field.Name,
            In = ParameterLocation.Query,
            Required = false,
            Description = IsEqualityOnly(field) ? field.Description ?? $"{field.Name} equals the value."
                : field.Description is null ? $"Filter on {field.Name}. {usage}" : $"{field.Description} {usage}",
            // The parameter carries the equality shorthand, so it is typed as the field's value.
            Schema = ValueSchema(field.Type)
        };
    }

    /// <summary>
    /// Describes <c>field[op]=value</c> as what OpenAPI calls it: a <c>deepObject</c> whose properties are the
    /// operators the field permits.
    /// </summary>
    private static OpenApiParameter DeepObjectFilter(QueryFieldDescriptor field) {
        Dictionary<string, IOpenApiSchema> operators = new(StringComparer.Ordinal);

        foreach(QueryOperator queryOperator in field.AllowedOperators) {
            operators[QuerySyntax.GetOperatorToken(queryOperator)] = OperatorSchema(queryOperator, field.Type);
        }

        return new OpenApiParameter {
            Name = field.Name,
            In = ParameterLocation.Query,
            Required = false,
            Style = ParameterStyle.DeepObject,
            Explode = true,
            Description = field.Description ?? (IsEqualityOnly(field) ? $"{field.Name} equals the value." : $"Filter on {field.Name}."),
            Schema = new OpenApiSchema {
                Type = JsonSchemaType.Object,
                Properties = operators,
                AdditionalPropertiesAllowed = false
            }
        };
    }

    private static OpenApiSchema OperatorSchema(QueryOperator queryOperator, Type fieldType) {
        return queryOperator switch {
            QueryOperator.In or QueryOperator.NotIn => new OpenApiSchema {
                Type = JsonSchemaType.String,
                Description = "Comma-separated values. A value cannot itself contain a comma."
            },
            QueryOperator.Between or QueryOperator.NotBetween => new OpenApiSchema {
                Type = JsonSchemaType.String,
                Description = $"Inclusive bounds, written lower{QuerySyntax.RangeDelimiter}upper."
            },
            // Presence is the condition and the value is never read, so `false` would still filter. Allowing only
            // `true` keeps a generated client from sending a value that looks like it switches the condition off.
            QueryOperator.IsNull or QueryOperator.IsNotNull => new OpenApiSchema {
                Type = JsonSchemaType.Boolean,
                Enum = [JsonValue.Create(true)],
                Description = "Presence is the condition: send `true`, or leave the parameter out."
            },
            QueryOperator.Contains or QueryOperator.NotContains or
            QueryOperator.StartsWith or QueryOperator.NotStartsWith or
            QueryOperator.EndsWith or QueryOperator.NotEndsWith => new OpenApiSchema { Type = JsonSchemaType.String },
            _ => ValueSchema(fieldType)
        };
    }

    /// <summary>
    /// Types a filter value from the field's CLR type, as the query engine parses it.
    /// </summary>
    private static OpenApiSchema ValueSchema(Type type) {
        Type underlying = Nullable.GetUnderlyingType(type) ?? type;

        if(underlying.IsEnum) {
            // The engine parses enum values by name, case-insensitively.
            return new OpenApiSchema {
                Type = JsonSchemaType.String,
                Enum = [.. Enum.GetNames(underlying).Select(name => (JsonNode)JsonValue.Create(name))]
            };
        }

        return underlying switch {
            _ when underlying == typeof(bool) => new OpenApiSchema { Type = JsonSchemaType.Boolean },
            _ when underlying == typeof(byte) || underlying == typeof(sbyte) || underlying == typeof(short) ||
                   underlying == typeof(ushort) || underlying == typeof(int) =>
                new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int32" },
            _ when underlying == typeof(uint) || underlying == typeof(long) || underlying == typeof(ulong) =>
                new OpenApiSchema { Type = JsonSchemaType.Integer, Format = "int64" },
            _ when underlying == typeof(float) => new OpenApiSchema { Type = JsonSchemaType.Number, Format = "float" },
            _ when underlying == typeof(double) => new OpenApiSchema { Type = JsonSchemaType.Number, Format = "double" },
            _ when underlying == typeof(decimal) => new OpenApiSchema { Type = JsonSchemaType.Number },
            _ when underlying == typeof(DateTime) || underlying == typeof(DateTimeOffset) =>
                new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" },
            _ when underlying == typeof(DateOnly) => new OpenApiSchema { Type = JsonSchemaType.String, Format = "date" },
            _ when underlying == typeof(TimeOnly) => new OpenApiSchema { Type = JsonSchemaType.String, Format = "time" },
            _ when underlying == typeof(Guid) => new OpenApiSchema { Type = JsonSchemaType.String, Format = "uuid" },
            // Strings, strongly-typed identifiers and anything else parsed from text.
            _ => new OpenApiSchema { Type = JsonSchemaType.String }
        };
    }

    private static void DescribeSort(
        OpenApiOperation operation,
        IReadOnlyList<QueryFieldDescriptor> fields,
        Func<string, bool> isIgnored,
        QueryValidationEndpointOptions? endpointOptions) {

        string[] sortable = [.. fields.Where(f => f.IsSortable && !isIgnored(f.Name)).Select(f => f.Name)];

        if(sortable.Length == 0 || HasParameter(operation, QuerySyntax.Parameters.Sort, endpointOptions)) {
            return;
        }

        operation.Parameters!.Add(new OpenApiParameter {
            Name = QuerySyntax.Parameters.Sort,
            In = ParameterLocation.Query,
            Required = false,
            Description = "Comma-separated sort directives; prefix a field with '-' to sort descending. " +
                          $"Sortable fields: {string.Join(", ", sortable)}.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
    }

    private static void DescribeSearch(OpenApiOperation operation, QueryValidationEndpointOptions? endpointOptions) {
        if(HasParameter(operation, QuerySyntax.Parameters.Q, endpointOptions)) {
            return;
        }

        operation.Parameters!.Add(new OpenApiParameter {
            Name = QuerySyntax.Parameters.Q,
            In = ParameterLocation.Query,
            Required = false,
            Description = "Free-text search across the fields the schema marks searchable.",
            Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
    }

    /// <summary>
    /// Records that a query violating the schema is rejected, rather than silently ignored.
    /// </summary>
    private static void DescribeValidationFailure(OpenApiOperation operation) {
        operation.Responses ??= [];

        operation.Responses.TryAdd("400", new OpenApiResponse {
            Description = "The query violates the endpoint's schema — an unknown field, a disallowed operator, "
                        + "or a limit exceeded. The body is a ProblemDetails carrying the validation errors."
        });
    }

    /// <summary>
    /// Describes the query body the binder reads on <c>POST</c> and <c>QUERY</c>, using the registered parser media types.
    /// </summary>
    private static void DescribeRequestBody(
        OpenApiOperation operation,
        object schema,
        IReadOnlyList<QueryFieldDescriptor> fields,
        Func<string, bool> isIgnored,
        IReadOnlyList<string> mediaTypes,
        bool supportsSearch) {

        operation.RequestBody ??= new OpenApiRequestBody {
            // The query string still works when the body is empty, so the body is never required.
            Required = false,
            Description = "The query, as an alternative to the query string. An empty body falls back to the query string.",
            Content = new Dictionary<string, IOpenApiMediaType>(StringComparer.OrdinalIgnoreCase)
        };

        if(operation.RequestBody is not OpenApiRequestBody body) {
            return;
        }

        body.Content ??= new Dictionary<string, IOpenApiMediaType>(StringComparer.OrdinalIgnoreCase);

        foreach(string mediaType in mediaTypes) {
            if(body.Content.ContainsKey(mediaType)) {
                continue;
            }

            body.Content[mediaType] = new OpenApiMediaType {
                Schema = mediaType switch {
                    _ when mediaType.Equals("application/json", StringComparison.OrdinalIgnoreCase) => JsonBodySchema(schema, fields, isIgnored, supportsSearch),
                    _ when mediaType.Equals("text/plain", StringComparison.OrdinalIgnoreCase)
                        || mediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase) => new OpenApiSchema {
                            Type = JsonSchemaType.String,
                            Description = supportsSearch
                                ? "The query in the query-string syntax: `name[op]=value&sort=-field&q=text`."
                                : "The query in the query-string syntax: `name[op]=value&sort=-field`."
                        },
                    _ => new OpenApiSchema {
                        Type = JsonSchemaType.String,
                        Description = $"A query payload read by the parser registered for {mediaType}."
                    }
                }
            };
        }
    }

    /// <summary>
    /// The JSON payload <c>JsonQueryParser</c> reads: <c>q</c>, <c>sort</c>, and <c>filters</c> as a list of
    /// <c>{ field, op, value }</c> — one alternative per filterable field, so a generated client cannot pair a field with
    /// an operator it refuses. Limits, names and ignored fields follow the query-parameter description.
    /// </summary>
    private static OpenApiSchema JsonBodySchema(object schema, IReadOnlyList<QueryFieldDescriptor> fields, Func<string, bool> isIgnored, bool supportsSearch) {
        Dictionary<string, IOpenApiSchema> properties = new(StringComparer.Ordinal);
        if(supportsSearch) {
            properties[QuerySyntax.Parameters.Q] = new OpenApiSchema {
                Type = JsonSchemaType.String,
                MaxLength = ReadLimit(schema, nameof(QuerySchema<object>.MaxSearchTermLength)),
                Description = "Free-text search across the fields the schema marks searchable."
            };
        }

        string[] sortable = [.. fields.Where(f => f.IsSortable && !isIgnored(f.Name)).Select(f => f.Name)];
        if(sortable.Length > 0 && ReadLimit(schema, nameof(QuerySchema<object>.MaxSortFieldsCount)) > 0) {
            properties[QuerySyntax.Parameters.Sort] = new OpenApiSchema {
                Type = JsonSchemaType.String,
                Description = "Comma-separated sort directives; prefix a field with '-' to sort descending. " +
                              $"Sortable fields: {string.Join(", ", sortable)}."
            };
        }

        QueryFieldDescriptor[] filterable = [.. fields.Where(f => f.IsFilterable && f.AllowedOperators.Count > 0 && !isIgnored(f.Name))];
        int maxFilters = ReadLimit(schema, nameof(QuerySchema<object>.MaxFilterCount));

        if(filterable.Length > 0 && maxFilters > 0) {
            properties["filters"] = new OpenApiSchema {
                Type = JsonSchemaType.Array,
                MaxItems = maxFilters,
                Items = new OpenApiSchema { OneOf = [.. filterable.Select(JsonFilterSchema)] },
                Description = "Filter conditions, all of which must hold."
            };
        }

        return new OpenApiSchema { Type = JsonSchemaType.Object, Properties = properties };
    }

    private static IOpenApiSchema JsonFilterSchema(QueryFieldDescriptor field) {
        Dictionary<string, IOpenApiSchema> properties = new(StringComparer.Ordinal) {
            ["field"] = new OpenApiSchema { Type = JsonSchemaType.String, Enum = [JsonValue.Create(field.Name)] },
            ["op"] = new OpenApiSchema {
                Type = JsonSchemaType.String,
                Enum = [.. field.AllowedOperators.Select(op => (JsonNode)JsonValue.Create(QuerySyntax.GetOperatorToken(op)))],
                Description = "The operator; omitted means equality."
            }
        };

        // The value is typed as the query parameter types each operator; operators whose value is ignored add nothing.
        OpenApiSchema[] valueSchemas = [.. field.AllowedOperators
            .Where(op => op is not (QueryOperator.IsNull or QueryOperator.IsNotNull))
            .Select(op => OperatorSchema(op, field.Type))
            .DistinctBy(s => (s.Type, s.Format, s.Description))];

        if(valueSchemas.Length == 1) {
            properties["value"] = valueSchemas[0];
        }
        else if(valueSchemas.Length > 1) {
            properties["value"] = new OpenApiSchema { AnyOf = [.. valueSchemas] };
        }

        HashSet<string> required = ["field"];
        if(!field.AllowedOperators.Contains(QueryOperator.Equal)) {
            // Without op the condition is equality, which this field refuses.
            required.Add("op");
        }

        return new OpenApiSchema {
            Type = JsonSchemaType.Object,
            Description = field.Description,
            Properties = properties,
            Required = required
        };
    }

    /// <summary>Records the statuses the binder returns for a body it cannot accept.</summary>
    private static void DescribeBodyFailures(OpenApiOperation operation, IReadOnlyList<string> mediaTypes) {
        operation.Responses ??= [];

        operation.Responses.TryAdd("413", new OpenApiResponse {
            Description = "The query body exceeds the maximum payload size for its media type."
        });

        operation.Responses.TryAdd("415", new OpenApiResponse {
            Description = $"The body's media type is not a query format. Accepted: {string.Join(", ", mediaTypes)}.",
            Headers = new Dictionary<string, IOpenApiHeader> {
                ["Accept"] = new OpenApiHeader {
                    Description = "The media types a query body may use.",
                    Schema = new OpenApiSchema { Type = JsonSchemaType.String }
                }
            }
        });
    }

    /// <summary>
    /// Documents <c>Accept-Query</c> (RFC 10008 §3) on the responses of an endpoint that accepts QUERY,
    /// including its GET or POST operations when those methods share the endpoint.
    /// </summary>
    private static void DescribeAcceptQuery(OpenApiOperation operation, IReadOnlyList<string> mediaTypes) {
        if(operation.Responses is null) {
            return;
        }

        foreach(IOpenApiResponse response in operation.Responses.Values) {
            if(response is not OpenApiResponse concrete) {
                continue;
            }

            concrete.Headers ??= new Dictionary<string, IOpenApiHeader>();
            concrete.Headers.TryAdd(QueryPayloadMediaTypes.AcceptQueryHeaderName, new OpenApiHeader {
                Description = "This resource also accepts the HTTP QUERY method (RFC 10008), with a query body in these media types: " +
                              $"{string.Join(", ", mediaTypes)}.",
                Schema = new OpenApiSchema { Type = JsonSchemaType.String }
            });
        }
    }

    private static bool EndpointAcceptsQuery(OpenApiOperationTransformerContext context) {
        return context.Description.ActionDescriptor.EndpointMetadata
            .OfType<Microsoft.AspNetCore.Routing.IHttpMethodMetadata>()
            .Any(m => m.HttpMethods.Contains(HttpMethods.Query, StringComparer.OrdinalIgnoreCase));
    }

    private static bool HasParameter(OpenApiOperation operation, string name, QueryValidationEndpointOptions? endpointOptions) {
        return endpointOptions?.SelfDocumentedQueryParameters.Contains(name) == true ||
            operation.Parameters?.Any(p => p.In == ParameterLocation.Query &&
                string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) == true;
    }

    /// <summary>
    /// The ignore decision the validation filter makes, for the same inputs: the endpoint's own ignored names,
    /// and the schema's rules over the global ones unless either opts out of global parameters.
    /// </summary>
    private static Func<string, bool> BuildIgnoreRule(
        OpenApiOperationTransformerContext context,
        object schema,
        QueryValidationEndpointOptions? endpointOptions) {

        QueryOptions? global = context.ApplicationServices?.GetService<IOptions<QueryOptions>>()?.Value;
        bool ignoresGlobal = endpointOptions?.IgnoresGlobalParameters == true ||
                             (schema as IQuerySchemaParameters)?.IgnoresGlobalParameters == true;
        QueryOptions? effectiveGlobal = ignoresGlobal ? null : global;

        MethodInfo isIgnored = schema.GetType().GetMethod(
            nameof(QuerySchema<object>.IsParameterIgnored),
            [typeof(string), typeof(QueryOptions)])!;

        return name =>
            endpointOptions?.IgnoredParameters.Contains(name) == true ||
            (bool)isIgnored.Invoke(schema, [name, effectiveGlobal])!;
    }

    /// <summary>
    /// The schema the endpoint selected, or the entity's only schema — the same one its validation filter applies.
    /// </summary>
    private static object? ResolveSchema(OpenApiOperationTransformerContext context, QueryValidationEndpointMetadata metadata) {
        return metadata.SchemaType is { } schemaType
            ? context.ApplicationServices?.GetService(schemaType)
            : context.ApplicationServices?.GetService(typeof(QuerySchema<>).MakeGenericType(metadata.EntityType));
    }

    /// <summary>
    /// Asks the schema to describe itself. The entity type is only known at run time, so the call is made
    /// reflectively — over a method the schema exposes publicly, not around its encapsulation.
    /// </summary>
    private static IReadOnlyList<QueryFieldDescriptor> DescribeFields(object schema) {
        MethodInfo describe = schema.GetType().GetMethod(DescribeFieldsMethod.Name)!;
        return (IReadOnlyList<QueryFieldDescriptor>)describe.Invoke(schema, null)!;
    }

    /// <summary>Reads one of the schema's public limits, reflectively for the same reason as <see cref="DescribeFields"/>.</summary>
    private static int ReadLimit(object schema, string propertyName) {
        return (int)schema.GetType().GetProperty(propertyName)!.GetValue(schema)!;
    }
}
