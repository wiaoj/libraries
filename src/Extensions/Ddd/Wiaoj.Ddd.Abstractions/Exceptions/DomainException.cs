namespace Wiaoj.Ddd.Exceptions;
/// <summary>Signals that an operation violated a domain rule.</summary>
public class DomainException(string message) : Exception(message);
/// <summary>Signals an attempt to set a creation timestamp that has already been assigned.</summary>
public sealed class CreatedAtAlreadySetException() : DomainException("CreatedAt can only be set once.");
/// <summary>Signals an attempt to delete an entity already marked as deleted.</summary>
public sealed class EntityAlreadyDeletedException() : DomainException("Entity is already deleted.");
/// <summary>Signals an attempt to restore an entity not marked as deleted.</summary>
public sealed class EntityNotDeletedException() : DomainException("Entity is not deleted.");