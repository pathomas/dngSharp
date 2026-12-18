#!/usr/bin/env bash
# Extracts native dng_temperature's Robertson table and LegacyGetXY/LegacySetXY, verbatim,
# into native_cct.h (next to this script). Run from the repo root.
set -euo pipefail
SRC="dng_sdk_1_7_1/dng_sdk/source/dng_temperature.cpp"
OUT="$(dirname "$0")/native_cct.h"
line() { tr -d '\r' < "$SRC" | grep -n "$1" | head -1 | cut -d: -f1; }
TS=$(line "^static const real64 kTintScale")
ST=$(line "^struct ruvt")
TE=$(line "^static const ruvt kTempTable")
TEND=$(tr -d '\r' < "$SRC" | awk -v s="$TE" 'NR>s && /^\t};/ {print NR; exit}')
LG=$(line "dng_xy_coord LegacyGetXY")
LEND=$(line "dng_xy_coord PlanckReferenceXYForTemp")
{
  echo '#include <math.h>'
  echo '#include <stdio.h>'
  echo 'typedef double real64; typedef unsigned int uint32;'
  echo 'struct dng_xy_coord { real64 x, y; dng_xy_coord() : x(0), y(0) {} dng_xy_coord(real64 a, real64 b) : x(a), y(b) {} };'
  sed -n "${TS}p" "$SRC" | tr -d '\r'
  sed -n "${ST},${TEND}p" "$SRC" | tr -d '\r'
  sed -n "${LG},$((LEND-1))p" "$SRC" | tr -d '\r'
} > "$OUT"
sed -i 's/^\tdng_xy_coord LegacyGetXY/static dng_xy_coord LegacyGetXY/; s/^\tvoid LegacySetXY/static void LegacySetXY/' "$OUT"
echo "wrote $OUT"
