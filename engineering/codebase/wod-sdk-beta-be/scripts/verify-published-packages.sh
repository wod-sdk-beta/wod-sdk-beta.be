#!/usr/bin/env bash
# GitHub Packages propagation has one family-wide deadline; confirmed packages leave the poll.
#
#   verify-published-packages.sh VERSION [TIMEOUT_SECONDS] [POLL_SECONDS]
#
# Env: GH_TOKEN   a token that reads the organization's packages (the workflow's, with packages: write)
set -euo pipefail

VERSION=${1:?usage: verify-published-packages.sh VERSION [TIMEOUT_SECONDS] [POLL_SECONDS]}
TIMEOUT_SECONDS=${2:-300}
POLL_SECONDS=${3:-15}
if [[ ! "$VERSION" =~ ^[0-9]+\.[0-9]+\.[0-9]+-beta$ ]] ||
   [[ ! "$TIMEOUT_SECONDS" =~ ^[1-9][0-9]*$ ]] ||
   [[ ! "$POLL_SECONDS" =~ ^[1-9][0-9]*$ ]]; then
  echo 'Expected a beta version and positive integer timeout/poll seconds.' >&2
  exit 2
fi

ORG=${GITHUB_REPOSITORY_OWNER:-wod-sdk-beta}
PENDING=(
  WoD.Sdk.Beta.Be
  WoD.Sdk.Beta.Be.Abstractions
  WoD.Sdk.Beta.Be.Data.Abstractions
  WoD.Sdk.Beta.Be.Data.Migrations.Cli
  WoD.Sdk.Beta.Be.Testing
  WoD.Sdk.Beta.Be.Testing.Data
  WoD.Sdk.Beta.Be.Testing.Integrations
  WoD.Sdk.Beta.Be.Testing.Messaging
)
DEADLINE=$((SECONDS + TIMEOUT_SECONDS))

while ((${#PENDING[@]} > 0 && SECONDS < DEADLINE)); do
  MISSING=()
  for ID in "${PENDING[@]}"; do
    if ((DEADLINE - SECONDS <= 0)); then
      MISSING+=("$ID")
      continue
    fi
    # A package with no version yet answers 404, and a transport failure exits non-zero: both count as missing.
    GH_STATUS=0
    NAMES=$(gh api "/orgs/$ORG/packages/nuget/$ID/versions?per_page=100" --jq '.[].name' 2>/dev/null) || GH_STATUS=$?
    if ((GH_STATUS == 0)) && grep -qxF "$VERSION" <<< "$NAMES"; then
      printf 'Available: %s %s\n' "$ID" "$VERSION"
    else
      printf 'Unavailable: %s %s (gh %s)\n' "$ID" "$VERSION" "$GH_STATUS"
      MISSING+=("$ID")
    fi
  done

  # Bash 3 treats an empty array expansion as unset with nounset enabled.
  if ((${#MISSING[@]} == 0)); then
    printf 'Verified all eight published packages at %s.\n' "$VERSION"
    exit 0
  fi
  PENDING=("${MISSING[@]}")
  printf 'Pending packages: %s\n' "${PENDING[*]}"
  REMAINING=$((DEADLINE - SECONDS))
  if ((REMAINING > 0)); then
    sleep "$((REMAINING < POLL_SECONDS ? REMAINING : POLL_SECONDS))"
  fi
done

printf 'Publication verification timed out after %ss for %s.\n' "$TIMEOUT_SECONDS" "$VERSION" >&2
printf 'Unverified: %s\n' "${PENDING[@]}" >&2
echo 'Packages may already be published; rerun this verifier before triggering another release.' >&2
exit 1
