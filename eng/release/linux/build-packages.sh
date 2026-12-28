#!/usr/bin/env bash
set -euo pipefail

if [[ $# -ne 3 ]]; then
  echo "Usage: $0 <version> <publish-directory> <output-directory>" >&2
  exit 64
fi

version="$1"
publish_directory="$2"
output_directory="$3"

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

mkdir -p "$output_directory"
output_directory="$(cd "$output_directory" && pwd)"
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
stage="$work/stage"
install -d -m 0755 "$stage"
install -d "$stage/usr/local/lib/vela" "$stage/usr/local/bin"
install -m 0755 "$compiler_path" "$stage/usr/local/lib/vela/vela"
install -m 0755 "$language_server_path" "$stage/usr/local/lib/vela/vela-lsp"
install -m 0755 "$debug_adapter_path" "$stage/usr/local/lib/vela/vela-dap"
for component in runtime ui-runtime http-runtime grpc-runtime sqlite-runtime postgres-runtime duckdb-runtime yaml-runtime app-runtime; do
  cp -R "$publish_directory/$component" "$stage/usr/local/lib/vela/$component"
done
install -d "$stage/usr/local/lib/vela/eng/capabilities"
install -m 0644 "$publish_directory/eng/capabilities/vela-capabilities.json" "$stage/usr/local/lib/vela/eng/capabilities/"
install -m 0644 "$publish_directory/global.json" "$stage/usr/local/lib/vela/global.json"
install -m 0644 "$publish_directory"/{LICENSE,NOTICE,THIRD-PARTY-NOTICES.md} "$stage/usr/local/lib/vela/"
ln -s ../lib/vela/vela "$stage/usr/local/bin/vela"
ln -s ../lib/vela/vela-lsp "$stage/usr/local/bin/vela-lsp"
ln -s ../lib/vela/vela-dap "$stage/usr/local/bin/vela-dap"

homepage="https://github.com/${GITHUB_REPOSITORY:-vela-lang/vela}"
summary="Vela compiler and command-line tools"

# dpkg-deb and rpmbuild come from the signed repositories of the distribution. No packaging tool is downloaded from
# another place in a job that can sign and attest a release.
control="$work/control"
install -d -m 0755 "$control"
(cd "$stage" && find usr -type f -print0 | sort --zero-terminated | xargs --null md5sum) > "$control/md5sums"
cat > "$control/control" <<EOF
Package: vela
Version: $version
Architecture: amd64
Maintainer: Vela ($homepage/issues)
Installed-Size: $(du --summarize --block-size=1024 "$stage" | cut --fields=1)
Section: devel
Priority: optional
Homepage: $homepage
Description: $summary
EOF
# gzip, because dpkg before version 1.21.18 (Debian 11) cannot read the zstd that Ubuntu uses by default.
cp -R "$stage" "$work/deb"
mv "$control" "$work/deb/DEBIAN"
dpkg-deb --root-owner-group -Zgzip --build "$work/deb" "$output_directory/vela_${version}_amd64.deb"

# The programs are already stripped, and a second pass would damage them: no build step of rpm may touch the files.
cat > "$work/vela.spec" <<EOF
%global debug_package %{nil}
%global __os_install_post %{nil}
%global _build_id_links none
%global _binary_payload w9.gzdio

Name: vela
Version: $version
Release: 1
Summary: $summary
License: Apache-2.0
URL: $homepage
AutoReqProv: no

%description
$summary

%install
cp -R "$stage/." "%{buildroot}/"

%files
%defattr(-,root,root,-)
/usr/local/lib/vela
/usr/local/bin/vela
/usr/local/bin/vela-lsp
/usr/local/bin/vela-dap
EOF
rpmbuild -bb --quiet --target x86_64 \
  --define "_topdir $work/rpm" \
  --define "_rpmdir $output_directory" \
  --define "_rpmfilename %%{NAME}-%%{VERSION}-%%{RELEASE}.%%{ARCH}.rpm" \
  "$work/vela.spec"
