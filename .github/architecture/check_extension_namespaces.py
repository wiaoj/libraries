#!/usr/bin/env python3
"""Fail when an extension method is declared outside its receiver's namespace.

CONTRIBUTING.md: an extension method lives in the namespace of the type it extends.
Framework receivers use their framework namespace (for example IServiceCollection ->
Microsoft.Extensions.DependencyInjection). This is a source scan: it reads namespace and
top-level type declarations, not compiled symbols, so generic and nested receivers that
cannot be resolved are reported for review instead of being silently skipped.

Existing violations are recorded in extension-namespaces.baseline. The check fails for a
new violation and for a baseline entry that no longer reproduces, so the inventory cannot
rot silently. Regenerate it deliberately with --write-baseline after reviewing the diff.
"""
from __future__ import annotations

import re
import sys
from pathlib import Path

NAMESPACE = re.compile(r'(?m)^namespace\s+([\w.]+)\s*[;{]')
TYPE_DECL = re.compile(
    r'(?m)^(?:public|internal)\s+(?:(?:sealed|abstract|static|partial|readonly)\s+)*'
    r'(?:class|interface|enum|struct|record(?:\s+(?:struct|class))?|union)\s+(\w+)')
# An extension parameter only follows '(' or ',', so `this.field` is never matched.
EXTENSION_PARAM = re.compile(r'[(,]\s*this\s+([\w.]+)(?:<[^>]*>)?\??\s+\w+')
EXTENSION_BLOCK = re.compile(r'extension\s*\(\s*([\w.]+)(?:<[^>]*>)?\??\s+\w+\s*\)')

FRAMEWORK_NAMESPACES = {
    'IServiceCollection': 'Microsoft.Extensions.DependencyInjection',
    'IHttpClientBuilder': 'Microsoft.Extensions.DependencyInjection',
    # ASP.NET Core mapping extensions conventionally live next to UseRouting/UseEndpoints.
    'IEndpointRouteBuilder': 'Microsoft.AspNetCore.Builder',
    'ModelBuilder': 'Microsoft.EntityFrameworkCore',
}

Violation = tuple[str, str, str, str]  # path, receiver, declared, expected


def read(path: Path) -> str:
    # A few legacy files are not valid UTF-8; replacement keeps the scan total.
    return path.read_text(encoding='utf-8-sig', errors='replace')


def index_types(root: Path) -> dict[str, set[str]]:
    """Maps each top-level type name under root to the namespaces that declare it."""
    index: dict[str, set[str]] = {}
    for path in root.rglob('*.cs'):
        text = read(path)
        namespace = NAMESPACE.search(text)
        if namespace is None:
            continue
        for name in TYPE_DECL.findall(text):
            index.setdefault(name, set()).add(namespace.group(1))
    return index


def scan(root: Path) -> tuple[list[Violation], list[str]]:
    """Returns (violations, unresolved) for every extension found under root."""
    index = index_types(root)
    violations: list[Violation] = []
    unresolved: list[str] = []
    for path in sorted(root.rglob('*.cs')):
        text = read(path)
        namespace = NAMESPACE.search(text)
        if namespace is None:
            continue
        declared = namespace.group(1)
        receivers = set(EXTENSION_PARAM.findall(text)) | set(EXTENSION_BLOCK.findall(text))
        for receiver in sorted(receivers):
            simple = receiver.split('.')[-1]
            if simple in index:
                namespaces = index[simple]
                if len(namespaces) != 1:
                    unresolved.append(f'{path}: {simple} is declared in several namespaces: {sorted(namespaces)}')
                    continue
                expected = next(iter(namespaces))
            elif simple in FRAMEWORK_NAMESPACES:
                expected = FRAMEWORK_NAMESPACES[simple]
            else:
                unresolved.append(f'{path}: cannot resolve receiver {receiver}')
                continue
            if expected != declared:
                violations.append((path.relative_to(root).as_posix(), receiver, declared, expected))
    return violations, unresolved


def format_violation(violation: Violation) -> str:
    return '\t'.join(violation)


def load_baseline(path: Path) -> set[str]:
    if not path.exists():
        return set()
    return {line.strip() for line in path.read_text(encoding='utf-8').splitlines()
            if line.strip() and not line.startswith('#')}


def compare(entries: set[str], baseline: set[str]) -> tuple[list[str], list[str]]:
    """Returns (new, stale) so both a regression and an unreviewed removal fail."""
    return sorted(entries - baseline), sorted(baseline - entries)


def main(argv: list[str]) -> int:
    args = [a for a in argv[1:] if not a.startswith('--')]
    write_baseline = '--write-baseline' in argv
    root = Path(args[0]) if args else Path(__file__).resolve().parents[2] / 'src'
    baseline_path = Path(args[1]) if len(args) > 1 else Path(__file__).resolve().parent / 'extension-namespaces.baseline'

    violations, unresolved = scan(root)
    entries = {format_violation(v) for v in violations}
    for item in unresolved:
        print(f'unresolved: {item}')

    if write_baseline:
        header = '# Existing extension-namespace violations. path\treceiver\tdeclared\texpected\n'
        baseline_path.write_text(header + ''.join(f'{entry}\n' for entry in sorted(entries)), encoding='utf-8')
        print(f'{baseline_path}: wrote {len(entries)} entries, {len(unresolved)} unresolved receiver(s)')
        return 0

    new, stale = compare(entries, load_baseline(baseline_path))
    for entry in new:
        print(f'new violation: {entry}')
    for entry in stale:
        print(f'stale baseline entry (fixed or moved?): {entry}')
    print(f'{root}: {len(new)} new violation(s), {len(stale)} stale baseline entry/entries, {len(unresolved)} unresolved receiver(s)')
    return 1 if new or stale else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
