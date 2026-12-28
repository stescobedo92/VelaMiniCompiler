#!/usr/bin/env bash
# Coverage-guided fuzzing of the entry points in tests/Vela.Fuzz, with SharpFuzz and libFuzzer. Linux only: it needs
# clang with the libFuzzer runtime, curl and setpriv.
#
#   eng/tests/fuzz.sh build                          compile, instrument and build the libFuzzer bridge
#   eng/tests/fuzz.sh run TARGET SECONDS [WORKERS]   fuzz one target; fails when it finds a defect
#   eng/tests/fuzz.sh run-all SECONDS                fuzz every target, one per processor at a time
#   eng/tests/fuzz.sh replay TARGET FILE...          run saved inputs, for example the ones in artifacts/fuzz/findings
#   eng/tests/fuzz.sh self-test                      prove that a crash, a hang, a memory and a stack defect are found
#
# TARGET is one of: archive dap lock lsp manifest source tuf
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/../.." && pwd)"
output="$root/artifacts/fuzz"
plain="$output/plain"
instrumented="$output/instrumented"
bridge="$output/libfuzzer-dotnet"
readonly root output plain instrumented bridge

# The bridge between libFuzzer and SharpFuzz (MIT licence), at a fixed version and content.
readonly bridge_url=https://raw.githubusercontent.com/Metalnem/libfuzzer-dotnet/v2025.05.02.0904/libfuzzer-dotnet.cc
readonly bridge_sha256=90f019e2e9ad3a0b93c7ecc2c5afb2fbfc8b5aab6aac51c7e0d349ec79354f36

# Limits for one input. An input of this size that needs more is a denial of service.
readonly max_input_bytes=65536
readonly max_heap_bytes=$((512 * 1024 * 1024))
input_seconds=10

build() {
  rm -rf "$plain" "$instrumented" "$bridge"
  dotnet publish "$root/tests/Vela.Fuzz/Vela.Fuzz.csproj" --configuration Release --output "$plain"
  cp -r "$plain" "$instrumented"
  cd "$root"
  dotnet tool restore
  local assembly
  for assembly in Vela.Core Vela.Packages Vela.Backend vela-lsp vela-dap; do
    dotnet sharpfuzz "$instrumented/$assembly.dll"
  done
  dotnet sharpfuzz "$instrumented/Vela.Fuzz.dll" Vela.Fuzz.PlantedTarget

  # The fuzzer kills only the bridge when an input hangs, so the kernel must end the .NET process with it.
  printf '#!/bin/sh\nexec setpriv --pdeathsig KILL "%s/Vela.Fuzz" "$1"\n' "$instrumented" > "$output/target"
  chmod +x "$output/target"

  local source="$output/libfuzzer-dotnet.cc"
  curl --fail --silent --show-error --location --proto '=https' --output "$source" "$bridge_url"
  echo "$bridge_sha256  $source" | sha256sum --check --quiet
  "${CLANG:-clang++}" -O2 -fsanitize=fuzzer "$source" -o "$bridge"
}

# Runs a command in the empty folder of WORK with the memory limit. No variable of the caller, and so no secret, reaches the
# code under test, and it finds no program of the user on the path.
isolated() {
  local work="$1" dotnet
  shift
  dotnet="${DOTNET_ROOT:-$(dirname "$(readlink -f "$(command -v dotnet)")")}"
  (cd "$work/empty" && exec env -i PATH=/usr/bin:/bin HOME="$work/empty" TMPDIR="$work/tmp" DOTNET_ROOT="$dotnet" \
    DOTNET_GCHeapHardLimit="$(printf '0x%x' "$max_heap_bytes")" DOTNET_DbgEnableMiniDump=0 "$@")
}

# Runs one libFuzzer process.
fuzz() {
  local target="$1" seconds="$2" log="$3" work="$output/work/$1" options=()
  local dictionary="$root/tests/Vela.Fuzz/Dictionaries/$target.dict"
  [[ -f "$dictionary" ]] && options+=("-dict=$dictionary")
  isolated "$work" "$bridge" "--target_path=$output/target" "--target_arg=$target" \
    "-max_total_time=$seconds" "-timeout=$input_seconds" "-max_len=$max_input_bytes" -len_control=20 \
    "-artifact_prefix=$output/findings/$target/" "${options[@]}" "$output/corpus/$target" > "$log" 2>&1
}

check_build() {
  [[ -x "$bridge" ]] || { echo 'Run eng/tests/fuzz.sh build first.' >&2; exit 2; }
}

check_target() {
  check_build
  "$plain/Vela.Fuzz" list | grep --quiet --line-regexp --fixed-strings -- "$1" || { echo "Unknown target '$1'." >&2; exit 2; }
}

prepare() {
  local target="$1" work="$output/work/$1"
  check_target "$target"
  rm -rf "$work" "$output/findings/$target"
  mkdir -p "$work/empty" "$work/tmp" "$output/findings/$target" "$output/corpus/$target"
  "$plain/Vela.Fuzz" "$target" seeds "$root" "$output/corpus/$target"
}

run() {
  local target="$1" seconds="$2" workers="${3:-1}" failed=0 worker pids=()
  [[ "$seconds" =~ ^[1-9][0-9]*$ && "$workers" =~ ^[1-9][0-9]*$ ]] || { echo 'SECONDS and WORKERS must be positive numbers.' >&2; exit 2; }
  prepare "$target" || return
  for ((worker = 1; worker <= workers; worker++)); do
    fuzz "$target" "$seconds" "$output/work/$target/$worker.log" &
    pids+=($!)
  done
  for ((worker = 1; worker <= workers; worker++)); do
    if ! wait "${pids[worker - 1]}"; then
      failed=1
      echo "$target: worker $worker failed:" >&2
      tail -n 60 "$output/work/$target/$worker.log" >&2
    fi
  done
  sed --quiet "s/^#.*DONE/$target: &/p" "$output/work/$target"/*.log
  if ((failed)); then
    echo "Run it again with: eng/tests/fuzz.sh replay $target artifacts/fuzz/findings/$target/*" >&2
  fi
  return "$failed"
}

# Runs each input in a new process with the limits of the fuzzer. The first seconds are for the start of .NET.
replay() {
  local target="$1" work="$output/work/replay" file failed=0
  shift
  check_target "$target"
  mkdir -p "$work/empty" "$work/tmp"
  for file; do
    file="$(realpath --canonicalize-existing "$file")" || exit 2
    if ! isolated "$work" timeout --kill-after=5 "$((input_seconds + 5))" "$plain/Vela.Fuzz" "$target" replay "$file"; then
      failed=1
      echo "defect $file" >&2
    fi
  done
  return "$failed"
}

run_all() {
  check_build
  "$plain/Vela.Fuzz" list | grep --invert-match '^planted-' | xargs --max-procs="$(nproc)" -I TARGET "${BASH_SOURCE[0]}" run TARGET "$1"
}

self_test() {
  check_build
  input_seconds=2
  local defect log
  for defect in crash hang memory stack; do
    log="$output/$defect.log"
    if run "planted-$defect" 120 > "$log" 2>&1; then
      cat "$log"
      echo "The fuzzer missed the planted $defect." >&2
      return 1
    fi
    # A failure for another reason, such as a missing library, leaves no input that starts with the magic word.
    if ! grep --quiet --recursive '^vela' "$output/findings/planted-$defect"; then
      cat "$log"
      echo "The run stopped before it reached the planted $defect." >&2
      return 1
    fi
    if replay "planted-$defect" "$output/findings/planted-$defect"/* >> "$log" 2>&1; then
      cat "$log"
      echo "The input of the planted $defect does not fail again." >&2
      return 1
    fi
    echo "Found and repeated the planted $defect."
  done
  if (replay planted-crash "$output/missing" > /dev/null 2>&1); then
    echo 'A replay of a missing file did not fail.' >&2
    return 1
  fi
}

case "${1:-}" in
  build) build ;;
  run) [[ $# -ge 3 ]] || { echo 'Usage: eng/tests/fuzz.sh run TARGET SECONDS [WORKERS]' >&2; exit 2; }; run "${@:2}" ;;
  run-all) [[ $# -eq 2 ]] || { echo 'Usage: eng/tests/fuzz.sh run-all SECONDS' >&2; exit 2; }; run_all "$2" ;;
  replay) [[ $# -ge 3 ]] || { echo 'Usage: eng/tests/fuzz.sh replay TARGET FILE...' >&2; exit 2; }; replay "${@:2}" ;;
  self-test) self_test ;;
  *) sed -n '2,12p' "${BASH_SOURCE[0]}" >&2; exit 2 ;;
esac
