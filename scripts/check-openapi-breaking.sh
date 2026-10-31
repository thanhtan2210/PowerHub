#!/usr/bin/env bash
# Fails when contracts/openapi breaks a client of the given base ref. A new contract has nothing to break.
set -euo pipefail

base_ref="${1:?usage: check-openapi-breaking.sh <base-ref>}"
image="tufin/oasdiff:v1.35.0@sha256:82b1840a77335562bb11ce95f77ad31745a0c6f3a770929333ed1c5ef466e400"

cd "$(git rev-parse --show-toplevel)"
work="artifacts/openapi-base"
rm -rf "$work"
mkdir -p "$work"
trap 'rm -rf "$work"' EXIT

status=0
for contract in contracts/openapi/*.json; do
  name="$(basename "$contract")"
  if ! git show "$base_ref:$contract" > "$work/$name" 2>/dev/null; then
    echo "$name: not in $base_ref, nothing to compare"
    continue
  fi
  echo "$name: comparing with $base_ref"
  MSYS_NO_PATHCONV=1 docker run --rm -v "$(pwd -W 2>/dev/null || pwd):/repo" -w /repo "$image" \
    breaking --fail-on ERR "$work/$name" "$contract" || status=1
done
exit "$status"
