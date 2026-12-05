namespace Wiaoj.Ddd.ValueObjects;

/// <summary>Marks a type as a domain identifier.</summary>
public interface IId;
/// <summary>Represents a domain identifier backed by a value that can recreate it.</summary>
public interface IId<out TSelf, TValue> : IId, IValueObject<TSelf> {
    /// <summary>Gets the underlying identifier value.</summary>
    TValue Value { get; }
    /// <summary>Creates the identifier corresponding to an underlying value.</summary>
    static abstract TSelf From(TValue value);
}

/// <summary>Represents a domain identifier backed by a string.</summary>
public interface IId<TSelf> : IId<TSelf, string>;

/// <summary>Marks a type as a domain value object.</summary>
public interface IValueObject;

/// <summary>Represents a value object that can construct a new value of its concrete type.</summary>
public interface IValueObject<out TSelf> : IValueObject {
    /// <summary>Creates a value according to the concrete type's construction rules.</summary>
    static abstract TSelf New();
}
