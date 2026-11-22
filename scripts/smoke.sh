#!/usr/bin/env bash
# End-to-end smoke test. Requires: dotnet build already done, curl.
set -u
export DOTNET_ROOT=${DOTNET_ROOT:-/opt/dotnet} PATH=$PATH:/opt/dotnet DOTNET_CLI_TELEMETRY_OPTOUT=1
ROOT=$(cd "$(dirname "$0")/.." && pwd)
DLL=$(ls "$ROOT"/SymlinkManager/bin/*/net10.0/SymlinkManager.dll 2>/dev/null | head -1)
[ -n "$DLL" ] || { echo "build first: dotnet build"; exit 2; }

TMP=$(mktemp -d)
PID=
cleanup() { [ -n "$PID" ] && kill "$PID" 2>/dev/null && wait "$PID" 2>/dev/null; rm -rf "$TMP"; }
trap cleanup EXIT
SRC=$TMP/data/source LIB=$TMP/data/library
mkdir -p "$SRC/dir" "$LIB/sub"
echo hello > "$SRC/dir/file.txt"; echo two > "$SRC/dir/other.txt"

PORT=$((20000 + RANDOM % 20000))
BASE=http://127.0.0.1:$PORT
DATA_DIR=$TMP/config SOURCE_DIR=$SRC LIBRARY_DIR=$LIB ASPNETCORE_URLS=$BASE dotnet "$DLL" >"$TMP/app.log" 2>&1 &
PID=$!
for _ in $(seq 60); do curl -sf "$BASE/api/auth/status" >/dev/null 2>&1 && break; sleep 0.5; done
curl -sf "$BASE/api/auth/status" >/dev/null || { echo "app did not start"; cat "$TMP/app.log"; exit 1; }

FAIL=0

# Authentication: the API is locked until the first-run account is created.
CODE=$(grep -o 'Setup code: [A-Z0-9-]*' "$TMP/app.log" | awk '{print $3}')
[ -n "$CODE" ] || { echo "FAIL no setup code in log"; cat "$TMP/app.log"; exit 1; }
[ "$(curl -s -o /dev/null -w '%{http_code}' "$BASE/api/config")" = 401 ] && echo "ok   api locked before sign-in" || { echo "FAIL api not locked"; FAIL=1; }
curl -s -o /dev/null -c "$TMP/jar" -X POST -H 'Content-Type: application/json' \
  -d "{\"username\":\"admin\",\"password\":\"smoke-test-pw\",\"code\":\"$CODE\"}" "$BASE/api/auth/setup"
[ -s "$TMP/jar" ] && echo "ok   setup created account and session" || { echo "FAIL setup"; FAIL=1; }
BODY=
# check <desc> <expected status> <method> <path> [json]
check() {
  local desc=$1 want=$2 m=$3 p=$4 d=${5:-} code
  if [ -n "$d" ]; then code=$(curl -s -b "$TMP/jar" -o "$TMP/body" -w '%{http_code}' -X "$m" -H 'Content-Type: application/json' -d "$d" "$BASE$p")
  else code=$(curl -s -b "$TMP/jar" -o "$TMP/body" -w '%{http_code}' -X "$m" "$BASE$p"); fi
  BODY=$(cat "$TMP/body")
  if [ "$code" = "$want" ]; then echo "ok   $desc"; else echo "FAIL $desc (got $code, want $want): $BODY"; FAIL=1; fi
}
has() { case $BODY in *"$1"*) echo "ok   body has $1";; *) echo "FAIL body lacks $1: $BODY"; FAIL=1;; esac; }

check "create link" 201 POST /api/links '{"sourcePath":"dir/file.txt","libraryDir":"sub","name":"lnk"}'
[ "$(readlink "$LIB/sub/lnk")" = "../../source/dir/file.txt" ] && echo "ok   relative target" || { echo "FAIL target: $(readlink "$LIB/sub/lnk")"; FAIL=1; }
check "second link to same file" 201 POST /api/links '{"sourcePath":"dir/file.txt","libraryDir":"","name":"top"}'
check "duplicate -> 409" 409 POST /api/links '{"sourcePath":"dir/other.txt","libraryDir":"sub","name":"lnk"}'
check "traversal in name -> 400" 400 POST /api/links '{"sourcePath":"dir/file.txt","libraryDir":"sub","name":"../x"}'
check "slash in name -> 400" 400 POST /api/links '{"sourcePath":"dir/file.txt","libraryDir":"sub","name":"a/b"}'
check "traversal in sourcePath -> 400" 400 POST /api/links '{"sourcePath":"../x","libraryDir":"sub","name":"n"}'
check "traversal in list -> 400" 400 GET '/api/source/list?path=../..'
check "malformed JSON -> 400" 400 POST /api/links '{bad'
has '"error"'
check "list source" 200 GET '/api/source/list?path=dir'
has '"linkCount":2'
check "list library" 200 GET '/api/library/list?path=sub'
has '"exists":true'; has '"path":"dir/file.txt"'
check "api/links" 200 GET '/api/links?sourcePath=dir&libraryPath=sub'
has '"libraryPath":"sub/lnk"'
check "api/source/links" 200 GET '/api/source/links?path=dir/file.txt'
has '"libraryPath":"top"'; has '"libraryPath":"sub/lnk"'

check "replace" 200 POST /api/links/replace '{"libraryPath":"sub/lnk"}'
[ -f "$LIB/sub/lnk" ] && [ ! -L "$LIB/sub/lnk" ] && [ "$(cat "$LIB/sub/lnk")" = hello ] && echo "ok   file moved" || { echo "FAIL file not moved"; FAIL=1; }
[ ! -e "$SRC/dir/file.txt" ] && echo "ok   source gone" || { echo "FAIL source remains"; FAIL=1; }
[ "$(readlink "$LIB/top")" = "sub/lnk" ] && echo "ok   other link re-pointed" || { echo "FAIL repoint: $(readlink "$LIB/top")"; FAIL=1; }
[ "$(cat "$LIB/top")" = hello ] && echo "ok   re-pointed link resolves" || { echo "FAIL resolve"; FAIL=1; }
check "replace non-symlink -> 400" 400 POST /api/links/replace '{"libraryPath":"sub/lnk"}'

if [ $FAIL = 0 ]; then echo "SMOKE PASSED"; else echo "SMOKE FAILED"; cat "$TMP/app.log" | tail -20; fi
exit $FAIL
