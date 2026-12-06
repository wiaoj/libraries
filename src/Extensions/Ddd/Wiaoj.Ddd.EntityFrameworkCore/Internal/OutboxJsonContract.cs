using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Wiaoj.Ddd.DomainEvents;

namespace Wiaoj.Ddd.EntityFrameworkCore.Internal;

internal static class OutboxJsonContract {
    internal static JsonSerializerOptions Configure(JsonSerializerOptions options) {
        // Leave configured read-only property omission (including the writer's contract) alone.
        if(options.IgnoreReadOnlyProperties) {
            return options;
        }

        IJsonTypeInfoResolver? resolver = options.TypeInfoResolver;
        if(resolver is null) {
            // Same default resolver as the normal STJ path. Never replace a supplied
            // source-generated resolver or opt back into reflection when disabled.
            if(!JsonSerializer.IsReflectionEnabledByDefault) {
                return options;
            }

            resolver = new DefaultJsonTypeInfoResolver();
        }

        return new JsonSerializerOptions(options) {
            TypeInfoResolver = resolver.WithAddedModifier(RestoreDomainEventMetadata)
        };
    }

    private static void RestoreDomainEventMetadata(JsonTypeInfo contract) {
        // Custom converters own their materialization. In an object contract, keep each
        // constructor-bound property intact, while covering metadata not bound to it.
        if(contract.IsReadOnly || contract.Kind != JsonTypeInfoKind.Object ||
            !typeof(DomainEvent).IsAssignableFrom(contract.Type)) {
            return;
        }

        foreach(JsonPropertyInfo property in contract.Properties) {
            if(property.Get is null || property.Set is not null || property.AssociatedParameter is not null ||
                property.AttributeProvider is not PropertyInfo { DeclaringType: var owner, Name: var member } ||
                owner != typeof(DomainEvent)) {
                continue;
            }

            // Use the actual CLR member, not its possibly renamed JSON property. Only
            // assign values present in the existing payload; never use a delivery row ID.
            if(member == nameof(DomainEvent.Id) && property.PropertyType == typeof(Guid)) {
                property.Set = static (target, value) => {
                    if(target is DomainEvent evt && value is Guid id) {
                        evt.RestoreId(id);
                    }
                };
            } else if(member == nameof(DomainEvent.OccurredAt) && property.PropertyType == typeof(DateTimeOffset)) {
                property.Set = static (target, value) => {
                    if(target is DomainEvent evt && value is DateTimeOffset when) {
                        evt.RestoreOccurredAt(when);
                    }
                };
            }
        }
    }
}
