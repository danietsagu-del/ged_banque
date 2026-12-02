#!/usr/bin/env bash
# Secret scan (plan 0.5). Fails when a known leaked credential appears in tracked files.
#
# The only tolerated location is the file listed in ALLOWED_FILES: since plan item 1.2 the leaked admin password
# only appears in Security/LeakedCredentials.cs, where it is known in order to be REFUSED (never accepted).
#
# The pattern is written with a character class so that this script does not match itself.
set -euo pipefail

PATTERN='Admin@2026[!]'
ALLOWED_FILES=(
  'ged_banque/Security/LeakedCredentials.cs'
)

exclude=()
for file in "${ALLOWED_FILES[@]}"; do
  exclude+=(":(exclude)${file}")
done

if hits=$(git grep -n -I -e "${PATTERN}" -- . "${exclude[@]}"); then
  echo "Leaked credential found outside the allowed files:" >&2
  echo "${hits}" >&2
  exit 1
fi

echo "Secret scan: no leaked credential outside the allowed files."
