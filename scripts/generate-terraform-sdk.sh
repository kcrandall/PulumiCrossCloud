#!/usr/bin/env bash
set -euo pipefail

# Generate the native SDK in isolation so a failed generation preserves the current SDK.
project_dir="$1"
source_address="$2"
provider_version="$3"
provider_name="${source_address##*/}"
sdk_dir="$project_dir/Generated/$provider_name"
staging_dir="$(mktemp -d)"
trap 'rm -rf "$staging_dir"' EXIT
pulumi package gen-sdk terraform-provider@1.1.4 --language dotnet --local \
    --out "$staging_dir" -- "registry.opentofu.org/$source_address" "$provider_version"

sdk="$staging_dir/dotnet"
# Keep the repository's framework, package dependencies and SourceLink configuration.
projects=("$sdk_dir"/*.csproj)
project="${projects[0]}"
sed -E "s|<Version>[^<]+</Version>|<Version>$provider_version</Version>|" \
    "$project" > "$sdk/${project##*/}"

# Preserve the public C# aliases for schema fields named after their enclosing resource.
case "$provider_name" in
    fly) perl -pi -e 's/public Output<string> Token \{/public Output<string> TokenValue {/; s/public Input<string>\? Token\b/public Input<string>? TokenValue/' "$sdk/Token.cs" ;;
    sentry) perl -pi -e 's/public Output<string> Plugin \{/public Output<string> PluginValue {/' "$sdk/Plugin.cs" ;;
    posthog) find "$sdk" -name 'LogsAlert*.cs' -exec perl -pi -e 's/[ \t]+$//' {} + ;;
    neon)
        perl -pi -e 's/public Output<string> JwksUrl \{/public Output<string> Url {/' "$sdk/JwksUrl.cs"
        find "$sdk" -name '*.cs' -exec perl -pi -e 's/[ \t]+$//' {} +
        rm -f "$sdk/.gitattributes" "$sdk/.gitignore"
        ;;
esac
rsync -a --delete --exclude bin --exclude obj "$sdk/" "$sdk_dir/"
