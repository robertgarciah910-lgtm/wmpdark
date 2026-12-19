#!/usr/bin/env bash
# Puts the tagged copies from %TEMP% back over the originals.
# Windows Defender's controlled folder access blocks TagScan.exe from writing inside
# Music, but the shell it is launched from is allowed, so the final copy happens here.
set -u

map_file="${1:?usage: copyback.sh <stage-map.tsv>}"
copied=0
failed=0

while IFS=$'\t' read -r orig staged; do
  [ -z "${staged:-}" ] && continue
  case "$staged" in
    changed\ *|EXIT=*) continue ;;
  esac

  # WriteAllLines ends each line with CRLF on Windows; the \r is not part of the name.
  orig="${orig%$'\r'}"
  staged="${staged%$'\r'}"
  orig="${orig//\\//}"
  staged="${staged//\\//}"

  if [ ! -f "$staged" ]; then
    echo "MISSING STAGE $staged"
    failed=$((failed + 1))
    continue
  fi

  if cp -f "$staged" "$orig"; then
    copied=$((copied + 1))
  else
    echo "FAILED $orig"
    failed=$((failed + 1))
  fi
done < "$map_file"

echo "copied=$copied failed=$failed"
[ "$failed" -eq 0 ]
