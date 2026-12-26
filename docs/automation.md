# Hands-free lab operator guide

This is a learning simulator. It uses fictional accounts and local queue workers. No rail certification or external payment connectivity is implied.

## Run a bank day

Start the hosts with `python run_all.py`. Under **Simulation > Automation**, use **All permissions** and **Run bank day at this bank** separately at Central Oklahoma Bank, Bankers Bank and First Oklahoma Bank. Central Oklahoma supplies a simulated lending desk. The other two have seeded payroll accounts. Watch the live panel for the active bank and open a trade or payment to follow its history. The page refreshes activity every six seconds.

The preset replaces the local schedule, enables automatic grants for all five roles and excludes new human submissions. It runs continuously with six customer items and a $6,000 daily ceiling, shared with earlier generation that day. Every six seconds the maker attempts the next slot. Fedwire and FedNow alternate with ACH payroll. Missing payroll pairs use Fedwire with a recorded reason. Normal and false positive wire scenarios exercise independent release and screening. Limits, holds, worker delays and unavailable routes can cause waits.

Separately, the lowest routing number among enabled participating US desks opens a persistent $10,000 credit line to each other participating US bank if absent. Existing lines, including suspensions, are preserved. Each borrower attempts one $10,000 overnight trade per banking date at the quoted rate. Approval, desk review, credit reservation, funding, accrual and repayment use the Treasury workflow. Failed obligations require review. Stopping the preset leaves credit lines, role grants and committed work intact.

The preset grants seven simulated days of clock consent. Automatic time requires every bank, including non-US observers, to opt in. Otherwise advance the date manually from Operations once funding settles. The clock waits for lab trades under review or awaiting funding. Renew clock consent separately under **Permissions and custom schedules**. The horizon limits clock movement only. Pause or stop to halt generation.

### Automated reporting and exception review

On US banking dates, Bank day queues a liquidity forecast at opening and settlement reconciliation and end-of-day close reports when the generation budget is exhausted. These are snapshots and can include pending work. The report worker uses its normal 24-hour lookback by default. Bank day creates dedicated tasks with wall-clock scheduling disabled. Each date has its own request key. If the close task is busy, the coordinator retains the original budget date and retries across restarts and date changes. Operations can open report results from the live feed or the report library.

Select **Practice a return or correction** before starting to simulate an account closure or a notice of change on the second eligible payroll slot, based on the calendar date. The first remains normal. The existing ACH worker handles the outcome. While running or draining with automatic Operations, the coordinator opens one case per enrolled ACH return, rejection or correction, excluding items taken over manually. For lab loans, the lender reviews funding exceptions and the borrower reviews overdue repayment. Cases are due in one real hour. Review the original evidence before any correction or retry. Resolving a case has no payment effect.

### Following a bank day through posting

As Operations, open **Simulation > Automation > Live bank activity** and select a simulation date. The panel follows generated customer payments for that bank and date even after the latest 100 decisions roll off. The expected principal hold excludes fees. The latest bank reconciliation compares actual account holds with all expected reservations. An unconfirmed milestone means no matching evidence was observed. For ACH the first column after holds shows distribution to the receiving bank, which can occur after acceptance.

While Bank day is running or draining with automatic Operations, a successful budget snapshot becomes eligible for one follow-up. The coordinator waits for terminal outcomes, beneficiary posting on successful payments, resolution of open Operations cases referenced by payment ID, and a fresh clear bank reconciliation. Checks normally run about once per minute. A busy task defers the request. A failed report remains visible for human review. When the profile is paused, stopped or quarantined, new requests wait.

Open either report from the selected day. The payment rows follow that original date, while the bank-wide controls reflect conditions at capture. A return can arrive after either observation. The panel links the ten most recent affected generation dates and shows the latest bank controls. Review mismatches in Operations. Follow-up reporting never moves money, resolves cases, certifies close or advances the clock.

### Automated delay review

While a profile is running or draining, Operations can monitor generated Fedwire, FedNow and ACH payments. **Manual** suspends monitoring. **Suggest** records a proposed case in live activity. **Automatic** opens one AutomationDelay case per stalled stage. Use **Operations > Investigation work queue > Show open delays** to inspect the original payment, work notes and due time. The live bank panel also links to this filter.

The web host reads the following `LabTriage` settings on startup. Override them in local configuration. Each value is in real minutes and is bounded between 1 and 10,080.

| Setting | Default | Starts when |
| --- | ---: | --- |
| ProcessingMinutes | 15 | The coordinator first observes an eligible processing or posting stage |
| ResponseMinutes | 10 | A wire awaits a network outcome or an ACH entry awaits operator acknowledgement |
| ReviewMinutes | 60 | An automatic case opens |

Waiting for independent approval, compliance review or a future ACH processing window does not start a delay timer. Scheduled ACH distribution, settlement and return eligibility use the shared simulation clock. Observations survive restarts, so elapsed wall time can include downtime. A manual takeover excludes the item from further automatic triage. Existing cases remain available for review.

To practice, pause the wire service after a generated instruction is released, wait through the processing threshold and inspect the delay case. Restart the worker and check the timeline for a Recovery event and the case for new evidence. Recovery records a change of stage. Verify the final outcome separately. Unresolved cases escalate to High at their due time, even after processing resumes. Human resolution is required. Resolving a case suppresses repeat alerts for that same occurrence. A later stalled stage can open a new case. Triage never resubmits a payment or changes the existing dead-letter replay rules.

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

## Two-bank exercises

Open **Simulation > Automation > Permissions and custom schedules** at each participating bank. Select the same exercise on both sides and choose the scenarios below. Start with automatic Network and Operations at both banks. Enable automatic Maker and Approver for unattended creation and release. A bank can participate as a receiver with its Maker set to Manual. For requests, enable the debtor Maker to prepare accepted payments. Use the published fictional accounts at Bankers Bank and First Oklahoma Bank for domestic exercises.

Choose one item, a $10 daily ceiling and a short tick interval for a first run. Each item uses up to $10 of the remaining generation budget. Existing daily usage carries over when switching schedules. Use a fresh simulation day when the budget is exhausted. Use the shared clock controls to change dates. All exercise timers below use wall time.

| Exercise | Scenarios | What to inspect |
| --- | --- | --- |
| Request | Normal at the creditor. Accept, Decline or Expire at the debtor. | Open Message workflows for the Fedwire pain.013, receipt and pain.014. Expire waits five minutes and records a rejection with an expiry reason. The debtor creates a pending wire only on acceptance. A later independent approval queues it. Follow the wire separately to settlement. |
| Check | Normal, Duplicate or Return | The maker prepares the terms. The approver verifies them on a later tick. Open check details for the MICR, both TIFF images, provisional credit, image cash letter and final collection or release. Duplicate and Return use the exchange simulator's existing fixtures. |
| SWIFT CBPR+ | Normal or Reject | Choose banks in different countries with a configured active USD route. Enroll each intermediary in this exercise too. Confirm the route at approval, then inspect the worker-selected route, CBPR+ responses and correspondent journals. Reject exercises network rejection. |
| Cases | Investigate or Cancel | A generated Fedwire produces an Operations draft once eligible. Cancel waits for settlement. The correlated draft is due for review in one hour and escalates with 15 minutes left. This is a lab review timer. No message, reversal or case closure follows from a draft. |

Use the Automation timeline to inspect waits and proposals. Only lab-generated requests addressed to the participating debtor qualify for automatic response. Manual takeover excludes the request or wire from later automatic decisions. A paused bank can leave a request pending past its deadline. An expired request cannot be approved. Resume the eligible debtor or decline it manually. Committed worker and outbox work continues independently.

## Workflows requiring human review

| Workflow | Actor and eligibility | Evidence and exception to check |
| --- | --- | --- |
| SWIFT outside enrolled exercises | Maker and independent approver with an authorized correspondent route | CBPR+ status, timeout or rejection, settlement and account journals |
| Checks outside enrolled exercises | Depository and paying bank operators before presentment and return cutoffs | Image cash letter, duplicate detection, provisional credit and return journal |
| Human requests for payment | Requesting maker and responding bank approver before expiry | Request response, decline or expired request, separate payment outcome |
| Cancellation and investigation | Case-owning operations before the applicable rail deadline | Correlated response and any separate reversal, no automatic undo |
| Correspondent and manual Fed Funds | Authorized counterparties under agreement and maturity terms | Matched positions, limit exceptions and due-date settlement entries |
| Statements and other reports | Bank operations at scheduled reporting close | Delivery history, trial balance and reconciliation findings |

The independent studios retain their own schedules. The coordinator uses the studio phase titles and incident rules but does not drive a studio campaign. There is no automatic outage injection, shared-file replay or blanket case closure. Service readiness and recovery across process restarts still require a live SQL Server and RabbitMQ integration exercise.
