; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|--------------------
WIAOJID001 | Wiaoj.Identifiers | Error | Invalid identifier prefix
WIAOJID002 | Wiaoj.Identifiers | Error | Identifier must be a readonly partial record struct
WIAOJID003 | Wiaoj.Identifiers | Error | Identifier prefix used more than once
WIAOJID004 | Wiaoj.Identifiers | Error | Identifier must not be nested or generic
WIAOJID005 | Wiaoj.Identifiers | Error | Unsupported identifier kind
WIAOJID006 | Wiaoj.Identifiers | Error | Identifier codec must be supported
