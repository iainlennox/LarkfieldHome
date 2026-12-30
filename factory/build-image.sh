#!/usr/bin/env bash
# Builds the sandbox image: .NET, this repository's packages, and Noah from its committed source.
# Run it again when a package reference changes or to update Noah.
set -euo pipefail
noah="${1:?Usage: factory/build-image.sh <path to the Noah repository>}"
root="$(git -C "$(dirname "$0")" rev-parse --show-toplevel)"
context="$(mktemp -d)"
trap 'rm -rf "$context"' EXIT
git clone -q "$noah" "$context/noah-src"
dotnet publish "$context/noah-src/src/Noah.Cli" -c Release -r linux-x64 --self-contained -o "$context/noah" -v q --nologo
rm -rf "$context/noah-src"
mkdir "$context/source"
git -C "$root" archive main | tar x -C "$context/source"
podman build -t localhost/larkfield-builder -f "$root/factory/Containerfile" "$context"
