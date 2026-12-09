namespace Wiaoj.Http;

public enum LanguageSelectionStatus { Uninitialized, Selected, NotAcceptable, LimitExceeded }
public readonly record struct LanguageSelection(LanguageSelectionStatus Status, string? Language) {
    public bool IsSelected => Status == LanguageSelectionStatus.Selected;
}
