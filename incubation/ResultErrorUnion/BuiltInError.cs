using System.Diagnostics.CodeAnalysis;
using Wiaoj.Results;

namespace Wiaoj.Incubation.ResultErrorUnion;

internal union BuiltInError(NotFound, Validation, LegacyError) {
    // The legacy shape is the compatibility boundary, not a new wire schema.
    internal Error ToLegacy() => this switch {
        NotFound missing => Error.NotFoundById(missing.ResourceType, missing.ResourceId),
        Validation invalid => Error.Validation(invalid.Code, invalid.Description),
        LegacyError legacy => legacy.Value,
        null => Error.Uninitialized,
    };
}

internal sealed class NotFound {
    private NotFound(string resourceType, string resourceId) =>
        (ResourceType, ResourceId) = (resourceType, resourceId);

    internal string ResourceType { get; }
    internal string ResourceId { get; }

    internal static bool TryCreate(string? resourceType, string? resourceId,
        [NotNullWhen(true)] out NotFound? value) {
        if(string.IsNullOrWhiteSpace(resourceType) || string.IsNullOrWhiteSpace(resourceId)) {
            value = null;
            return false;
        }
        value = new NotFound(resourceType, resourceId);
        return true;
    }
}

internal sealed record ValidationIssue(string Field, string Rule);

internal sealed class Validation {
    private Validation(string code, string description, ValidationIssue[] issues) =>
        (Code, Description, Issues) = (code, description, Array.AsReadOnly(issues));

    // Legacy validation has one caller-assigned public identity; field rules do not add wire fields.
    internal string Code { get; }
    internal string Description { get; }
    internal IReadOnlyList<ValidationIssue> Issues { get; }

    internal static bool TryCreate(string? code, string? description, ReadOnlySpan<ValidationIssue?> issues,
        [NotNullWhen(true)] out Validation? value) {
        value = null;
        if(string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(description) || issues.IsEmpty)
            return false;

        ValidationIssue[] copy = new ValidationIssue[issues.Length];
        for(int index = 0; index < issues.Length; index++) {
            if(issues[index] is not { } issue ||
                string.IsNullOrWhiteSpace(issue.Field) || string.IsNullOrWhiteSpace(issue.Rule))
                return false;
            copy[index] = issue;
        }
        value = new Validation(code, description, copy);
        return true;
    }
}

internal sealed class LegacyError {
    private LegacyError(Error value) => Value = value;

    internal Error Value { get; }

    // Even hand-authored NotFound/Validation errors belong here if their typed payload
    // is not known. Do not guess from Code, Description or arbitrary metadata.
    internal static bool TryWrap(Error error, [NotNullWhen(true)] out LegacyError? value) {
        if(error.Type == ErrorType.Uninitialized || error == Error.None ||
            string.IsNullOrWhiteSpace(error.Code) || string.IsNullOrWhiteSpace(error.Description)) {
            value = null;
            return false;
        }
        value = new LegacyError(error);
        return true;
    }
}
