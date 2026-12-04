#!/usr/bin/env bash
# Print validated GitHub environment records. Never publish or write files.
set -euo pipefail
export LC_ALL=C

die() {
    printf '%s\n' "$1" >&2
    exit 1
}

[[ $# == 4 ]] || die "Expected event, input version, ref, and run number."
case "$1" in
    workflow_dispatch) version=$2 ;;
    push)
        [[ $3 == refs/tags/v* ]] || die "Expected a tag in the form vMAJOR.MINOR.PATCH."
        version=${3#refs/tags/v}
        ;;
    *) die "Unsupported release event." ;;
esac

# A canonical three-component SemVer value, optionally with prerelease/build identifiers.
core='(0|[1-9][0-9]*)'
identifier='[0-9A-Za-z-]+'
pattern="^($core\.$core\.$core)(-$identifier(\.$identifier)*)?(\+$identifier(\.$identifier)*)?$"
[[ $version =~ $pattern ]] || die "Invalid package version: expected MAJOR.MINOR.PATCH with optional SemVer suffixes."
base_version=${BASH_REMATCH[1]}

without_metadata=${version%%+*}
if [[ $without_metadata == *-* ]]; then
    IFS=. read -r -a prerelease <<< "${without_metadata#*-}"
    for part in "${prerelease[@]}"; do
        if [[ $part =~ ^0[0-9]+$ ]]; then
            die "Numeric prerelease identifiers cannot have leading zeros."
        fi
    done
fi

# AssemblyVersion is emitted to CLR metadata; FileVersion uses 16-bit components.
IFS=. read -r -a components <<< "$base_version"
for part in "${components[@]}"; do
    [[ ${#part} -le 5 ]] && [[ $part -le 65534 ]] || die "Assembly version components must be at most 65534."
done

build_number=$4
[[ $build_number =~ ^[1-9][0-9]{0,4}$ ]] && [[ $build_number -le 65535 ]] || die "Run number must be between 1 and 65535 for FileVersion."

printf 'VERSION=%s\nBASE_VERSION=%s\nFILE_VERSION=%s.%s\n' \
    "$version" "$base_version" "$base_version" "$build_number"
