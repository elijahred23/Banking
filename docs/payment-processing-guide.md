# Wires, ACH and check image processing in Bank Payments Lab

Use this guide to run a payment from both banks' perspectives, explain what moved, and investigate an exception. All accounts, network decisions, files and settlement movements are simulated. Use fictional information and generated images only. The lab has no live rail connection or certification.

| If you want to… | Start here | Keep this evidence |
|---|---|---|
| Send one customer payment or move bank liquidity | [Wires](#wires) | Customer reference, correlation ID, UETR, status messages and journals |
| Pay a payroll batch, collect a debit or inspect a file | [ACH entries](#ach) | Entry trace, batch and file IDs, settlement advice and any return or correction |
| Deposit a check and follow presentment | [Checks](#check-image-processing) | MICR fields, both image hashes, cash letter and item decision |
| Explain an unexpected balance or stalled item | [Operations and troubleshooting](#operations-and-troubleshooting) | Last durable event, pending decision, account activity and posting evidence |

## Before you start

1. Follow the [startup instructions](../README.md#run). With .NET 10, SQL Server and RabbitMQ available, run `python3 run_all.py` from the repository root. Open the address printed by Banking.Web. Keep the services running while you switch users. The web app alone can display records while processing remains unfinished.
2. Select a bank and sign in as **Maker**. Use **How to create** for the relevant payment type to find accounts and destinations available in this database. Record the starting balances and use a distinctive reference or check number.
3. For manually entered wires and ACH drafts, choose **Switch user**, keep the originating bank and select a different **Approver**. The creator cannot release their own instruction. Use **Compliance** for flagged items and **Operations** for investigation and reconciliation. Check capture goes directly to check processing.
4. Switch to the other bank to inspect its side. A bank sees its own authorized records. In particular, an unreleased ACH draft belongs to the originating bank. Return to the original bank to compare the two sides.

At each stage, ask **what has actually happened to the money?** A saved instruction proves capture. A queue delivery proves a message traveled. A business response records a decision. Settlement moves value between banks. Customer posting changes the customer ledger. These events can occur at different times. A hold reduces spendable funds while a provisional check credit remains unavailable.

### The shared payment lifecycle

```mermaid
flowchart LR
    A[Instruction or deposit captured] --> B{Required decision}
    B -->|Approval or review| C[Validated and released]
    B -->|Declined or invalid| X[Rejected, no final posting]
    C --> D[Message, file or image exchange]
    D --> E{Receiver decision}
    E -->|Accepted| F[Interbank settlement]
    E -->|Rejected or returned| R[Return or release hold]
    F --> G[Customer posting]
```

The steps are intentionally visible. In the wire and ACH paths, a durable outbox record lets the web workflow record work for publication. RabbitMQ transports events between services, while SQL Server retains payment and accounting state. A queue being empty does not prove settlement. A message delivery does not prove receiver acceptance. Follow the item record and ledger to the final result.

| Rail | Transport artifact | Typical final evidence |
|---|---|---|
| Wire | ISO 20022 payment and status messages | Final rail decision, settlement record and customer journal |
| ACH | NACHA file, operator receipt, distribution and return files | Settlement advice, trace-level posting or return, balanced journal |
| Check | Front/back TIFF images and a teaching image cash letter | Item-level paying-bank decision and check ledger |

```mermaid
sequenceDiagram
    actor Maker
    actor Approver
    participant Web as Banking.Web
    participant DB as SQL Server
    participant Bus as RabbitMQ
    participant Worker as Rail service or simulator
    Maker->>Web: Create instruction
    Web->>DB: Save payment and approval state
    Approver->>Web: Review and release
    Web->>DB: Save decision and outbox event
    Web->>Bus: Publish durable work
    Bus->>Worker: Deliver event
    Worker->>DB: Save validation, response or settlement
    Worker->>Bus: Publish outcome event
    Bus->>Web: Deliver outcome for bank workflow
```

The sequence is a teaching overview. Individual rails can have multiple worker steps and message exchanges. For a check, capture starts its own service path without the wire or ACH maker and approver sequence.

## Wires

### Choose the transfer

| Choice in the lab | What to supply | What to observe |
|---|---|---|
| Fedwire customer transfer | Funded source account, receiving routing number, beneficiary name and account, USD amount | Individual settlement against bank master accounts and the customer postings |
| FedNow customer transfer | A participating, available destination and eligible beneficiary, up to the lab's $10 million customer limit | Receiver processing messages followed by the final decision. FedNow is a distinct instant-payment rail presented in the wire workspace. |
| SWIFT CBPR+ customer transfer | BIC of the receiving institution, beneficiary IBAN, structured party locations including town and country, USD amount | Serial delivery through a direct correspondent or one intermediary and simulated correspondent positions |
| Financial institution transfer | Fedwire or FedNow, receiving institution and amount of bank funds | A `pacs.009` liquidity movement without a customer hold. The FedNow customer limit does not apply to this transfer type. |

Customer transfers use `pacs.008`. A financial institution transfer moves the bank's own money. For example, to fund another bank's settlement position, select the institution transfer and check master-account activity. A customer account is the wrong place to look for that debit.

### Run a $125.50 customer transfer

The following diagram shows the customer wire path. A compliance review can be inserted after approval if screening requires it.

```mermaid
sequenceDiagram
    actor Maker
    actor Approver
    participant Bank as Originating bank
    participant Rail as Fedwire, FedNow or SWIFT simulator
    participant Receiver as Receiving bank
    Maker->>Bank: Enter pacs.008 and beneficiary
    Bank-->>Maker: Save as PendingApproval
    Approver->>Bank: Approve or reject
    Bank->>Bank: Place source account hold
    Bank->>Rail: Send payment through outbox
    Rail->>Receiver: Deliver payment
    Receiver-->>Rail: Return processing or final status
    Rail-->>Bank: Deliver pacs.002 or rail result
    Bank->>Bank: Post debit or release hold
    Receiver->>Receiver: Post accepted beneficiary credit
```

1. In **Wires**, create a customer credit transfer. Select **Fedwire**, an account with sufficient available funds and a destination from the instructions. Enter the beneficiary details, a fresh payment reference, **$125.50** and **Standard**. Submit and open the details.
2. Check for `PendingApproval`. As the independent approver, compare the amount, destination and reference. Approval releases the instruction for processing. To practice refusal, reject a separate draft with a reason and verify that it never settles.
3. If the wire reaches `PendingComplianceReview`, read the screening reason. The compliance officer can clear it for reprocessing or reject it. Clearing allows processing to resume. It does not guarantee network acceptance.
4. Inspect the timeline and XML. Look for the `head.001` business header, amount, parties and unique end-to-end transaction reference (UETR). Match the transfer to its `pacs.002` status reports. Fast intermediate states may only be visible in history.
5. Compare the sender's available and posted balances. During processing a $125.50 hold reduces availability. On successful settlement the posted debit replaces the hold. The sender should only be down $125.50 for this payment. On rejection verify that any hold was released.
6. Switch to the receiving bank. Locate the incoming transfer, verify the beneficiary credit and compare the journal with the sender's evidence. If settlement is visible but posting is missing, use **Network reconciliation** before initiating another payment.

### Read the messages in context

Think of a payment status as a statement about a specific point in the flow. A network can say that a message is pending while the bank still holds funds. A final settlement status means the rail accepted the transfer for settlement, while the receiving bank's customer journal is separate evidence of posting.

- **Fedwire** uses `PDNG` for pending, `ACSC` for completed settlement and `RJCT` for rejection. A pending response leaves the outcome open.
- **FedNow** can show `ACCP` or `ACWP` during receiver processing. Check the final settlement result separately. Compare the participant's capabilities and availability when a transfer fails.
- **SWIFT** uses `ACSP` for processing, `ACCC` for completed creditor-account credit and `RJCT` for rejection in this profile. Follow the saved route and each leg's delivery ID. The original payment and UETR stay together across legs. Try Bankers Bank → Big New York Correspondent Bank → Euro Demo Bank. Multiple delivery IDs can describe one payment.

SWIFT carries messages. The lab models USD correspondent balances separately and omits FX, cover payments and live FINplus connectivity. See the [correspondent platform guide](correspondent-platform.md) for more detail.

### Practice failures and follow-up work

| Exercise | What to verify |
|---|---|
| Choose `PendingThenAccepted` | Find the intermediate response and the later final response for one instruction. |
| Compare `MalformedIso` with `FedRejects` | Identify whether the payment failed message validation or received a negative network decision. Check the rejection reason and released funds. |
| Try duplicate or out-of-order delivery | Compare event order with the final state. Count the actual postings and look for a second debit or a state that moved backward. |
| Try dropped delivery | Compare the network decision, bank-side status and outstanding hold. An absent response leaves the outcome uncertain. Investigate before resending. |
| Open an investigation or return request on an eligible wire as Operations | Preview the request, submit it and follow the case response. A return request alone recovers no funds. Look for a completed return and corresponding entries. |

Use **Non-value message workflows** to send a request for payment as Maker. At the responding bank, an Approver can decline or approve it. Approval creates a separate customer transfer. Trace that transfer to determine whether payment succeeded. Operations can also request account reports and generate system events. Distinguish a message preview or generated ISO example from a processed transfer.

For funding exercises, open **Operations → Master account & Fedwire settlement**. Compare a wire's correlation ID with the UTC statement, projected closing gap and available daylight credit. Only Fedwire can draw on that line. Optional calendar enforcement uses the shared clock and Eastern-time cutoffs. Record the settings before comparing scenarios.

### Inspect wire evidence field by field

```mermaid
stateDiagram-v2
    [*] --> PendingApproval
    PendingApproval --> Rejected: Approver declines
    PendingApproval --> PendingComplianceReview: Screening requires review
    PendingApproval --> Created: Approver releases
    PendingComplianceReview --> Rejected: Compliance rejects
    PendingComplianceReview --> Created: Compliance clears
    Created --> PendingAtFed: Payment sent, outcome pending
    PendingAtFed --> Settled: Final acceptance and settlement
    PendingAtFed --> Rejected: Final rejection
    Settled --> Completed: Customer posting finished
```

The exact wire state names depend on the path and point in processing. Use the event list and ISO status reports together when an item has multiple transitions. In particular, do not infer that `Completed` is the only sign of rail settlement or that a temporary `PendingAtFed` state is a rejection.

Open the wire details and use its event timeline as the payment's narrative. The IDs answer different questions: the customer reference is useful to a person, the correlation ID ties related records together, the UETR follows the ISO payment across delivery legs, and a delivery message ID identifies a particular message. Do not treat these as interchangeable when searching.

| Evidence | Question it answers |
|---|---|
| Source and beneficiary | Did the instruction target the intended accounts and institutions? |
| Amount, currency and rail | Was the requested value and route what the maker intended? |
| Approval and compliance decision | Who authorized the instruction and when? Was a review cleared or rejected? |
| ISO document and profile errors | What did the bank construct, and did it satisfy the selected teaching profile? |
| Network status and reason | Did the simulated receiver accept, continue processing or reject? |
| Hold and journal | Was customer availability reserved, then posted or released? Did each bank's entries balance? |
| Route steps and leg statuses | Which correspondent received each delivery and where did processing stop? |

An outgoing customer wire commonly produces a customer debit and a settlement asset or clearing entry. The receiver records its incoming settlement and customer credit. Compare entries within the same bank and journal group before comparing across institutions. A `pacs.002` status does not by itself prove a customer posting. For delayed or dropped delivery, retain the original IDs and investigate the existing instruction before creating a replacement.

## ACH

The originating bank (ODFI) collects instructions into batches and files. The operator processes the file and distributes entries to the receiving bank (RDFI). A **credit** pays the receiver. A **debit** collects from the receiver. The same ODFI can originate both, so identify the direction before predicting which customer balance will fall.

### Choose an entry or import a file

| Business purpose | Supported teaching combination |
|---|---|
| Payroll | PPD credit to a consumer |
| Vendor payment | CCD or CTX business entry |
| Consumer collection | PPD, WEB or TEL debit. WEB requires separate verification evidence in the authorization workflow. |
| EFTPS-style tax payment | CCD credit with an addenda 05 record carrying tax information. Use the EFTPS form to inspect the example. |

The Standard Entry Class (SEC) describes the transaction context. The transaction code gives account type and direction. Checking credits and debits use 22 and 27, savings use 32 and 37. Checking and savings prenotes use 23 and 33 and carry zero dollars. IAT international entries are outside the supported profile.

### Follow payroll from draft to posting

```mermaid
flowchart LR
    M[Maker draft] --> A[Approver release]
    A --> V[Entry validation]
    V --> B[Batch and NACHA file]
    B --> O[Operator acceptance]
    O --> D[Distribution to RDFI]
    D --> P[Customer posting]
    P --> S[Settlement advice and journals]
    V -->|invalid| E[Originating rejection]
    O -->|file rejected| E
    D -->|entry refused| R[Return file and reversal]
```

The order of advice and posting can vary by configured worker flow. Use recorded timestamps and trace IDs to establish the actual sequence for a specific item.

1. As Maker, open **ACH entries → Create ACH entry**. Select the originating account and enter the company name and ID. Choose **Payroll**, **PPD**, **Checking credit** and **Standard**. Use a seeded receiver's name, ABA routing number and account. Enter **$125.50**, a description and an eligible banking date.
2. Check the routing number, account and date if validation fails. The lab checks ABA prefix and checksum, a printable 1–17 character account number, cent precision and a banking day on or after the processing date. Passing a checksum alone cannot establish that the account exists.
3. Have a different Approver release the draft. Follow `PendingApproval` through entry validation and batching. If a company rule flags the entry, review the reason with Compliance. A review decision cannot override hard limits.
4. Open **Batches** and locate the entry. Inspect the draft before cutoff when available. Once a file exists, use **Files** and **Explorer** to locate its trace and download the NACHA text. Record the actual outbound file ID for reconciliation.
5. Follow operator acknowledgment, distribution and settlement. In accelerated mode, allow the workers to run. In scheduled mode, check the next window and use the shared clock carefully. A future effective date can keep otherwise valid work waiting.
6. At the receiving bank, inspect incoming distribution and posting. Back at the originating bank, compare settlement advice with the reserve receipt and general ledger. Check that the receiver got $125.50 and that the originating account funded the credit. Account for other entries or configured fees separately.

For bulk entry, open **ACH control center** (`/AchDesk`) and use the example payroll CSV or the supported forward NACHA subset. Intake validates the complete upload, retains the original text and creates drafts for approval. Identical text is blocked. Correct a rejected source and resubmit it. Compare the original with the generated outbound file, which receives fresh traces and control totals.

### Read a NACHA file

Open the annotated **Explorer** and compare the downloaded file with the entry. Each record is 94 characters wide. Preserve leading zeros and spaces when inspecting it.

| Leading digit | Meaning | Check |
|---|---|---|
| 1 | File header | Origin, destination and file identity |
| 5 | Batch header | Company, SEC, description and effective date |
| 6 | Entry detail | Transaction code, routing, account, amount in cents and trace |
| 7 | Addenda | Supplemental information associated with the entry |
| 8 | Batch control | Entry/addenda count, routing hash and separate debit and credit totals |
| 9 | File control or all-nines padding | File totals and block count. Exclude padding when counting payments. |

For a batch containing only two payroll credits of $125.50 and $74.50, expect **$200.00 in credits and $0.00 in debits**. The service class is 220 for credits, 225 for debits and 200 for mixed batches. A credit-only file can be valid. The accounting journal for settlement must still balance. Use the Explorer sandbox to alter a control total and inspect validation feedback without originating another payroll.

### Configure controls, timing and collections

- **Company controls.** Operations can register a settlement account, allowed SEC codes and maker, configure prefunding, daily and rolling limits, fees and review thresholds, and require enrollment. Mandatory enrollment also affects generated studio traffic. Review flags can include a new recipient, changed account, unusual amount, duplicate or payroll spike.
- **Windows.** Scheduled processing separates acknowledgment, distribution and settlement. The warehouse uses UTC dates and operator windows use Eastern time. Check both when an entry appears early or late. The operator can group due entries by participant pair and direction. Match the group total to cash movement, then use traces to explain its components.
- **Debit collections.** Record authorization at the originating bank. At the receiver, try a default Review control using company ID `*`, then add a company-specific allow limit or block. Operations can release or decline exceptions. Verify the receiving customer debit before expecting the originator's credit.
- **Follow-up drafts.** Where eligible, use entry details for a linked repair, prenote, small verification credit, recurring draft, retry or reversal. Inspect the new record alongside the original. Stop a recurring plan to prevent future drafts and check existing items separately.

### Distinguish four exception paths

| Outcome | How to exercise it | Evidence to find |
|---|---|---|
| Originating-bank rejection | Try invalid routing or an incompatible purpose and SEC | Form or validation reason. Determine whether an entry ever reached a file. |
| Operator file rejection | Choose `MalformedFile` or `ControlTotalMismatch` | File decision and affected entries. Resolve the file problem before assuming an individual receiver refused payment. |
| Receiving-bank return | Try account not found, invalid account, closed account or insufficient funds | Return code, original trace and return activity. For previously settled value, reconcile the reversing journal and separate return settlement. |
| Notification of change (NOC) | Choose corrected account, routing or both | Correction details linked to the original entry. The NOC itself moves no money. Use the corrected information for future instructions. |

For a posted entry eligible for a manual return, submit a return request and obtain independent approval. For applicable disputes, record the simulated written statement of unauthorized debit (WSUD) and a fictional reference. Check **Returns**, exception files, suspense and unsettled items before closing the exercise. Deadlines, evidence and scheduling are simplified lab rules.

### Trace an ACH return from origin to reversal

1. Capture and approve an entry that reaches a receiving bank. Record the original trace, amount, receiver, effective date and originating batch.
2. Trigger a return scenario such as insufficient funds or account closed. At the RDFI, identify the return code and reason. Confirm which original entry it references. A receiving-bank return is a later event associated with an earlier forward entry.
3. Inspect **Returns** and the return file. Follow the return to the originating bank and find the matching original trace. Do not count the return file as a second forward payment.
4. Compare settlement advice and ledger entries for the forward and return groups. If the original credit was paid, the reversal should offset it. If the original was a debit collection, inspect the impact on the originator and receiver separately. Each posted journal must balance, even though a later return changes the net outcome.
5. For an NOC, inspect the corrected account or routing details and link them to the original. Record the change for a future draft. The NOC is informational and has no settlement amount.

### Reason about ACH file and settlement totals

```mermaid
flowchart TD
    F[File header] --> H[Batch header]
    H --> E1[Entry detail]
    E1 --> A1[Optional addenda]
    A1 --> E2[Next entry detail]
    E2 --> A2[Optional addenda]
    A2 --> C[Batch control]
    C --> H2[Next batch, if present]
    C --> FC[File control]
    FC --> PAD[All nines padding, if needed]
```

Some formats permit entries without addenda, so an addenda record may not follow every entry. Read record sequencing together with the application Explorer's annotations instead of assuming every batch has an identical shape.

Start with an entry count and direction. Sum credits separately from debits. Then compare the entry list with batch control totals and the file control total. Routing hashes and counts help detect a damaged or incomplete file, while the trace helps identify an individual entry. Padding records in a NACHA file are not entries.

After file validation, follow the operator's settlement groups. A group's cash movement can combine multiple entries for one participant pair and direction. Reconcile the group amount once, then explain its components by trace. Do not add the grouped reserve receipt to every underlying item as if each were a separate cash transfer. Customer posting can follow settlement processing, and suspense or unsettled listings can explain an incomplete group.

```mermaid
flowchart LR
    subgraph ODFI[Originating bank]
      A[Approved entries] --> B[Outbound batch and file]
      B --> C[Operator receipt]
      C --> D[Settlement group]
      D --> E[Originating customer or clearing postings]
    end
    B --> OP[Simulated ACH operator]
    OP --> R[RDFI distribution]
    R --> X[Receiving customer posting]
    R -->|Reject eligible item| RT[Return file]
    RT --> ODFI
    D --> CASH[Reserve cash receipt or debit]
```

For a two-entry payroll example of $125.50 and $74.50, the file has two credit entries totaling $200.00. The settlement group may represent that participant pair and direction as one $200.00 cash movement. At the customer level, inspect two credits. At the bank settlement level, inspect the grouped movement. These are different views of the same underlying activity.

### Compare ACH timing modes

```mermaid
timeline
    title Simplified scheduled ACH path
    section Originating bank
      Entry approved : Approved
      Eligible effective date : Effective date
    section Operator
      Acknowledgment : File received
      Distribution window : Entries sent to RDFI
      Settlement window : Grouped cash movement
    section Receiving bank
      Post or return : Customer outcome
```

The timeline is conceptual and has no exact elapsed-time scale. The application exposes the applicable simulated windows on the ACH windows page. An item can be approved yet wait for its effective date or the next enabled processing window.

The **ACH windows** page shows the simulated Eastern-time clock, current effective date eligibility and next teaching windows. Standard entries are scheduled for 8:30 a.m. ET on the applicable banking day in this profile. Same Day limits can vary with the effective date in the simulator. These are teaching controls, not an authoritative calendar or complete operator schedule.

In accelerated mode, workers advance eligible items on their normal processing ticks. In scheduled mode, acknowledgment and subsequent windows gate progress. Enabling scheduled windows applies at acknowledgment and preserves the submitted effective date. To study a late entry, note the original effective date, current Eastern time, eligible banking day, cutoff decision and eventual file date. Advancing the shared date makes eligible work possible but does not guarantee a worker ran or the operator accepted it.

## Check image processing

A check starts with a deposit at the **depository bank**. The **paying bank** holds the check writer's account. The lab presents the item through a simplified image cash letter (ICL). The MICR line identifies the paying side, while the account selected on the capture form identifies who receives the deposit.

### Generate and capture a $125.50 check

```mermaid
sequenceDiagram
    actor Depositor
    participant Web
    participant Check as CheckService
    participant Exchange as CheckImageExchangeSimulator
    participant PayBank as Paying bank
    Depositor->>Web: Upload front/back TIFF, amount and MICR
    Web->>Check: Queue captured deposit
    Check->>Check: Validate images and MICR
    Check->>Exchange: Send teaching cash letter
    Exchange->>PayBank: Resolve routing and account
    PayBank-->>Exchange: Settle or return item
    Exchange->>Web: Publish item result
    Web->>Web: Accept credit or remove provisional credit
```

1. Select **Bankers Bank** and open **Checks → TIFF generator**. Use the following seeded example if those accounts are available. Otherwise use the depositing and paying accounts shown in **How to create → Checks**.

   | Field | Example |
   |---|---|
   | Depositing account at Bankers Bank | `123456` |
   | Paying bank | First Oklahoma Bank |
   | Paying routing / account | `103000648` / `654321` |
   | Check number / amount | `1001` / $125.50 |
   | Teaching MICR line | `t103000648t 654321o 1001` |

2. Generate and download **both** front and back TIFFs with the paying details and amount. The generator produces synthetic 900 × 400 grayscale images. For a fresh standard run, change the check number in both the generator and MICR line if this item already settled.
3. Open **Capture check deposit**. Choose the depositing account, enter the depositor name and amount, paste the MICR line and select **Standard**. The lowercase `t` brackets the routing number and the lowercase `o` follows the account number. Enter these fields explicitly. The images do not populate the form.
4. Attach each side in the correct field and capture. Each file needs a `.tif` or `.tiff` extension, a TIFF header and a size of at most 2 MB. A malformed MICR line or invalid upload can fail on the form before any item exists.
5. Open the check details and refresh as processing runs. Compare the two filenames, sizes and hashes, then inspect the event timeline, readable cash-letter payload and ledger entries. Switch to **First Oklahoma Bank → Checks** to find the presented item.

### Interpret the item history

| State | What happened |
|---|---|
| `Captured` | The lab stored parsed magnetic ink character recognition (MICR) data and both images. The depositor has uncollected, unavailable provisional credit. |
| `Validated` | The check service rechecked the MICR and image inputs. |
| `ImageCashLetterCreated` → `SentToExchange` | The service built a teaching cash letter and sent it for exchange. |
| `PresentedToPayingBank` | The simulator looks up the bank and account, checks duplicate presentment and evaluates available funds. |
| `Settled` | The writer's account is debited, the depositor's credit is accepted and simulated bank balances move. |
| `Rejected` or `Returned` | A validation failure or paying-side decision ends the item and removes the provisional credit. Read the reason and check that there is no successful settlement for this attempt. |

For the successful example, the paying bank's master balance falls $125.50 and the depository bank's rises $125.50. The customer and clearing entries explain the same payment from each side.

| Bank | Debit | Credit |
|---|---|---|
| Paying bank | Writer's deposit liability $125.50 | Outgoing check clearing $125.50 |
| Depository bank | Incoming check clearing $125.50 | Depositor's deposit liability $125.50 |

Each bank balances independently. The four lines describe one $125.50 check. Compare the journal ID and item ID before adding amounts across rows.

### Exercise rejection, return and duplicate detection

- Submit valid capture inputs with **Invalid MICR** or **Poor image quality** selected to exercise service rejection. Compare the last event with a form-level input error.
- Choose **Paying bank returns** for a simulated insufficient-funds return (`R01`). A missing paying bank can produce `U01`, and a missing paying account can produce `R03`. A processed cash letter can contain a returned item.
- Select **Duplicate presentment** or repeat a settled combination of paying routing number, account, check number and amount. Look for `DUP`. Verify the original remains settled and the later attempt adds no second customer debit. The duplicate comparison uses the business fields, so changing only the image file will not create a fresh check.

The readable cash letter is inspired by X9.37/X9.100-187. The lab does not perform full TIFF quality certification, signature verification, fraud screening, legal substitute-check processing or production funds-availability calculations.

### Compare the original images and cash-letter record

```mermaid
flowchart TD
    CAP[Capture fields and MICR] --> V{Input validation}
    IMG[Front TIFF and back TIFF] --> V
    V -->|Malformed field or upload| FORM[Form error, no captured item]
    V -->|Accepted capture| STORED[Image records and hashes]
    STORED --> CHECK[CheckService revalidation]
    CHECK -->|Bad MICR or image scenario| REJ[Rejected and provisional credit removed]
    CHECK --> ICL[Teaching image cash letter]
    ICL --> PB{Paying bank lookup and decision}
    PB -->|Account and funds accepted| SET[Settled and customer journals]
    PB -->|Missing, underfunded or duplicate| RET[Returned with reason and credit removed]
```

The capture form records the uploaded front and back as separate image records. Their hashes let you distinguish byte-identical images even when filenames differ. The MICR and business fields identify the item the simulator processes. The generated cash-letter payload makes those fields visible in an exchange-oriented record. Compare its check number, amount, routing and account with the capture form before interpreting the paying-bank decision.

If a capture fails field validation, there may be no durable check item to inspect. If capture succeeds but image analysis fails, use the item timeline to locate the rejection. If presentment completes with a return, the cash letter may still be marked processed because the exchange handled the letter even though one item did not settle. Read the item's status and return reason separately from the cash-letter status.

When comparing balances, keep the deposited amount in the provisional or pending-credit category until acceptance. On a return, the pending credit is removed. For a settled item, confirm the paying customer's debit, depositor's accepted credit and each bank's clearing entries. A check number alone is not enough to identify a duplicate. This lab's duplicate rule also considers paying routing number, paying account and amount.

The four ledger lines in the example can be read as two balanced bank journals:

```mermaid
flowchart LR
    subgraph Paying bank
      P1[Debit writer deposit liability $125.50] --> P2[Credit outgoing clearing $125.50]
    end
    subgraph Depository bank
      D1[Debit incoming clearing $125.50] --> D2[Credit depositor liability $125.50]
    end
    P2 -. simulated interbank settlement .-> D1
```

The dashed connection represents the modeled bank-to-bank value movement. Each bank's debit and credit total matches within its own journal. Do not combine the paying and depository journals into a single customer-level entry.

## Operations and troubleshooting

**Payment desk** (`/PaymentDesk`) covers wires and ACH. Its queue shows up to the latest 100 bank-visible items of each type. Forecasts and reconciliation controls cover the bank more broadly. Use **Checks** for individual check images, cash letters and ledger evidence.

| Symptom | Next step |
|---|---|
| Nothing changes after submission | Confirm the active bank, owner of the next decision and latest saved event. Check approval and compliance before inspecting queue depth, the web outbox dispatcher and workers. |
| A wire has a network decision but no local posting | Compare network reconciliation, the master-account statement and bank journal by correlation ID. Allow delayed messages to arrive. Check MessageManager and the relevant rail simulator. |
| An ACH entry remains batched | Check the effective date, cutoff, company review and operator window. Verify AchService, MessageManager and FedAchSimulator are running. |
| A check stays captured or sent | Check CheckService for validation and cash-letter creation, then CheckImageExchangeSimulator for presentment. Inspect the item timeline for a rejection or return. |
| Totals seem inconsistent | Separate holds, provisional credits, posted balances and settlement cash. Compare like dates and bank scopes. Match ACH groups to their entries and identify any later returns. |

**Advancing the shared clock affects every bank.** The next-date action can make future ACH work eligible. Allow workers to run between advances. The short file cutoff and certain delivery delays still use wall time. Advancing the date does not force completion.

### Triage in a consistent order

```mermaid
flowchart TD
    I[Find the item and bank scope] --> ID[Record its correlation, trace or check ID]
    ID --> EV[Read the latest durable event]
    EV --> DEC{Waiting for a decision?}
    DEC -->|Yes| OWNER[Identify maker, approver, compliance or operations owner]
    DEC -->|No| TRAN{Waiting for transport or worker?}
    TRAN -->|Yes| Q[Check outbox, relevant queue and service]
    TRAN -->|No| POST[Compare settlement and customer posting]
    OWNER --> VERIFY[Recheck status after the decision]
    Q --> VERIFY
    POST --> BAL[Match journal and account balance]
    VERIFY --> EV
```

When investigating a suspected duplicate, record the existing item identifiers and compare amounts, destination and business references before taking action. A missing response can leave the first attempt unresolved. A second instruction can create a second valid payment if the first later completes.

For a busier exercise, use the [wire traffic studio](../README.md#live-wire-traffic-studio) or [ACH city studio](../README.md#ach-city-studio-and-expanded-lab-customers). Record a baseline before starting traffic. Use the Operations inbox for follow-up and the Payment desk reconciliation export for bank-scoped evidence. That export is generated from the simulator's own records.

Finish by explaining one successful item and one exception per rail. For each, identify who initiated it, who made the next decision, which message or file carried it, what settled, what posted and which evidence rules out a duplicate. If any answer is still unknown, record the last confirmed event and the next person or service responsible.
