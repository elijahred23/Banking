# Hands-free banking lab implementation plan

## Target experience

Start the lab once, select **Run automatically**, and watch participating banks make, review, exchange, settle and reconcile payments without switching personas. Save the profile so subsequent launches resume automatically. Offer **Run one day** for a bounded demonstration and **Continuous** for repeated days. Both use fictional data and simulated rail rules.

A successful day can include rejections, returns and outstanding investigations. Every item should have an outcome or a visible reason it is waiting. One unresolved case should never stall unrelated work.

## What to reuse

- Banking.WireTrafficSimulator already generates domestic Fedwire payments and releases them on a later tick. Preserve its $250 cap and five outstanding wires per originating bank.
- Banking.AchTrafficSimulator already creates and approves payroll, supplier and utility runs. Preserve eligibility, exposure and liquidity checks. Effective dates depend on the shared lab clock.
- Both generators exclude human-created work. Keep that default. Extend the studios' day phases, incident director and operations inbox so they can run unattended.
- NetworkController currently provisions banks. Rail simulators already handle network responses. Keep bank administration separate from payment acceptance.
- OperationsController advances time, manages cases and replays dead letters. Updating a case alone does not resolve the underlying payment.

## Controls and authority

Ship disabled on existing installations. Provide a saved **Full lab** preset covering all five roles across selected banks. Network setup requires NetworkOperator authority. Each bank must grant its own role permissions through an authorized setup action. A preset combines existing grants and shows missing ones before starting. Recheck grants at execution time. Never sign in as a human or use an all-permissions bot.

Allow each role to run in Manual, Suggest or Automatic mode. Suggest records a proposed action without changing the item. Configure rails, scenarios, pace, daily count and value limits, maximum pending work, retry limits and clock horizon. Offer an explicit per-bank option to process newly submitted human work through the same rules. Exclude drafts, existing backlog and manual takeovers unless explicitly enrolled. Never approve an actor's own work.

Provide pause, resume, stop generation and drain, and emergency stop. Pause blocks new automation decisions. Emergency stop also disables automatic restart. Already committed outbox messages and ordinary settlement workers continue. Show this distinction in the UI. Taking ownership of an item invalidates pending bot decisions.

## Role playbook

| Actor | Trigger and action | When it cannot proceed |
| --- | --- | --- |
| Maker | On a scheduled slot, choose eligible accounts and a scenario using a saved seed. Submit through normal validation with a unique customer reference. | Record the failed constraint and skip or defer the slot. Never invent liquidity. |
| Approver | On a later tick, independently verify origin, maker identity, pending state, policy limits and current eligibility. Approve or reject with a reason through the normal release command. | Defer transient conditions. Leave unauthorized or ambiguous items untouched and explain why. |
| Compliance | For a screening hold, evaluate a versioned fictional scenario against recorded evidence. Clear a known false positive or reject a confirmed simulated match through DecideCompliance's underlying workflow. | Keep unknown cases on hold and open one linked investigation. Include deterministic clear and reject fixtures for unattended runs. |
| Network operator | At startup, compare an approved fictional bank roster with the network. Provision missing participants once through the existing provisioning workflow and verify routing readiness. | Flag conflicting identifiers or incomplete setup. Skip affected routes and continue healthy ones. Never overwrite existing banks. |
| Operations | Advance phases, process eligible incoming items, monitor deadlines, investigate mismatches, retry known transient failures and reconcile outcomes. Close linked cases only after verifying resolution. | Quarantine exhausted retries and unknown errors with evidence. Never force acceptance, backdate settlement or edit balances to reconcile. |

## Implementation sequence

### 1. Build the common execution path

- Inventory mutating MVC actions and generator transitions. Map each to its required permission, bank scope, expected state, command, success evidence and retry behavior. Start with WiresController.Create, DecideApproval, DecideCompliance and PostIncoming.
- Extract shared commands so manual and automated actions enforce identical checks. Keep policy and decision types in Banking.Domain, SQL persistence and leases in Banking.Infrastructure, and authorization, orchestration, durable outbox creation and controls in Banking.Web. Begin with a hosted coordinator using fresh scopes per tick. Keep queue workers narrow.
- Persist profiles and grants, run checkpoints, actor identities, scheduled actions and decision history in SQL Server. Record bank or network scope, role, item reference, before/after state, policy version, reason, timestamps, attempts and message correlation. Follow database/AGENTS.md and synchronize EF, startup upgrade, baseline SQL and forward migration.
- Claim due work with expiring leases. Use a unique business key per scope, workflow step, item and transition version, or per scheduled generation slot before an item exists. Restarting a run must not repeat a completed action. Recheck state, grants, pause and ownership inside the transaction that saves the change, audit and any outbox record. Treat stale decisions as skipped. RabbitMQ carries messages only.

**Exit test** — Two coordinator instances race a manual action. Exactly one transition commits. Restart after commit and before publication produces no duplicate release or journal.

### 2. Deliver the first unattended wire day

- Use two seeded banks. Connect the saved profile to the existing wire generator and studio agenda. Make the existing release tick honor the approver setting so there is only one release path.
- Schedule normal, false-positive and confirmed-match scenarios. Exercise the existing outbox, WireService, MessageManager and FedwireSimulator. Use the receiving bank's own operations grant for any required incoming posting.
- Show a live timeline with actor, reason, next expected event, wait time and links to messages, holds and journals. Show separate counts for delivery, acceptance, settlement and posting.

**Exit test** — Start once and observe all three outcomes without persona changes. Cleared work resumes once, rejected work releases applicable holds, and accepted payments reconcile across participating banks. No customer or settlement posting precedes final acceptance.

### 3. Automate network setup, time and ACH

- Implement roster reconciliation and a readiness check for required services, routes and participating bank permissions. Repeated startup must create no duplicate bank or seed data.
- Assign one shared clock coordinator under a SQL lease. Require explicit shared-clock authorization covering affected banks. Use wall time for polling and lease expiry, lab time for banking events. Advance to the next due event within the configured horizon, allowing workers to process each cutoff before advancing again. Serialize manual clock changes and recalculate after each change.
- Connect ACH generation and approval to the same controls. Follow NACHA batch creation, file validation, FedACH response, settlement, returns and notifications of change. Respect weekends and holidays. Check the full file scope before retrying a shared file.
- Advance morning, afternoon and deadline phases from persisted progress. Carry future-dated items forward. In continuous mode start the next banking day once per date, with daily budgets reset exactly once.

**Exit test** — Run through a weekend with a file rejection, a return and a correction. Verify effective dates, distinct outcomes, balanced journals and no duplicate work after restart.

### 4. Add operations recovery and remaining workflows

- Use the incident director to exercise delay, duplicate delivery, out-of-order responses and outages. Deduplicate cases by item and condition. Retry only allowlisted transient failures with backoff, a finite budget and the original correlation. Verify current state before replay. Escalate uncertain outcomes for reconciliation.
- Extend the command inventory to FedNow, SWIFT, checks, requests for payment, cancellation and investigation responses, correspondent activity, Fed Funds, statements and reports. For each, define eligible actors, success and exception scenarios, deadlines and accounting evidence before enabling it. Preserve each ISO profile and the check image cash letter path.
- At day close, summarize generated, approved, rejected, held, settled, returned, retried and unresolved items by bank and rail. Compare expected and actual journal entries, outstanding holds and settlement movements. Pause affected workflows on accounting discrepancies and retain evidence.

**Exit test** — Run multiple days unattended with worker restarts and injected incidents. Healthy work continues, unresolved items remain discoverable, and every posted journal balances and links to its source.

## Release checklist

- [ ] Test role isolation, cross-bank denial, self-approval denial, human-work opt-in, manual takeover, revoked grants and stop/resume behavior.
- [ ] Test deterministic decisions, exhausted budgets, lease expiry, duplicate messages, clock contention and restart at each transaction boundary.
- [ ] Run the repository build and test commands below. For schema changes start Banking.Web twice against local SQL Server and verify repeatable upgrades. Exercise each enabled simulator and worker through run_all.py.
- [ ] Document setup, saved startup behavior, recovery and emergency stop. Verify disabling the profile restores manual operation without deleting history or cancelling in-flight payments.

~~~powershell
dotnet build Banking.slnx --no-restore
dotnet test Banking.slnx --no-build --no-restore
git diff --check
~~~
