#!/usr/bin/env bash
# Run from Git Bash or CI. Always inspect Git objects, even when the working copy differs.
set -euo pipefail
cd "$(git rev-parse --show-toplevel)"
common=$(git rev-parse --path-format=absolute --git-common-dir)
if [[ -x "$common/tools/gitleaks.exe" ]]; then
    scanner="$common/tools/gitleaks.exe"
elif command -v gitleaks >/dev/null; then
    scanner=gitleaks
else
    echo "Install Gitleaks 8 and put it on PATH. See CONTRIBUTING.md." >&2
    exit 1
fi

scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT

case "${1:---staged}" in
    --install-hooks)
        if git config --get core.hooksPath >/dev/null; then
            echo "This checkout uses a custom hooks directory. Add the two checks described in CONTRIBUTING.md there." >&2
            exit 1
        fi
        hooks="$common/hooks"
        mkdir -p "$hooks"
        for hook in pre-commit pre-push; do
            mode=--staged
            if [[ "$hook" == pre-push ]]; then mode=--pre-push; fi
            printf '#!/bin/sh\nexec bash scripts/check-public.sh %s\n' "$mode" > "$scratch/$hook"
            if [[ -e "$hooks/$hook" || -L "$hooks/$hook" ]] && ! cmp -s "$scratch/$hook" "$hooks/$hook"; then
                echo "An existing $hook hook needs to be kept. See CONTRIBUTING.md." >&2
                exit 1
            fi
        done
        for hook in pre-commit pre-push; do
            if [[ ! -e "$hooks/$hook" ]]; then install -m 755 "$scratch/$hook" "$hooks/$hook"; fi
        done
        echo "SpaceTide commit and push checks enabled for this checkout."
        exit 0
        ;;
    --staged)
        git ls-files -z --cached > "$scratch/paths"
        scan=(git --pre-commit --staged)
        ;;
    --history|--pre-push)
        refs=(HEAD --branches --remotes --tags)
        git for-each-ref --format='%(objectname)' refs/tags > "$scratch/tag-objects"
        if [[ "$1" == --pre-push ]]; then
            refs=()
            : > "$scratch/tag-objects"
            while read -r local_ref oid remote_ref remote_oid; do
                [[ "$oid" =~ ^0+$ ]] && continue
                case "$remote_ref" in
                    refs/heads/*) refs+=("$oid");;
                    refs/tags/*) refs+=("$oid"); echo "$oid" >> "$scratch/tag-objects";;
                    *) echo "Only branches and tags belong in the public repository." >&2; exit 1;;
                esac
            done
            if (( ${#refs[@]} == 0 )); then exit 0; fi
        fi
        if [[ $(git rev-parse --is-shallow-repository) == true ]]; then
            echo "The history check needs a full clone. Run git fetch --unshallow first." >&2
            exit 1
        fi
        # A tag can carry its own message or point at a standalone file with no commit history.
        while read -r oid; do
            if ! git rev-parse --verify --quiet "$oid^{commit}" > /dev/null; then
                echo "Public tags must identify a source commit." >&2
                exit 1
            fi
            while [[ $(git cat-file -t "$oid") == tag ]]; do
                git cat-file tag "$oid" > "$scratch/tag"
                "$scanner" stdin --redact --no-banner < "$scratch/tag"
                read -r _ oid < "$scratch/tag"
            done
        done < "$scratch/tag-objects"
        # Include removed files and merge resolutions. Only refs selected for this check are read.
        git log --full-history -m --no-renames --format= --name-only -z "${refs[@]}" -- |
            sort -zu > "$scratch/paths"
        git log --format=%B "${refs[@]}" -- | "$scanner" stdin --redact --no-banner
        scan=(git "--log-opts=--full-history -m ${refs[*]}")
        ;;
    *) echo "Use --staged, --history, or --install-hooks." >&2; exit 2;;
esac

# Check staged rules and any local additions. A local edit cannot undo a staged exclusion.
# An empty repo keeps global ignores and the private website junction out of path matching.
git show :.gitignore > "$scratch/staged-rules"
rules=(staged-rules)
if [[ -f .gitignore ]] && ! cmp -s .gitignore "$scratch/staged-rules"; then
    cp .gitignore "$scratch/local-rules"
    rules+=(local-rules)
fi
(
    unset $(git rev-parse --local-env-vars)
    git init -q --template= "$scratch"
    cd "$scratch"
    for file in "${rules[@]}"; do
        cp "$file" .gitignore
        if git -c core.excludesFile=/dev/null -c core.ignoreCase=true check-ignore --no-index --stdin -z < paths > matches; then
            echo "These paths are reserved for local or private files:" >&2
            while IFS= read -r -d '' path; do printf '  %q\n' "$path" >&2; done < matches
            exit 1
        else
            status=$?
            if [[ "$status" != 1 ]]; then exit "$status"; fi
        fi
    done
)
"$scanner" "${scan[@]}" --redact --no-banner
