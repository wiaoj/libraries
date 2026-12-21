"""Shared source-scan helpers for the architecture checks.

The checks read C# source instead of compiled symbols, so this module keeps the
one part they must agree on: where a declaration sits in the namespace tree.
"""
from __future__ import annotations

import re
from pathlib import Path

NAMESPACE = re.compile(r'(?m)^namespace\s+([\w.]+)\s*[;{]')


def read(path: Path) -> str:
    # A few legacy files are not valid UTF-8; replacement keeps the scan total.
    return path.read_text(encoding='utf-8-sig', errors='replace')


EXCLUDED_DIRS = {'bin', 'obj'}


def source_files(root: Path) -> list[Path]:
    """C# files that are checked in, not build output."""
    return [path for path in sorted(root.rglob('*.cs'))
            if not EXCLUDED_DIRS.intersection(path.relative_to(root).parts[:-1])]


def _string_end(text: str, start: int) -> int:
    """Index after the C# string literal starting at start."""
    size = len(text)
    quotes = 1
    while start + quotes < size and text[start + quotes] == '"':
        quotes += 1
    if quotes >= 3:
        close = text.find('"' * quotes, start + quotes)
        return size if close < 0 else close + quotes
    verbatim = '@' in text[max(0, start - 2):start]
    end = start + 1
    while end < size:
        if verbatim and text.startswith('""', end):
            end += 2
            continue
        if not verbatim and text[end] == '\\':
            end += 2
            continue
        if text[end] == '"':
            return end + 1
        end += 1
    return size


def _char_end(text: str, start: int) -> int:
    size = len(text)
    end = start + 1
    while end < size:
        if text[end] == '\\':
            end += 2
            continue
        if text[end] == "'":
            return end + 1
        end += 1
    return size


def _blank(chars: list[str], start: int, end: int) -> None:
    for index in range(start, min(end, len(chars))):
        if chars[index] not in '\r\n':
            chars[index] = ' '


def mask(text: str) -> str:
    """Blanks comments and literals, keeping offsets and newlines intact."""
    chars = list(text)
    i = 0
    size = len(text)
    while i < size:
        if text.startswith('//', i):
            end = text.find('\n', i)
            end = size if end < 0 else end
            _blank(chars, i, end)
            i = end
        elif text.startswith('/*', i):
            end = text.find('*/', i + 2)
            end = size if end < 0 else end + 2
            _blank(chars, i, end)
            i = end
        elif text[i] == '"':
            end = _string_end(text, i)
            _blank(chars, i, end)
            i = end
        elif text[i] == "'":
            end = _char_end(text, i)
            _blank(chars, i, end)
            i = end
        else:
            i += 1
    return ''.join(chars)


def strip_comments(text: str) -> str:
    """Blanks comments only, keeping literals so an attribute argument survives."""
    chars = list(text)
    i = 0
    size = len(text)
    while i < size:
        if text.startswith('//', i):
            end = text.find('\n', i)
            end = size if end < 0 else end
            _blank(chars, i, end)
            i = end
        elif text.startswith('/*', i):
            end = text.find('*/', i + 2)
            end = size if end < 0 else end + 2
            _blank(chars, i, end)
            i = end
        elif text[i] == '"':
            i = _string_end(text, i)
        elif text[i] == "'":
            i = _char_end(text, i)
        else:
            i += 1
    return ''.join(chars)


def namespace_ranges(text: str) -> list[tuple[int, int, str]]:
    """(start, end, name) for every namespace declaration, block or file-scoped."""
    masked = mask(text)
    ranges: list[tuple[int, int, str]] = []
    for match in NAMESPACE.finditer(masked):
        name = match.group(1)
        if masked[match.end() - 1] == ';':
            ranges.append((match.start(), len(text), name))
            continue
        depth = 0
        end = len(text)
        for index in range(match.end() - 1, len(text)):
            if masked[index] == '{':
                depth += 1
            elif masked[index] == '}':
                depth -= 1
                if depth == 0:
                    end = index + 1
                    break
        ranges.append((match.start(), end, name))
    return ranges


def namespace_at(text: str, pos: int) -> str | None:
    """The innermost namespace containing pos."""
    candidates = [item for item in namespace_ranges(text) if item[0] <= pos < item[1]]
    if not candidates:
        return None
    return min(candidates, key=lambda item: item[1] - item[0])[2]
