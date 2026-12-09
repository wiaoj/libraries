using System.Diagnostics.CodeAnalysis;

namespace Wiaoj.Http;

public enum LanguageSelectionStatus { Uninitialized, Selected, NotAcceptable, LimitExceeded }
public readonly record struct LanguageSelection(LanguageSelectionStatus Status, string? Language) {
    [MemberNotNullWhen(true, nameof(Language))]
    public bool IsSelected => Status == LanguageSelectionStatus.Selected && Language is not null;
}
