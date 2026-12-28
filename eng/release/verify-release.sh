#!/usr/bin/env bash
# Proves that a folder holds exactly the files of a release, and that the release workflow built each one from the commit
# that the tag names. The workflow runs it right before it publishes. Run it again on the published files.
#
#   eng/release/verify-release.sh DIRECTORY VERSION COMMIT
#
# It needs the GitHub CLI and a clone whose remote "origin" is the repository. SIGNED=true also requires the signatures.
set -euo pipefail

if [[ $# -ne 3 || ! "$2" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ || ! "$3" =~ ^[0-9a-f]{40}$ ]]; then
  sed -n '2,7p' "${BASH_SOURCE[0]}" >&2
  exit 64
fi
directory="$(cd "$1" && pwd)"
version="$2"
commit="$3"
repository="${GITHUB_REPOSITORY:-stescobedo92/VelaMiniCompiler}"

# git also lists other names that end like this one. For an annotated tag, the line with ^{} comes last and names the commit.
tag="refs/tags/v$version"
tagged="$(git ls-remote origin "$tag" "$tag^{}" | awk -v tag="$tag" '$2 == tag || $2 == tag "^{}" { id = $1 } END { print id }')"
if [[ "$tagged" != "$commit" ]]; then
  echo "The tag v$version names '$tagged' and not $commit." >&2
  exit 1
fi

files=(
  "vela-$version-win-x64"{.cdx.json,.exe,.msi,.wixpdb,.zip,-setup.exe,-setup.wixpdb}
  "vela-$version-macos-"{arm64,x64}{,.cdx.json,.dmg,.pkg,.tar.gz}
  "vela-$version-linux-x64"{,.cdx.json,.tar.gz}
  "vela-$version-1.x86_64.rpm"
  "vela_${version}_amd64.deb"
)
signed=false
if [[ "${SIGNED:-false}" == true || -e "$directory/vela-linux-signing-key.asc" ]]; then
  signed=true
  files+=(
    vela-linux-signing-key.asc
    "vela-$version-linux-x64"{,.tar.gz}.asc
    "vela-$version-1.x86_64.rpm.asc"
    "vela_${version}_amd64.deb.asc"
  )
fi

if ! diff <(printf '%s\n' "${files[@]}" SHA256SUMS | sort) <(cd "$directory" && find . -mindepth 1 -printf '%P\n' | sort); then
  echo 'The files are not the ones of a release. "<" is missing and ">" is not expected.' >&2
  exit 1
fi
# No attestation covers this file.
diff <(cd "$directory" && sha256sum -- "${files[@]}" | sort) <(sort "$directory/SHA256SUMS") || { echo 'SHA256SUMS is wrong.' >&2; exit 1; }

for file in "${files[@]}"; do
  digest="$(sha256sum < "$directory/$file" | cut -d ' ' -f 1)"
  for predicate in https://slsa.dev/provenance/v1 https://cyclonedx.org/bom; do
    attested="$(gh attestation verify "$directory/$file" \
      --repo "$repository" \
      --signer-workflow "$repository/.github/workflows/release.yml" \
      --source-ref "$tag" \
      --source-digest "$commit" \
      --deny-self-hosted-runners \
      --predicate-type "$predicate" \
      --format json \
      --jq '.[].verificationResult.statement.subject[] | "\(.digest.sha256) \(.name)"')" || { echo "$file has no valid attestation: $predicate" >&2; exit 1; }
    # The attestation is found by the content alone, so the name could be the one of another file.
    if ! grep --quiet --line-regexp --fixed-strings -- "$digest $file" <<< "$attested"; then
      echo "$file has the content of another file: $predicate" >&2
      exit 1
    fi
  done
done
echo "Verified the origin and the components of ${#files[@]} files. With signatures of the platforms: $signed."
