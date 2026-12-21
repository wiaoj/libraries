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

from source_scan import mask, namespace_at, read, source_files

TYPE_DECL = re.compile(
    r'(?m)^(?:public|internal)\s+(?:(?:sealed|abstract|static|partial|readonly)\s+)*'
    r'(?:class|interface|enum|struct|record(?:\s+(?:struct|class))?|union)\s+(\w+)')
# An extension parameter only follows '(' or ',', so `this.field` is never matched.
EXTENSION_PARAM = re.compile(
    r'[(,]\s*this\s+(?:(?:ref|in|out|scoped)\s+)*'
    r'(?P<receiver>(?:global::)?[\w.]+)(?:<[^<>]*(?:<[^<>]*>[^<>]*)*>)?'
    r'(?P<shape>(?:\s*\[\s*,*\s*\])*(?:\s*\*)?\s*\??)\s+\w+')
EXTENSION_THIS = re.compile(r'[(,]\s*this\s+')
EXTENSION_BLOCK = re.compile(
    r'extension\s*\(\s*((?:global::)?[\w.]+)(?:<[^<>]*(?:<[^<>]*>[^<>]*)*>)?\??\s+\w+\s*\)')
USING_ALIAS = re.compile(r'(?m)^using\s+(\w+)\s*=\s*([\w.]+)\s*;')

FRAMEWORK_NAMESPACES = {
    'IServiceCollection': 'Microsoft.Extensions.DependencyInjection',
    'IHttpClientBuilder': 'Microsoft.Extensions.DependencyInjection',
    # ASP.NET Core mapping extensions conventionally live next to UseRouting/UseEndpoints.
    'IEndpointRouteBuilder': 'Microsoft.AspNetCore.Builder',
    'ModelBuilder': 'Microsoft.EntityFrameworkCore',
}

Violation = tuple[str, str, str, str]  # path, receiver, declared, expected


def index_types(root: Path) -> dict[str, set[str]]:
    """Maps each top-level type name under root to the namespaces that declare it."""
    index: dict[str, set[str]] = {}
    for path in source_files(root):
        text = read(path)
        for match in TYPE_DECL.finditer(mask(text)):
            namespace = namespace_at(text, match.start())
            if namespace is not None:
                index.setdefault(match.group(1), set()).add(namespace)
    return index


def resolve(simple: str, receiver: str, index: dict[str, set[str]]) -> tuple[str | None, str | None]:
    """Returns (expected namespace, unresolved reason) for one receiver."""
    namespaces = index.get(simple, set())
    if len(namespaces) > 1 and '.' in receiver:
        # A qualified receiver disambiguates the same type name declared twice.
        qualified = {namespace for namespace in namespaces
                     if receiver == f'{namespace}.{simple}' or receiver.startswith(namespace + '.')}
        if len(qualified) == 1:
            namespaces = qualified
    if len(namespaces) == 1:
        return next(iter(namespaces)), None
    if len(namespaces) > 1:
        return None, f'{simple} is declared in several namespaces: {sorted(namespaces)}'
    if simple in FRAMEWORK_NAMESPACES:
        return FRAMEWORK_NAMESPACES[simple], None
    return None, f'cannot resolve receiver {receiver}'


def scan(root: Path) -> tuple[list[Violation], list[str]]:
    """Returns (violations, unresolved) for every extension found under root."""
    index = index_types(root)
    violations: set[Violation] = set()
    unresolved: set[str] = set()
    for path in source_files(root):
        text = read(path)
        masked = mask(text)
        aliases = {match.group(1): match.group(2) for match in USING_ALIAS.finditer(masked)}
        parsed = set()
        receivers = []
        for match in EXTENSION_PARAM.finditer(masked):
            parsed.add(match.start())
            receivers.append((match.start(), match.group('receiver'), match.group('shape').strip()))
        receivers += [(match.start(), match.group(1), '')
                      for match in EXTENSION_BLOCK.finditer(masked)]
        for match in EXTENSION_THIS.finditer(masked):
            if match.start() not in parsed:
                unresolved.add(f'{path}: cannot parse receiver at offset {match.start()}')
        for position, receiver, shape in sorted(receivers):
            if '[' in shape or '*' in shape:
                unresolved.add(f'{path}: cannot resolve receiver shape {receiver}{shape}')
                continue
            declared = namespace_at(text, position)
            if declared is None:
                continue
            receiver = receiver.removeprefix('global::')
            simple = receiver.split('.')[-1]
            if simple in aliases:
                receiver = aliases[simple]
                simple = receiver.split('.')[-1]
            expected, reason = resolve(simple, receiver, index)
            if reason is not None:
                unresolved.add(f'{path}: {reason}')
            elif expected != declared:
                violations.add((path.relative_to(root).as_posix(), receiver, declared, expected))
    return sorted(violations), sorted(unresolved)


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
