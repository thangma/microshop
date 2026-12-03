#!/usr/bin/env bash
# Gate runner and the authoritative definition of "done" (docs/TESTING.md).
#
#   ./scripts/verify.sh                 both gates, phase detected from docs/PLAN.md
#   ./scripts/verify.sh --gate A        static and in-process checks only
#   ./scripts/verify.sh --phase 3       pretend the plan is at phase 3
#
# Runs every check even when one fails, prints a summary, writes verify-status.json and
# exits non-zero if anything failed. Checks that cannot apply yet (no compose file before
# Phase 1, no runtime before Phase 1) are reported as skipped with a reason, never as pass.

set -uo pipefail

ROOT=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
cd "$ROOT" || exit 1

LOG_DIR="$ROOT/.verify"
STATUS_FILE="$ROOT/verify-status.json"
PLAN_FILE="$ROOT/docs/PLAN.md"
COMPOSE_FILE="$ROOT/deploy/docker-compose.yml"

GATE=""
PHASE=""

usage() {
    sed -n '2,11p' "${BASH_SOURCE[0]}" | sed 's/^# \{0,1\}//'
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --gate)
            [[ $# -ge 2 ]] || { echo "--gate needs A or B" >&2; exit 2; }
            GATE=$(printf '%s' "$2" | tr '[:lower:]' '[:upper:]')
            shift 2
            ;;
        --phase)
            [[ $# -ge 2 ]] || { echo "--phase needs a number" >&2; exit 2; }
            PHASE="$2"
            shift 2
            ;;
        -h|--help)
            usage
            exit 0
            ;;
        *)
            echo "unknown argument: $1" >&2
            usage >&2
            exit 2
            ;;
    esac
done

if [[ -n "$GATE" && "$GATE" != "A" && "$GATE" != "B" ]]; then
    echo "--gate accepts A or B, got '$GATE'" >&2
    exit 2
fi

if [[ -n "$PHASE" && ! "$PHASE" =~ ^[0-9]+$ ]]; then
    echo "--phase accepts a number, got '$PHASE'" >&2
    exit 2
fi

if [[ -z "$PHASE" ]]; then
    PHASE=$(grep -oE '^- \[x\] \*\*P[0-9]+\.' "$PLAN_FILE" 2>/dev/null |
        sed -E 's/.*P([0-9]+)\./\1/' | sort -n | tail -1)
    PHASE=${PHASE:-0}
    printf 'phase auto-detected from docs/PLAN.md: %s\n' "$PHASE"
fi

RUN_A=1
RUN_B=1
if [[ "$GATE" == "A" ]]; then RUN_B=0; fi
if [[ "$GATE" == "B" ]]; then RUN_A=0; fi

mkdir -p "$LOG_DIR"

A_FAILS=()
A_SKIPS=()
B_FAILS=()
B_SKIPS=()
B_APPLIED=1
STEPS=() # "<gate>|<step id>|<status>|<label>", so a run can be audited without the action logs

# --- helpers -----------------------------------------------------------------------------

run_step() { # run_step <gate> <id> <label> -- <command...>
    local gate=$1 id=$2 label=$3
    shift 3
    [[ "${1:-}" == "--" ]] && shift

    local log="$LOG_DIR/$id.log"
    printf '\n== [gate %s] %s\n' "$gate" "$label"

    if "$@" >"$log" 2>&1; then
        printf '   PASS\n'
        STEPS+=("$gate|$id|pass|$label")
        return 0
    fi

    STEPS+=("$gate|$id|fail|$label")
    printf '   FAIL  (log: .verify/%s.log)\n' "$id"
    tail -n 15 "$log" | sed 's/^/   | /'
    if [[ "$gate" == "A" ]]; then
        A_FAILS+=("$label")
    else
        B_FAILS+=("$label")
    fi
    return 1
}

skip_step() { # skip_step <gate> <label> <reason>
    local gate=$1 label=$2 reason=$3
    printf '\n== [gate %s] %s\n   SKIP  %s\n' "$gate" "$label" "$reason"
    STEPS+=("$gate||skip|$label: $reason")
    if [[ "$gate" == "A" ]]; then
        A_SKIPS+=("$label: $reason")
    else
        B_SKIPS+=("$label: $reason")
    fi
}

have_docker() { command -v docker >/dev/null 2>&1 && docker compose version >/dev/null 2>&1; }

gate_a_build() {
    dotnet restore Shop.sln &&
        dotnet build Shop.sln -warnaserror --no-restore
}

gate_a_format() {
    dotnet format Shop.sln --verify-no-changes --no-restore
}

gate_a_tests() {
    dotnet test Shop.sln --filter "Category!=E2E" --no-build
}

gate_a_banned_packages() {
    local banned='(MassTransit|MediatR|AutoMapper)'
    local hits=0

    while IFS= read -r line; do
        printf '%s\n' "$line"
        hits=1
    done < <(grep -rInE "(PackageVersion|PackageReference)[^>]*Include=\"$banned" \
        Directory.Packages.props src tests 2>/dev/null || true)

    # FluentAssertions is allowed below 8 and banned from 8 on.
    while IFS= read -r line; do
        if printf '%s\n' "$line" | grep -qE 'Version="?(8|9|[1-9][0-9])\.'; then
            printf '%s\n' "$line"
            hits=1
        fi
    done < <(grep -rInE '(PackageVersion|PackageReference)[^>]*Include="FluentAssertions"' \
        Directory.Packages.props src tests 2>/dev/null || true)

    if [[ $hits -ne 0 ]]; then
        printf 'banned package(s) above: CONVENTIONS section 2\n'
        return 1
    fi

    printf 'no banned package in Directory.Packages.props or any csproj\n'
}

gate_a_compose_config() {
    local -a profiles=(
        "core"
        "core --profile apps"
        "core --profile apps --profile search"
        "core --profile apps --profile search --profile ai"
        "core --profile apps --profile search --profile ai --profile obs"
    )
    local combination
    for combination in "${profiles[@]}"; do
        printf -- '-- profile combination: %s\n' "$combination"
        # shellcheck disable=SC2086 # the profile flags are intentionally split
        docker compose --env-file deploy/.env.example -f deploy/docker-compose.yml \
            --profile $combination config -q || return 1
    done
}

gate_a_no_tracked_env() {
    local tracked
    tracked=$(git ls-files | grep -E '(^|/)\.env$' || true)
    if [[ -n "$tracked" ]]; then
        printf 'tracked .env file(s):\n%s\n' "$tracked"
        return 1
    fi
    printf 'no .env file is tracked\n'
}

gate_a_agent_docs() {
    ./scripts/check-agent-docs.sh
}

# The storefront's own two commands, the same ones `web/storefront/README.md` (P9.2) names: lint over
# Next's rule set and a production build, which is also the type check.
gate_a_storefront() {
    local storefront=$ROOT/web/storefront

    [[ -d $storefront ]] || { echo 'web/storefront is missing' >&2; return 1; }
    command -v npm >/dev/null 2>&1 || { echo 'npm is not installed' >&2; return 1; }

    (cd "$storefront" && npm ci --no-audit --no-fund && npm run lint && npm run build && rm -rf .next)
}

# --- gate A ------------------------------------------------------------------------------

if [[ $RUN_A -eq 1 ]]; then
    printf '\n### Gate A - static and in-process (phase %s)\n' "$PHASE"

    run_step A a-build "A1 build (warnings are errors)" -- gate_a_build
    run_step A a-format "A2 format" -- gate_a_format
    run_step A a-tests "A3 unit, integration and architecture tests" -- gate_a_tests
    run_step A a-packages "A4 banned packages" -- gate_a_banned_packages

    if [[ ! -f "$COMPOSE_FILE" ]]; then
        skip_step A "A5 compose config" "deploy/docker-compose.yml does not exist yet (Phase 1)"
    elif ! have_docker; then
        A_SKIPS+=("A5 compose config: docker with the compose plugin is not installed")
        STEPS+=("A|a-compose|skip|A5 compose config: docker with the compose plugin is not installed")
        printf '\n== [gate A] A5 compose config\n   FAIL  docker with the compose plugin is not installed\n'
        A_FAILS+=("A5 compose config (docker missing)")
        STEPS+=("A|a-compose|fail|A5 compose config (docker missing)")
    else
        run_step A a-compose "A5 compose config for every profile combination" -- gate_a_compose_config
    fi

    run_step A a-env "A6 no tracked .env" -- gate_a_no_tracked_env
    run_step A a-agent-docs "A7 harness-neutral agent docs" -- gate_a_agent_docs

    if [[ $PHASE -ge 8 ]]; then
        run_step A a-storefront "A8 storefront lint and build" -- gate_a_storefront
    else
        skip_step A "A8 storefront lint and build" "web/storefront arrives in Phase 8"
    fi
fi

# --- gate B ------------------------------------------------------------------------------

profiles_for_phase() {
    case "$1" in
        0|1|2|3|4) printf 'core' ;;
        5) printf 'core --profile apps' ;;
        6) printf 'core --profile apps --profile search --profile ai' ;;
        *) printf 'core --profile apps --profile search --profile ai --profile obs' ;;
    esac
}

health_endpoints_for_phase() {
    # Application containers only exist once the `apps` profile starts (Phase 5). Until then the
    # Core host runs on the runner itself and B6 covers it.
    local phase=$1
    [[ $phase -ge 5 ]] && printf 'core:5100\npayment:5103\ngateway:8080\nbff-web:5101\nbff-mobile:5102\n'
    [[ $phase -ge 6 ]] && printf 'search:5104\nreco:5105\n'
    return 0
}

gate_b_up() {
    local profiles
    profiles=$(profiles_for_phase "$PHASE")
    # shellcheck disable=SC2086 # intentional word splitting of the profile flags
    docker compose -f deploy/docker-compose.yml --profile $profiles up -d --wait --build || return 1

    # The images are built; the layer cache behind them is not needed again in this run and is worth
    # gigabytes. On the CI runner that difference is the space between "the stack runs" and a full
    # disk, which reads as unrelated failures: Postgres refusing to migrate, Loki's ingester dying.
    if [[ -n "${CI:-}" ]] && have_docker; then
        docker builder prune -af >/dev/null 2>&1 || true
    fi
}

gate_b_health() {
    local entry name port attempt code body
    while IFS= read -r entry; do
        name=${entry%%:*}
        port=${entry##*:}
        printf -- '-- %s /health/ready on :%s\n' "$name" "$port"

        # Readiness is required; instant readiness is not. A container that restarted - search reindexes
        # on startup and a GC spike against a tight memory limit reads as a restart - answers this a
        # minute later, which `up --wait` in B1 already treats as normal. A service that never comes
        # back still fails, and now says what it answered and what it logged.
        code=000 attempt=30
        while :; do
            code=$(curl -sS -m 10 -o "${TMPDIR:-/tmp}/shop-health-body" -w '%{http_code}' \
                "http://localhost:$port/health/ready" 2>/dev/null) || code=000
            [[ $code == 200 ]] && break
            attempt=$((attempt - 1))
            [[ $attempt -eq 0 ]] && break
            sleep 3
        done

        if [[ $code != 200 ]]; then
            body=$(head -c 300 "${TMPDIR:-/tmp}/shop-health-body" 2>/dev/null | tr '\n' ' ')
            printf '   %s answered %s for 90 s: %s\n' "$name" "$code" "$body"
            printf '   last lines of %s:\n' "$name"
            docker compose -f deploy/docker-compose.yml \
                --profile core --profile apps --profile search --profile ai --profile obs \
                logs --no-color --tail=20 "$name" 2>&1 | sed 's/^/   /'
            return 1
        fi
    done < <(health_endpoints_for_phase "$PHASE")
}

dev_env_value() { # dev_env_value <KEY>: the environment wins, then deploy/.env
    local key=$1 value=${!1:-}
    if [[ -n "$value" ]]; then
        printf '%s' "$value"
        return 0
    fi
    if [[ -f "$ROOT/deploy/.env" ]]; then
        # deploy/.env is read, never sourced: values contain ';' and would run as commands.
        sed -n "s/^${key}=//p" "$ROOT/deploy/.env" | tail -1
    fi
}

gate_b_no_dead_letters() {
    local user secret
    user=$(dev_env_value RABBIT_USER)
    [[ -n "$user" ]] || user=$(dev_env_value RABBITMQ_DEFAULT_USER)
    secret=$(dev_env_value RABBIT_PASSWORD)
    [[ -n "$secret" ]] || secret=$(dev_env_value RABBITMQ_DEFAULT_PASS)

    if [[ -z "$user" || -z "$secret" ]]; then
        printf 'broker credentials missing: set RABBIT_USER and RABBIT_PASSWORD, or create deploy/.env from deploy/.env.example\n'
        return 1
    fi

    local queues
    queues=$(curl -fsS -u "$user:$secret" "http://localhost:15672/api/queues") || return 1

    # A queue is a dead-letter queue by its name, and it is a problem only while it still holds
    # messages (docs/TESTING.md section 2). Matching the raw JSON is not enough: every queue
    # arguments block carries x-dead-letter-exchange, which is a declaration, not a message.
    printf '%s' "$queues" | python3 -c '
import json, re, sys

suffix = re.compile(r"(_error|\.error|_dead|\.dlq|dead-letter)$", re.IGNORECASE)
offenders = []
seen = []
for queue in json.load(sys.stdin):
    name = queue.get("name", "")
    if not suffix.search(name):
        continue
    messages = queue.get("messages", 0) or 0
    seen.append("%s holds %d message(s)" % (name, messages))
    if messages > 0:
        offenders.append(name)

if not seen:
    print("no dead-letter queue exists: no application has started, or the policy that declares one is gone")
    raise SystemExit(1)

print("dead-letter queues: %s" % ", ".join(seen))
if offenders:
    print("drain or replay these before closing the gate: %s" % ", ".join(offenders))
    raise SystemExit(1)
'
    # And the way out has to work, not just exist: the replay script reads the queue it names.
    printf -- '-- ./scripts/replay-dead-letter.sh (dry run)\n'
    ./scripts/replay-dead-letter.sh || return 1
}

if [[ $RUN_A -eq 0 && $RUN_B -eq 0 ]]; then
    printf 'nothing to run\n' >&2
    exit 2
fi

if [[ $RUN_B -eq 0 ]]; then
    B_APPLIED=0
elif [[ "$PHASE" -lt 1 ]]; then
    B_APPLIED=0
    printf '\n### Gate B - runtime\n'
    printf '   SKIP  there is no infrastructure before Phase 1, so Gate B is not applicable at phase %s\n' "$PHASE"
elif [[ ! -f "$COMPOSE_FILE" ]]; then
    B_APPLIED=0
    printf '\n### Gate B - runtime\n'
    printf '   SKIP  deploy/docker-compose.yml does not exist yet (Phase 1)\n'
elif ! have_docker; then
    printf '\n### Gate B - runtime\n'
    B_FAILS+=("B1 runtime: docker with the compose plugin is not installed")
    STEPS+=("B|b-up|fail|B1 runtime: docker with the compose plugin is not installed")
    printf '   FAIL  docker with the compose plugin is not installed\n'
else
    printf '\n### Gate B - runtime (phase %s)\n' "$PHASE"
    run_step B b-up "B1 compose up --wait for the profiles of phase $PHASE" -- gate_b_up

    if [[ -n "$(health_endpoints_for_phase "$PHASE")" ]]; then
        run_step B b-health "B2 /health/ready on every app of phase $PHASE" -- gate_b_health
    else
        skip_step B "B2 /health/ready on every app of phase $PHASE" \
            "no app containers before Phase 5; B6 checks the Core host directly"
    fi
    run_step B b-db "B3 database boundaries (scenario S10)" -- ./scripts/check-db-boundaries.sh
    run_step B b-identity "B4 identity: realm, tokens, roles, audience" -- ./scripts/check-keycloak.sh
    run_step B b-broker "B5 broker: vhost shop, credentials, management UI" -- ./scripts/check-rabbitmq.sh

    if [[ "$PHASE" -ge 2 ]]; then
        run_step B b-core-host "B6 core host: migrate and health endpoints" -- ./scripts/check-core-host.sh
    else
        skip_step B "B6 core host: migrate and health endpoints" "the Core host arrives in Phase 2"
    fi

    run_step B b-deadletters "B7 no dead-letter queue left over" -- gate_b_no_dead_letters

    if [[ "$PHASE" -ge 5 ]]; then
        run_step B b-smoke "B8 end-to-end smoke" -- ./scripts/smoke.sh
    else
        skip_step B "B8 end-to-end smoke" "smoke starts in Phase 5"
    fi

    if [[ "$PHASE" -ge 7 ]]; then
        # B9 runs after the smoke test on purpose: traces and metrics only exist once something has
        # been asked of the stack.
        run_step B b-obs "B9 observability: collector, backends, datasources, traces and logs" -- ./scripts/check-observability.sh
    else
        skip_step B "B9 observability" "the obs profile arrives in Phase 7"
    fi

    if [[ "$PHASE" -ge 8 ]]; then
        # B10 is a browser, not curl: the storefront is only proved by using it the way a customer
        # does - Keycloak's own login form, the cart, the checkout, and the order that settles.
        run_step B b-storefront "B10 storefront end-to-end (alice buys a coffee)" -- ./scripts/check-storefront-e2e.sh
    else
        skip_step B "B10 storefront end-to-end" "the storefront arrives in Phase 8"
    fi
fi

# --- results -----------------------------------------------------------------------------

json_array() {
    local first=1 item
    printf '['
    for item in "$@"; do
        (( first )) || printf ', '
        first=0
        printf '"%s"' "$(printf '%s' "$item" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g')"
    done
    printf ']'
}

A_PASSED=false
[[ ${#A_FAILS[@]} -eq 0 ]] && A_PASSED=true
B_PASSED=false
[[ ${#B_FAILS[@]} -eq 0 ]] && B_PASSED=true

VERDICT=fail
if [[ "$A_PASSED" == true ]] && { [[ "$B_PASSED" == true ]] || [[ $B_APPLIED -eq 0 ]]; }; then
    VERDICT=pass
fi

{
    printf '{\n'
    printf '  "timestamp": "%s",\n' "$(date -u +%Y-%m-%dT%H:%M:%SZ)"
    printf '  "phase": %s,\n' "$PHASE"
    printf '  "gateA": { "passed": %s, "failures": %s, "skippedChecks": %s },\n' \
        "$A_PASSED" "$(json_array "${A_FAILS[@]}")" "$(json_array "${A_SKIPS[@]}")"
    printf '  "gateB": { "applied": %s, "passed": %s, "failures": %s, "skippedChecks": %s },\n' \
        "$([[ $B_APPLIED -eq 1 ]] && echo true || echo false)" \
        "$B_PASSED" "$(json_array "${B_FAILS[@]}")" "$(json_array "${B_SKIPS[@]}")"
    printf '  "steps": ['
    first=1
    for step in "${STEPS[@]}"; do
        (( first )) || printf ', '
        first=0
        printf '{"gate": "%s", "id": "%s", "status": "%s", "label": "%s"}' \
            "${step%%|*}" \
            "$(printf '%s' "${step#*|}" | cut -d'|' -f1)" \
            "$(printf '%s' "${step#*|*|}" | cut -d'|' -f1)" \
            "$(printf '%s' "${step#*|*|*|}" | sed -e 's/\\/\\\\/g' -e 's/"/\\"/g')"
    done
    printf '],\n'
    printf '  "verdict": "%s"\n' "$VERDICT"
    printf '}\n'
} >"$STATUS_FILE"

printf '\n### Summary\n'
printf 'gate A: %s\n' "$A_PASSED"
printf 'gate B: %s%s\n' "$B_PASSED" "$([[ $B_APPLIED -eq 0 ]] && echo ' (not applicable)')"
printf 'verdict: %s\n' "$VERDICT"
printf '\nsteps:'
for step in "${STEPS[@]}"; do
    printf '\n  %-4s %-4s %s' "${step%%|*}" "$(printf '%s' "${step#*|*|}" | cut -d'|' -f1)" \
        "${step#*|*|*|}"
done
printf '\n'
printf 'status written to verify-status.json, logs in .verify/\n'

[[ "$VERDICT" == pass ]] || exit 1
exit 0
