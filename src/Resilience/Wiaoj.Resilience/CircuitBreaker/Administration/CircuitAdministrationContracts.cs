namespace Wiaoj.Resilience;

/// <summary>The recorded outcome of one circuit administration command or fenced operation outcome.</summary>
public enum CircuitAdministrationOutcome {
    /// <summary>The command changed the scope and its version advanced.</summary>
    Applied,

    /// <summary>The command identity was already recorded; its original outcome is returned without a second mutation.</summary>
    Duplicate,

    /// <summary>The observed version no longer matched the command's expected version; nothing changed.</summary>
    StaleVersion,

    /// <summary>An operation outcome was discarded because the scope changed after admission.</summary>
    Fenced
}

/// <summary>The kind of event recorded in the administration audit.</summary>
public enum CircuitAdministrationAction {
    /// <summary>A manual hold was requested.</summary>
    Isolate,

    /// <summary>A manual hold was released.</summary>
    Reset,

    /// <summary>A late operation outcome was discarded by the version fence.</summary>
    FencedOutcome
}

/// <summary>
/// One versioned administration intent against an explicit scope.
/// </summary>
/// <param name="Scope">The policy or target scope this command applies to.</param>
/// <param name="ExpectedVersion">The version the caller observed before issuing the command.</param>
/// <param name="CommandId">A stable identity for this intent; a retry with the same id returns the recorded outcome.</param>
public readonly record struct CircuitAdministrationCommand(string Scope, long ExpectedVersion, string CommandId);

/// <summary>The current administration state of one scope.</summary>
/// <param name="Scope">The policy or target scope.</param>
/// <param name="Version">The decision version; it never rewinds when a hold is released.</param>
/// <param name="IsIsolated">Whether a manual hold currently denies new admission.</param>
public readonly record struct CircuitAdministrationSnapshot(string Scope, long Version, bool IsIsolated);

/// <summary>The outcome of one isolate or reset command.</summary>
/// <param name="Outcome">Whether the command applied, was a duplicate, or was stale.</param>
/// <param name="Scope">The policy or target scope.</param>
/// <param name="CommandId">The command identity.</param>
/// <param name="Version">The version recorded for this outcome.</param>
/// <param name="IsIsolated">The hold state recorded for this outcome.</param>
public readonly record struct CircuitAdministrationResult(
    CircuitAdministrationOutcome Outcome,
    string Scope,
    string CommandId,
    long Version,
    bool IsIsolated);

/// <summary>One bounded audit record. It carries no secrets or request contents.</summary>
/// <param name="Action">The kind of event.</param>
/// <param name="Scope">The policy or target scope.</param>
/// <param name="CommandId">The command identity, or empty for a fenced outcome.</param>
/// <param name="ExpectedVersion">The version the command expected or the admission observed.</param>
/// <param name="PreviousVersion">The version before the event.</param>
/// <param name="Version">The version after the event.</param>
/// <param name="IsIsolated">The hold state after the event.</param>
/// <param name="Outcome">The recorded outcome.</param>
/// <param name="Timestamp">The host clock time the record was written.</param>
public readonly record struct CircuitAdministrationAuditEntry(
    CircuitAdministrationAction Action,
    string Scope,
    string CommandId,
    long ExpectedVersion,
    long PreviousVersion,
    long Version,
    bool IsIsolated,
    CircuitAdministrationOutcome Outcome,
    DateTimeOffset Timestamp);
