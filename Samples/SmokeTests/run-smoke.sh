#!/usr/bin/env bash
set -euo pipefail

scriptDir="$(cd "$(dirname "$0")" && pwd)"
project="$scriptDir/SmokeTests.csproj"
framework="net10.0"
configuration="Release"
useLocalProjects="${PHOTINOX_USE_LOCAL_PROJECTS:-false}"

while [ "$#" -gt 0 ]; do
    case "$1" in
        -f|--framework)
            framework="${2:-}"
            shift 2
            ;;
        -c|--configuration)
            configuration="${2:-}"
            shift 2
            ;;
        --local|--use-local-projects)
            useLocalProjects="true"
            shift
            ;;
        *)
            echo "Unknown argument: $1" >&2
            echo "Usage: $0 [--framework net10.0] [--configuration Release] [--local]" >&2
            exit 2
            ;;
    esac
done

props=()
if [ "$useLocalProjects" = "true" ]; then
    props+=("-p:PhotinoX_UseLocalProjects=true")
fi

echo "Building $project ($configuration, $framework)..."
if ! dotnet build "$project" -c "$configuration" -f "$framework" "${props[@]+"${props[@]}"}"; then
    echo "[FAIL] build"
    echo "Smoke result: FAIL"
    exit 1
fi

failed=0

run_scenario() {
    local name="$1"
    shift

    echo ""
    echo "=== Scenario: $name ==="

    set +e
    output="$(dotnet run --no-build -c "$configuration" -f "$framework" --project "$project" -- "$@" 2>&1)"
    local exitCode=$?
    set -e

    printf '%s\n' "$output"

    local passCount
    local failCount
    local unexpectedCount
    passCount=$(printf '%s\n' "$output" | grep -cE '\] PASS ' || true)
    failCount=$(printf '%s\n' "$output" | grep -cE '\] FAIL ' || true)
    unexpectedCount=$(printf '%s\n' "$output" | grep -cE '\] (UNHANDLED:|UNOBSERVED TASK:|TIMEOUT )' || true)

    if [ "$exitCode" -eq 0 ] && [ "$failCount" -eq 0 ] && [ "$passCount" -gt 0 ] && [ "$unexpectedCount" -eq 0 ]; then
        echo "[PASS] scenario $name: exit=$exitCode, PASS=$passCount, FAIL=$failCount, unexpected=$unexpectedCount"
    else
        echo "[FAIL] scenario $name: exit=$exitCode, PASS=$passCount, FAIL=$failCount, unexpected=$unexpectedCount"
        failed=1
    fi
}

run_scenario "basic" "--scenario=basic"
run_scenario "async-dispose" "--scenario=async-dispose" "--dispose=async"
run_scenario "failing-component" "--scenario=failing-component"

if [ "$failed" -ne 0 ]; then
    echo "Smoke result: FAIL"
    exit 1
fi

echo "Smoke result: PASS"
exit 0
