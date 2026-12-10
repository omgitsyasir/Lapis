#!/usr/bin/env bash
# Runs one test project for ci-tests.yml with hang detection, and turns a hang into an annotation.
#
#   bash .github/scripts/run-tests.sh <project.csproj> <results-name> [extra dotnet test args...]
#
# --blame-hang aborts the run when one test runs longer than HANG_TIMEOUT (default 30s) and prints the tests
# that never finished (from the blame sequence file); those become an ::error annotation, as job logs need
# signing in to read.
set -uo pipefail

PROJECT="$1"; NAME="$2"; shift 2
RESULTS="${RESULTS_DIR:-test-results}"
LOG="$RESULTS/$NAME.log"
mkdir -p "$RESULTS"

dotnet test "$PROJECT" \
  --blame-hang --blame-hang-timeout "${HANG_TIMEOUT:-30s}" --blame-hang-dump-type none \
  --logger "trx;LogFileName=$NAME.trx" --results-directory "$RESULTS" \
  "$@" 2>&1 | tee "$LOG"
STATUS=${PIPESTATUS[0]}

if [ "$STATUS" -ne 0 ]; then
  # The blame collector's report: the timeout line and the tests that were running when it fired
  HANG=$(grep -iE -A12 "blame|were running|test host process crashed|aborted" "$LOG" | grep -vE "^\s*$" | head -n 25)
  if [ -n "$HANG" ]; then
    # The blame collector's sequence file marks the tests that never finished
    STUCK=$(find "$RESULTS" -name 'Sequence_*.xml' -exec grep -h 'Completed="False"' {} + 2>/dev/null \
      | sed -n 's/.* Name="\([^"]*\)".*/\1/p' | sort -u | paste -sd ' ' -)
    TITLE=$(printf '%s hung in %s' "$NAME" "${STUCK:-an unknown test}" | cut -c1-200 | sed -e 's/%/%25/g;s/:/%3A/g;s/,/%2C/g')
    echo "::error title=$TITLE::$(printf 'Unfinished: %s\n%s' "${STUCK:-none recorded}" "$HANG" | sed -e 's/%/%25/g' | sed -e ':a;N;$!ba;s/\n/%0A/g')"
  fi
fi
exit "$STATUS"
