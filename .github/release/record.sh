#!/usr/bin/env bash
# Called only after the entire train has been verified on NuGet.
set -euo pipefail

tag="v$VERSION"
branch="codex/release-$VERSION"
title="Record $tag in the shared build and changelog"
export RELEASE_DATE
RELEASE_DATE=$(date -u +%F)
python3 .github/release/train.py record

if ! gh release view "$tag" >/dev/null 2>&1; then
    flags=()
    if [[ ${VERSION%%+*} == *-* ]]; then flags+=(--prerelease); fi
    gh release create "$tag" --target "$GITHUB_SHA" --title "$tag" \
        --notes-file release-notes.md --generate-notes "${flags[@]}"
fi
url=$(gh release view "$tag" --json url,isDraft --jq 'select(.isDraft == false) | .url')
published=$(gh release view "$tag" --json publishedAt --jq '.publishedAt[:10]')
[[ -n $url && -n $published ]] || exit 1
if [[ $published != "$RELEASE_DATE" ]]; then
    git restore -- src/Directory.Build.props CHANGELOG.md
    RELEASE_DATE=$published python3 .github/release/train.py record
fi

# Build the PR from the exact released tree. Later main changes stay outside this snapshot.
git add -- src/Directory.Build.props CHANGELOG.md
git diff --cached --check
if [[ -n $(git ls-remote --heads origin "refs/heads/$branch") ]]; then
    git fetch origin "refs/heads/$branch"
    git diff --cached --exit-code FETCH_HEAD --
else
    git -c user.name='github-actions[bot]' \
        -c user.email='41898282+github-actions[bot]@users.noreply.github.com' \
        commit -m "$title"
    git push origin "HEAD:refs/heads/$branch"
fi

pr=$(gh pr list --head "$branch" --base main --state all --json url,state \
    --jq '[.[] | select(.state != "CLOSED")][0].url // empty')
if [[ -z $pr ]]; then
    pr=$(gh pr create --base main --head "$branch" --title "$title" \
        --body "All packages verified on NuGet at $GITHUB_SHA. See $url. Review the release notes and merge before the next publish. The API validation baseline is unchanged.")
fi
printf 'Release: %s\n\nVersion PR: %s\n' "$url" "$pr" >> "$GITHUB_STEP_SUMMARY"
