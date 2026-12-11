#!/usr/bin/env bash
# Deletes package versions from GitHub Packages, which has no unlist: a deleted version cannot be restored, its number
# cannot be pushed again, and a restore that pinned it fails from then on.
#
#   unlist-packages.sh <version>                 every package of the family at that version
#   unlist-packages.sh <id>@<version> [...]      the named versions only
#
# Env: GH_TOKEN   a token that deletes the organization's package versions (the workflow's, with packages: write)
set -euo pipefail

[ "$#" -gt 0 ] || { echo "usage: unlist-packages.sh <version> | <id>@<version> [...]" >&2; exit 2; }
: "${GH_TOKEN:?GH_TOKEN is not set}"

org=${GITHUB_REPOSITORY_OWNER:-wod-sdk-beta}
version_pattern='^[0-9]+\.[0-9]+\.[0-9]+(-[0-9A-Za-z.]+)?$'
id_pattern='^[A-Za-z0-9_.-]+$'

targets=()
if [ "$#" -eq 1 ] && [[ "$1" =~ $version_pattern ]]; then
  # The eight published ids, as verify-published-packages.sh lists them.
  for id in WoD.Sdk.Beta.Be WoD.Sdk.Beta.Be.Abstractions WoD.Sdk.Beta.Be.Data.Abstractions \
    WoD.Sdk.Beta.Be.Data.Migrations.Cli WoD.Sdk.Beta.Be.Testing WoD.Sdk.Beta.Be.Testing.Data \
    WoD.Sdk.Beta.Be.Testing.Integrations WoD.Sdk.Beta.Be.Testing.Messaging; do
    targets+=("$id@$1")
  done
else
  for target in "$@"; do
    id=${target%@*} version=${target#*@}
    if [ "$id" = "$target" ] || ! [[ "$id" =~ $id_pattern ]] || ! [[ "$version" =~ $version_pattern ]]; then
      echo "::error::'$target' is neither a version nor <id>@<version>" >&2
      exit 2
    fi
    targets+=("$target")
  done
fi

failed=0
for target in "${targets[@]}"; do
  id=${target%@*} version=${target#*@}
  # A version never published is skipped, so a family-wide delete tolerates a package added later.
  version_id=$(gh api "/orgs/$org/packages/nuget/$id/versions?per_page=100" --paginate \
    --jq ".[] | select(.name == \"$version\") | .id" 2> /dev/null || true)
  if [ -z "$version_id" ]; then
    echo "skipped: $id $version is not published"
    continue
  fi
  if gh api -X DELETE "/orgs/$org/packages/nuget/$id/versions/$version_id" > /dev/null; then
    echo "deleted: $id $version"
  else
    echo "::error::could not delete $id $version" >&2
    failed=1
  fi
done
exit "$failed"
