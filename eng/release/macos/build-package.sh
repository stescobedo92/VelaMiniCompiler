#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 4 ]]; then
  echo "Usage: $0 <version> <architecture> <publish-directory> <output-directory>" >&2
  exit 64
fi

version="$1"
architecture="$2"
publish_directory="$3"
output_directory="$4"

if [[ ! "$version" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]]; then
  echo "The version must use X.Y.Z format." >&2
  exit 64
fi

compiler_path="$publish_directory/vela"
language_server_path="$publish_directory/vela-lsp"
debug_adapter_path="$publish_directory/vela-dap"
for executable in "$compiler_path" "$language_server_path" "$debug_adapter_path"; do
  if [[ ! -x "$executable" ]]; then
    echo "Expected executable '$executable' was not found." >&2
    exit 1
  fi
done
if [[ ! -f "$publish_directory/runtime/Vela.Runtime.csproj" || ! -f "$publish_directory/global.json" ]]; then
  echo "The staged compiler runtime support files are incomplete." >&2
  exit 1
fi

root="$(mktemp -d)"
scripts="$(mktemp -d)"
trap 'rm -rf "$root" "$scripts"' EXIT

install -d "$root/usr/local/lib/vela" "$root/usr/local/bin"
install -m 0755 "$compiler_path" "$root/usr/local/lib/vela/vela"
install -m 0755 "$language_server_path" "$root/usr/local/lib/vela/vela-lsp"
install -m 0755 "$debug_adapter_path" "$root/usr/local/lib/vela/vela-dap"
for component in runtime ui-runtime http-runtime grpc-runtime sqlite-runtime postgres-runtime duckdb-runtime yaml-runtime app-runtime; do
  cp -R "$publish_directory/$component" "$root/usr/local/lib/vela/$component"
done
install -d "$root/usr/local/lib/vela/eng/capabilities"
install -m 0644 "$publish_directory/eng/capabilities/vela-capabilities.json" "$root/usr/local/lib/vela/eng/capabilities/"
install -m 0644 "$publish_directory/global.json" "$root/usr/local/lib/vela/global.json"
install -m 0644 "$publish_directory"/{LICENSE,NOTICE,THIRD-PARTY-NOTICES.md} "$root/usr/local/lib/vela/"

cat > "$scripts/postinstall" <<'SCRIPT'
#!/bin/sh
set -eu
ln -sfn ../lib/vela/vela /usr/local/bin/vela
ln -sfn ../lib/vela/vela-lsp /usr/local/bin/vela-lsp
ln -sfn ../lib/vela/vela-dap /usr/local/bin/vela-dap
SCRIPT
chmod 0755 "$scripts/postinstall"

mkdir -p "$output_directory"
package_path="$output_directory/vela-$version-macos-$architecture.pkg"
pkgbuild \
  --root "$root" \
  --scripts "$scripts" \
  --identifier "dev.vela.compiler" \
  --version "$version" \
  --install-location / \
  "$package_path"

echo "$package_path"
