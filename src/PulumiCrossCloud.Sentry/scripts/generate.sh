#!/usr/bin/env bash
set -euo pipefail

project_dir="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
exec bash "$project_dir/../../scripts/generate-terraform-sdk.sh" "$project_dir" jianyuan/sentry 0.18.0
