# Hands-free lab operator guide

This is a learning simulator. It uses fictional accounts and local queue workers. No rail certification or external payment connectivity is implied.

## First run

1. Start SQL Server, RabbitMQ and the lab with `python run_all.py`. Check the worker logs. The web host runs the coordinator. The two independent traffic studios can remain paused.
2. Open **Simulation > Automation** at Bankers Bank. Each authorized persona saves its own mode. Manual withholds automation, Suggest records a proposal, and Automatic permits the corresponding workflow. NetworkOperator authorizes the fixed synthetic network roster. Operations controls the schedule, incoming posting, exception review and time consent.
3. Repeat for First Oklahoma Bank. Select **Run Full lab** at each bank after all five roles are Automatic. The first bank waits for a participating receiver. The preset selects three Fedwires, ten seconds between ticks, a $750 daily ceiling and seed 42. Allow the worker chain to run. After setup there is no need to impersonate a user.
4. The first outgoing wire is ordinary. The other two carry the fictional screening name. The recorded creation fixture determines whether to clear or reject. Unknown evidence stays on hold. Open a timeline item for its messages, events and accounting. Delivery, acceptance, settlement and beneficiary posting have individual counters. The receiving bank owns the incoming posting.
5. FedNow uses its native ISO profile and checks sending and receiving capabilities, online status and funds. The existing worker handles incoming FedNow posting. For ACH choose ACH, Normal and sufficient daily value for payroll (up to $2,400 per item). Return, Correction and FileReject exercise downstream worker scenarios. The same bank-wide daily budgets apply across restarts and rail changes. Use a new banking date for a new daily budget.

## Time and controls

The scheduler uses wall time for polling, leases and backoff. The shared default clock supplies the business date. One-day generation drains on reaching its daily count or value or on a date change. A slot which cannot fit can wait for a larger budget. Continuous runs skip non-banking dates. For automatic time advance, every bank must have a running continuous profile, automatic Operations and an explicit unexpired clock grant. A bank can leave its maker Manual. Set a horizon of zero to revoke. The lowest bank ID coordinates the next banking date or timed ACH event after a minimum 30-second wait. Manual changes reset the wait. Otherwise advance time from Operations.

A running or draining profile resumes after web restart. Pause freezes new decisions and Resume restores the prior mode. Drain stops generation while continuing review and posting. Emergency stop cancels automatic restart and shared time consent. A fresh start is required. None of these controls cancel committed outbox records, settlement work or independent studio schedules. Stop those schedules separately. Use Manual on each grant to withdraw authority.

The optional human setting covers newly submitted outgoing customer Fedwires only. Existing human backlog, institution transfers, other rails and standalone simulator work stay outside this approver. Operations can reserve an item for manual processing from details or the timeline. A takeover persists across restarts. Review the item before responding manually.

## Recovery

Each bank has a 30-second SQL lease. A serializable transaction checks the current profile, enrollment and payment state before committing the decision, payment and outbox together. A crash before commit leaves the slot available after lease expiry. A crash after commit leaves publication to the ordinary dispatcher. Review the recorded outcome before considering a replay.

The coordinator checks existing bank reconciliation at most once per minute after a balanced check. A discrepancy quarantines that bank and creates an operations case. Inspect the actual journal, holds and settlement evidence before restarting. The close snapshot is taken when generation reaches its budget and can include unfinished work. Use live details for later outcomes. Closing a case alone has no payment effect.

Only the initial wire and ACH entry queues support automatic dead-letter replay. A recognized timeout, enrolled item, original pending processing state and remaining retry budget are required. Backoff starts at ten seconds. The original payload is preserved. Shared files, uncertain outcomes and other queues require manual review. The coordinator never fabricates an acceptance, reverses a journal to silence a mismatch or replenishes liquidity.

## Command inventory

| Workflow | Scope and authority | Required state and evidence | Retry boundary |
| --- | --- | --- | --- |
| Wires.Create / WireTraffic.Create | Origin maker | Eligible funded source, cross-bank destination, unique reference, PendingApproval | One generation key per date and slot |
| Wires.DecideApproval | Origin approver | Pending outgoing, independent identity, Created or Rejected, event and release outbox on approval | Status concurrency check |
| Wires.DecideCompliance | Origin compliance officer | Pending review, recorded screening evidence, disposition event and one requeue on clear | Unknown evidence opens one investigation |
| Wires.PostIncoming | Receiving operations | Received customer wire, matching open account and ACSC, completed item and balanced journal | Serialized posting by wire ID |
| ACH payroll | Origin maker and approver | PendingApproval then Entered, NACHA worker validation, file and operator response, posted or exception evidence | Entry release only, no shared-file replay |
| Seed roster | Network operator | Fixed fictional identifiers match or missing participant created | Conflicting identifiers excluded |
| Operations clock | Every affected bank | Shared consent, elapsed cutoff wait, earliest eligible event within horizon | Serialized clock row and unique milestone |
| Operations replay | Owning bank operations | Unreplayed timeout, original state and item, new outbox linked to dead letter | Per-item budget and takeover check |

## Remaining manual workflows

| Workflow | Actor and eligibility | Evidence and exception to check |
| --- | --- | --- |
| SWIFT | Maker and independent approver with an authorized correspondent route | CBPR+ status, timeout or rejection, settlement and account journals |
| Checks | Depository and paying bank operators before presentment and return cutoffs | Image cash letter, duplicate detection, provisional credit and return journal |
| Requests for payment | Requesting maker and responding bank approver before expiry | Request response, decline or expired request, separate payment outcome |
| Cancellation and investigation | Case-owning operations before the applicable rail deadline | Correlated response and any separate reversal, no automatic undo |
| Correspondent and Fed Funds | Authorized counterparties under agreement and maturity terms | Matched positions, limit exceptions and due-date settlement entries |
| Statements and reports | Bank operations at scheduled reporting close | Delivery history, trial balance and reconciliation findings |

The independent studios retain their own schedules. The coordinator uses the studio phase titles and incident rules but does not drive a studio campaign. There is no automatic outage injection, shared-file replay or blanket case closure. Service readiness and recovery across process restarts still require a live SQL Server and RabbitMQ integration exercise.
