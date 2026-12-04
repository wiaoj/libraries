namespace Wiaoj.Pagination.Signing;

/// <summary>An explicitly registered keyset cursor signing policy for an application profile.</summary>
/// <typeparam name="TProfile">The application's marker type for the profile, separate from the Security key context.</typeparam>
public interface IKeysetCursorSigning<TProfile> where TProfile : class {
    /// <summary>Gets the validated policy to pass to signed keyset pagination.</summary>
    KeysetCursorSigning Policy { get; }
}
