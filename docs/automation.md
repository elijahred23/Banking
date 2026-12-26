# Hands-free lab operator guide

This is a learning simulator. It uses fictional accounts and local queue workers. No rail certification or external payment connectivity is implied.

## Run a bank day

Start the hosts with `python run_all.py`. Under **Simulation > Automation**, use **All permissions** and **Run bank day at this bank** separately at Central Oklahoma Bank, Bankers Bank and First Oklahoma Bank. Central Oklahoma supplies a simulated lending desk. The other two have seeded payroll accounts. Watch the live panel for the active bank and open a trade or payment to follow its history. The page refreshes activity every six seconds.

The preset replaces the local schedule, enables automatic grants for all five roles and excludes new human submissions. It runs continuously with six customer items and a $6,000 daily ceiling, shared with earlier generation that day. Every six seconds the maker attempts the next slot. Fedwire and FedNow alternate with ACH payroll. Missing payroll pairs use Fedwire with a recorded reason. Normal and false positive wire scenarios exercise independent release and screening. Limits, holds, worker delays and unavailable routes can cause waits.

Separately, the lowest routing number among enabled participating US desks opens a persistent $10,000 credit line to each other participating US bank if absent. Existing lines, including suspensions, are preserved. Each borrower attempts one $10,000 overnight trade per banking date at the quoted rate. Approval, desk review, credit reservation, funding, accrual and repayment use the Treasury workflow. Failed obligations require review. Stopping the preset leaves credit lines, role grants and committed work intact.

The preset grants seven simulated days of clock consent. Automatic time requires every bank, including non-US observers, to opt in. Otherwise advance the date manually from Operations once funding settles. The clock waits for lab trades under review or awaiting funding. Renew clock consent separately under **Permissions and custom schedules**. The horizon limits clock movement only. Pause or stop to halt generation.

### Automated reporting and exception review

On US banking dates, Bank day queues a liquidity forecast at opening and settlement reconciliation and end-of-day close reports when the generation budget is exhausted. These are snapshots and can include pending work. The report worker uses its normal 24-hour lookback by default. Bank day creates dedicated tasks with wall-clock scheduling disabled. Each date has its own request key. If a previous run is busy, the coordinator checks again on subsequent ticks that day. Operations can open report results from the live feed or the report library.

Select **Practice a return or correction** before starting to simulate an account closure or a notice of change on the second eligible payroll slot, based on the calendar date. The first remains normal. The existing ACH worker handles the outcome. While running or draining with automatic Operations, the coordinator opens one case per enrolled ACH return, rejection or correction, excluding items taken over manually. For lab loans, the lender reviews funding exceptions and the borrower reviews overdue repayment. Cases are due in one real hour. Review the original evidence before any correction or retry. Resolving a case has no payment effect.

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
| Correspondent and manual Fed Funds | Authorized counterparties under agreement and maturity terms | Matched positions, limit exceptions and due-date settlement entries |
| Statements and other reports | Bank operations at scheduled reporting close | Delivery history, trial balance and reconciliation findings |

The independent studios retain their own schedules. The coordinator uses the studio phase titles and incident rules but does not drive a studio campaign. There is no automatic outage injection, shared-file replay or blanket case closure. Service readiness and recovery across process restarts still require a live SQL Server and RabbitMQ integration exercise.
