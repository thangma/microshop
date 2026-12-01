#!/usr/bin/env bash
# End-to-end smoke test. Placeholder until Phase 5.
#
# Replaced by P5.4 with the scenario in docs/TESTING.md section 6: token for alice and
# admin, create a product, cart, discount, checkout, poll the order to Confirmed, then
# repeat with the payment mock in `fail` mode and expect Cancelled.
#
# Until then this exits 0 on purpose so Gate B stays meaningful for the infra phases, and
# says so loudly in the gate log.

set -euo pipefail

printf 'smoke.sh: not implemented before Phase 5 (docs/PLAN.md P5.4)\n'
printf 'covered so far by the unit, integration and architecture tests in Gate A\n'
exit 0
