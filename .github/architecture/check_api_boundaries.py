#!/usr/bin/env python3
"""Fail when the public API surface escapes its package contract.

CONTRIBUTING.md:
- a namespace with an Internal segment must not export public types;
- IXBuilder is a public interface in the package root namespace;
- XBuilder is internal sealed under <Package>.DependencyInjection or below;
- InternalsVisibleTo is for test assemblies, not the default integration contract.

This is a source scan, not a semantic compilation. It reads declarations, so a
type that is only reachable through a public signature (generic argument, base
type, constraint, delegate, attribute) is not audited here; that leak needs a
symbol-based check. Every rule it does enforce is exact about what it can see.
"""
from __future__ import annotations

import re
import sys
from dataclasses import dataclass
from pathlib import Path

from source_scan import mask, namespace_at, read, source_files, strip_comments

TYPE_DECL = re.compile(
    r'(?m)^(?P<indent>[ \t]*)'
    r'(?P<mods>(?:(?:public|internal|private|protected|sealed|abstract|static|partial|readonly|unsafe|new|file|ref)\s+)*)'
    r'(?P<kind>class|interface|enum|struct|record(?:\s+(?:struct|class))?|union|delegate)\s+(?P<name>\w+)')
IVT_ATTRIBUTE = re.compile(r'InternalsVisibleTo\s*\(\s*"([^"]+)"')
IVT_ELEMENT = re.compile(r'<InternalsVisibleTo\s+Include\s*=\s*"([^"]+)"')
IVT_ASSEMBLY_ATTRIBUTE = re.compile(
    r'<AssemblyAttribute\s+Include\s*=\s*"[^"]*InternalsVisibleTo[^"]*"\s*>(.*?)</AssemblyAttribute>',
    re.DOTALL)
IVT_PARAMETER = re.compile(r'<_Parameter1>\s*([^<\s]+)\s*</_Parameter1>')
XML_COMMENT = re.compile(r'<!--.*?-->', re.DOTALL)

# Assemblies that may see internals because they only host tests, benchmarks or
# a mocking proxy. Everything else is a production friend and needs review.
TEST_TOOLING = {'DynamicProxyGenAssembly2'}
TEST_SEGMENTS = {'Tests'}
BENCHMARK_PREFIX = 'Wiaoj.Benchmarks.'


@dataclass(frozen=True)
class TypeDecl:
    path: Path
    namespace: str
    name: str
    kind: str
    mods: str
    exported: bool
    pos: int
    tail: str


def declared_exported(mods: str) -> bool:
    words = mods.split()
    if 'public' in words:
        return True
    return 'protected' in words and 'private' not in words


def split_top_level(text: str) -> list[str]:
    """Splits on commas that are not inside generic, tuple or array brackets."""
    parts: list[str] = []
    current: list[str] = []
    depth = 0
    for char in text:
        if char in '<([':
            depth += 1
        elif char in '>)]':
            depth = max(0, depth - 1)
        if char == ',' and depth == 0:
            parts.append(''.join(current))
            current = []
        else:
            current.append(char)
    parts.append(''.join(current))
    return parts


def builder_bases(tail: str) -> list[str]:
    """I*Builder names in the base list, not in generic arguments or constraints."""
    declaration = re.split(r'\bwhere\b', tail, maxsplit=1)[0]
    colon = declaration.find(':')
    if colon < 0:
        return []
    names: list[str] = []
    for entry in split_top_level(declaration[colon + 1:]):
        match = re.match(r'\s*(?:global::)?([\w.]+)', entry)
        if match is None:
            continue
        name = match.group(1).split('.')[-1]
        if re.fullmatch(r'I(?!Builder$|AsyncBuilder$)\w*Builder', name):
            names.append(name)
    return names


def parse_types(path: Path, text: str) -> list[TypeDecl]:
    """Type declarations with nesting-aware exported visibility."""
    masked = mask(text)
    matches = list(TYPE_DECL.finditer(masked))
    by_pos = {match.start(): match for match in matches}
    declarations: list[TypeDecl] = []
    stack: list[bool | None] = []  # exported flag for open type frames, None for other blocks
    pending: tuple[re.Match[str], bool] | None = None
    for pos, char in enumerate(masked):
        match = by_pos.get(pos)
        if match is not None:
            exported = declared_exported(match.group('mods')) and all(
                frame is not False for frame in stack)
            namespace = namespace_at(text, pos)
            if namespace is not None:
                tail_end = min((index for index in (masked.find('{', pos), masked.find(';', pos))
                                if index >= 0), default=len(masked))
                declarations.append(TypeDecl(
                    path=path,
                    namespace=namespace,
                    name=match.group('name'),
                    kind=match.group('kind'),
                    mods=match.group('mods').strip(),
                    exported=exported,
                    pos=pos,
                    tail=masked[match.end():tail_end]))
            pending = (match, exported)
        elif char == '{':
            if pending is not None:
                stack.append(pending[1])
                pending = None
            else:
                stack.append(None)
        elif char == ';' and pending is not None:
            # A declaration without a body (delegate, positional record) must not
            # capture the next type's opening brace.
            pending = None
        elif char == '}':
            if stack:
                stack.pop()
    return declarations


def project_root_namespace(path: Path, root: Path) -> str:
    current = path.parent
    while True:
        projects = list(current.glob('*.csproj'))
        if projects:
            text = read(projects[0])
            match = re.search(r'<RootNamespace>([^<]+)</RootNamespace>', text)
            if match:
                return match.group(1).strip()
            match = re.search(r'<AssemblyName>([^<]+)</AssemblyName>', text)
            if match:
                return match.group(1).strip()
            return projects[0].stem
        if current == root or current.parent == current:
            return ''
        current = current.parent


def internal_segment(namespace: str) -> bool:
    return 'Internal' in namespace.split('.')


def scan_types(root: Path) -> tuple[list[str], list[str], list[str]]:
    """Returns (internal-namespace exports, builder-interface, builder-implementation)."""
    internal_exports: list[str] = []
    builder_interfaces: list[str] = []
    builder_implementations: list[str] = []
    for path in source_files(root):
        text = read(path)
        relative = path.relative_to(root).as_posix()
        package_root = project_root_namespace(path, root)
        for declaration in parse_types(path, text):
            if declaration.exported and internal_segment(declaration.namespace):
                internal_exports.append(
                    f'internal-namespace\t{relative}\t{declaration.namespace}\t{declaration.name}')
            if declaration.kind == 'interface' and re.fullmatch(r'I\w*Builder', declaration.name):
                modifiers = declaration.mods.split()
                if 'public' not in modifiers or {'internal', 'private', 'protected'} & set(modifiers):
                    builder_interfaces.append(
                        f'builder-interface-visibility\t{relative}\t{declaration.name}\t{declaration.namespace}\t{declaration.mods}')
                elif package_root and not in_contract_namespace(declaration.namespace, package_root):
                    builder_interfaces.append(
                        f'builder-interface-namespace\t{relative}\t{declaration.name}\t{declaration.namespace}\t{package_root}')
            bases = builder_bases(declaration.tail)
            if declaration.kind != 'interface' and bases:
                expected = expected_implementation_namespace(package_root)
                if 'internal' not in declaration.mods.split() or 'sealed' not in declaration.mods.split():
                    builder_implementations.append(
                        f'builder-implementation-visibility\t{relative}\t{declaration.name}\t{declaration.mods}')
                if expected and not in_implementation_namespace(declaration.namespace, package_root):
                    builder_implementations.append(
                        f'builder-implementation-namespace\t{relative}\t{declaration.name}\t{declaration.namespace}\t{expected}')
    return internal_exports, builder_interfaces, builder_implementations


def expected_implementation_namespace(package_root: str) -> str:
    if not package_root:
        return ''
    if package_root.endswith('.DependencyInjection'):
        return package_root
    return f'{package_root}.DependencyInjection'


def in_namespace(namespace: str, expected: str) -> bool:
    return namespace == expected or namespace.startswith(expected + '.')


def in_contract_namespace(namespace: str, package_root: str) -> bool:
    """A contract may live in a shared family namespace that is a prefix of the project root.

    For example Wiaoj.LoadBalancing.RateLimiting declares its builder in Wiaoj.LoadBalancing,
    next to the core builder. An implementation subnamespace is not a contract namespace.
    """
    return namespace == package_root or package_root.startswith(namespace + '.')


def in_implementation_namespace(namespace: str, package_root: str) -> bool:
    """Accept <any contract prefix>.DependencyInjection or a namespace below it."""
    segments = package_root.split('.')
    for length in range(2, len(segments) + 1):
        prefix = '.'.join(segments[:length])
        if prefix.endswith('.DependencyInjection'):
            if in_namespace(namespace, prefix):
                return True
        elif in_namespace(namespace, prefix + '.DependencyInjection'):
            return True
    return False


def is_test_tooling(friend: str) -> bool:
    if friend in TEST_TOOLING or friend.startswith(BENCHMARK_PREFIX):
        return True
    return bool(set(friend.split('.')) & TEST_SEGMENTS)


def scan_internals_visible_to(root: Path) -> list[str]:
    entries: list[str] = []
    for path in sorted(root.rglob('*')):
        if path.suffix not in {'.cs', '.csproj', '.props', '.targets'}:
            continue
        if {'bin', 'obj'} & set(path.relative_to(root).parts[:-1]):
            continue
        raw = read(path)
        # A commented-out attribute is not an attribute, but an IVT argument is a
        # string literal, so strip comments only.
        text = strip_comments(raw) if path.suffix == '.cs' else XML_COMMENT.sub('', raw)
        relative = path.relative_to(root).as_posix()
        found = set(IVT_ATTRIBUTE.findall(text)) | set(IVT_ELEMENT.findall(text))
        for block in IVT_ASSEMBLY_ATTRIBUTE.findall(text):
            found |= set(IVT_PARAMETER.findall(block))
        for friend in sorted(found):
            if not is_test_tooling(friend):
                entries.append(f'internals-visible-to\t{relative}\t{friend}')
    return entries


def scan(root: Path) -> list[str]:
    internal_exports, builder_interfaces, builder_implementations = scan_types(root)
    return (internal_exports + builder_interfaces + builder_implementations
            + scan_internals_visible_to(root))


def load_entries(path: Path) -> set[str]:
    if not path.exists():
        return set()
    return {line.strip() for line in path.read_text(encoding='utf-8').splitlines()
            if line.strip() and not line.startswith('#')}


def compare(entries: set[str], baseline: set[str]) -> tuple[list[str], list[str]]:
    """Returns (new, stale) so both a regression and an unreviewed removal fail."""
    return sorted(entries - baseline), sorted(baseline - entries)


def write_baseline(path: Path, entries: set[str]) -> None:
    header = '# Existing public-API boundary violations. rule\tpath\t...\n'
    path.write_text(header + ''.join(f'{entry}\n' for entry in sorted(entries)), encoding='utf-8')


def parse_allowlist(text: str) -> tuple[set[str], list[str]]:
    """Entries must carry the documented '# owner: narrow rationale' comment."""
    entries: set[str] = set()
    problems: list[str] = []
    for number, line in enumerate(text.splitlines(), 1):
        content, separator, comment = line.partition('#')
        entry = content.strip()
        if not entry:
            continue
        if not separator or not comment.strip():
            problems.append(f'line {number}: {entry}: missing "# owner: narrow rationale"')
            continue
        entries.add(entry)
    return entries, problems


def load_allowlist(path: Path) -> tuple[set[str], list[str]]:
    if not path.exists():
        return set(), []
    return parse_allowlist(path.read_text(encoding='utf-8'))


def main(argv: list[str]) -> int:
    args = [a for a in argv[1:] if not a.startswith('--')]
    write = '--write-baseline' in argv
    root = Path(args[0]) if args else Path(__file__).resolve().parents[2] / 'src'
    baseline_path = Path(args[1]) if len(args) > 1 else Path(__file__).resolve().parent / 'api-boundaries.baseline'
    allowlist_path = (Path(args[2]) if len(args) > 2
                      else Path(__file__).resolve().parent / 'internals-visible-to.allowlist')

    allowlist, allowlist_problems = load_allowlist(allowlist_path)
    scanned = set(scan(root))
    ivt = {entry.split('\t', 2)[2] for entry in scanned if entry.startswith('internals-visible-to\t')}
    entries = {entry for entry in scanned
               if not entry.startswith('internals-visible-to\t')
               or entry.split('\t', 2)[2] not in allowlist}
    stale_allowlist = sorted(allowlist - ivt)

    if write:
        write_baseline(baseline_path, entries)
        print(f'{baseline_path}: wrote {len(entries)} entries')
        return 0

    new, stale = compare(entries, load_entries(baseline_path))
    for entry in new:
        print(f'new violation: {entry}')
    for entry in stale:
        print(f'stale baseline entry (fixed or moved?): {entry}')
    for entry in stale_allowlist:
        print(f'stale allowlist entry (friend removed?): {entry}')
    for problem in allowlist_problems:
        print(f'allowlist: {problem}')
    print(f'{root}: {len(new)} new violation(s), {len(stale)} stale baseline entry/entries, '
          f'{len(stale_allowlist)} stale allowlist entry/entries, '
          f'{len(allowlist_problems)} allowlist problem(s)')
    return 1 if new or stale or stale_allowlist or allowlist_problems else 0


if __name__ == '__main__':
    sys.exit(main(sys.argv))
