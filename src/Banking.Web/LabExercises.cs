using System.Security.Cryptography;
using Banking.Domain;
using Banking.Infrastructure;
using Banking.Infrastructure.Checks;
using Microsoft.EntityFrameworkCore;
using static Banking.Domain.LabPolicy;

namespace Banking.Web;

internal sealed partial class LabTick
{
    private async Task<bool> SwiftRoute(Guid destination, IQueryable<LabProfile> peers)
    {
        var edges = await db.CorrespondentRelationships.AsNoTracking()
            .Where(x => x.IsActive && x.CurrencyCode == "USD" && x.Rail == CorrespondentRails.Swift).ToListAsync(token);
        ResolvedPaymentRoute route;
        try { route = CorrespondentRoutingPolicy.Resolve(edges, bank, destination, "USD", CorrespondentRails.Swift); }
        catch (InvalidOperationException) { return false; }
        var participants = route.Steps.Select(x => x.ToBankId).ToArray();
        return await peers.CountAsync(x => participants.Contains(x.BankId), token) == participants.Length
            && await db.Banks.CountAsync(x => participants.Contains(x.Id) && x.SwiftEnabled, token) == participants.Length;
    }

    private async Task GenerateExercise(IQueryable<LabProfile> peers, int slot, decimal used, string key)
    {
        async Task Wait(string why) => await Record("Wait", Maker, why, $"{key}:{p.Rail}:{why}", rail: p.Rail);
        if (p.Rail == "Request") peers = peers.Where(x => x.Scenario == "Accept" || x.Scenario == "Decline" || x.Scenario == "Expire");
        var swift = p.Rail == "SwiftCbprPlus";
        var source = await db.Accounts.Include(a => a.Customer).ThenInclude(c => c.Bank)
            .Where(a => a.Customer.BankId == bank && a.Status == AccountStatus.Open)
            .OrderByDescending(a => a.Balance - a.HeldBalance).ThenBy(a => a.Id).FirstOrDefaultAsync(token);
        if (source == null || (!swift && source.Customer.Bank.CountryCode != "US"))
        {
            await Wait("Requires an open local account and an eligible country");
            return;
        }
        var sender = source.Customer.Bank;
        var amount = Math.Min(10m, decimal.Floor((p.DailyValue - used) * 100) / 100);
        if (!Fits(p, slot, used, amount)) { await Wait("Insufficient daily budget"); return; }
        var banks = await db.Banks.Where(b => peers.Any(x => x.BankId == b.Id)
                && (swift ? b.CountryCode != sender.CountryCode : b.CountryCode == "US"))
            .OrderBy(b => b.RoutingNumber).ToListAsync(token);
        foreach (var target in banks)
        {
            var party = LabBeneficiary.Primary(target.RoutingNumber);
            if (party == null || p.Rail == "Check" && !AbaRoutingValidator.IsValid(target.RoutingNumber)) continue;
            if (swift && (!sender.SwiftEnabled || target.CountryCode != "US" && !CbprPlusProfile.IsValidIban(party.Account)
                || !await SwiftRoute(target.Id, peers))) continue;
            if (!await db.Accounts.AnyAsync(a => a.Customer.BankId == target.Id && a.AccountNumber == party.Account
                && a.Status == AccountStatus.Open, token)) continue;
            if (p.Maker == Suggest)
            {
                await Record("Suggest", Maker, $"Prepare {p.Rail} {p.Scenario} for {amount:C} with {target.Name}.",
                    key + ":proposal", rail: p.Rail);
                return;
            }
            if (p.Rail == "Request")
            {
                await Request(source, target, party, amount, key);
                return;
            }
            if (p.Rail == "Check")
            {
                await Capture(source, target, party, amount, key, slot);
                return;
            }
            var rail = swift ? PaymentRail.SwiftCbprPlus : PaymentRail.Fedwire;
            if (!CanSend(sender, amount, rail) || !AccountAvailabilityPolicy.CanDebit(source, amount))
            {
                await Wait("Check account availability and liquidity");
                return;
            }
            var wire = new WireTransfer { BankId = bank, SenderBankId = bank, ReceiverBankId = target.Id,
                FromAccountId = source.Id, SenderName = source.Customer.Name, ReceiverName = party.Name,
                BeneficiaryAccountNumber = party.Account, Amount = amount, Rail = rail, CreatedBy = Maker,
                CreatedDate = now, Direction = WireDirection.Outgoing, Status = WireStatus.PendingApproval,
                TransferType = WireTransferType.CustomerCreditTransfer,
                Scenario = p.Scenario == "Reject" ? ProcessingScenario.FedRejects : ProcessingScenario.Standard };
            wire.CustomerReference = $"LAB{wire.Id:N}";
            wire.Events.Add(new WireEvent { EventType = "Created", Description = $"Lab {p.Scenario} exercise awaiting independent approval." });
            LabWireCommands.Submit(db, bank, wire, source, sender, target);
            await Record("Generate", Maker, p.Scenario, key, wire.Id, wire.CorrelationId, after: "PendingApproval",
                amount: amount, rail: rail.ToString());
            return;
        }
        await Wait(swift ? "Need a cross-border USD route with enabled and enrolled SWIFT participants"
            : "Need an enrolled US counterparty with published lab instructions");
    }

    private async Task Capture(Account source, Bank payer, LabBeneficiary party, decimal amount, string key, int slot)
    {
        var draft = await History.SingleOrDefaultAsync(x => x.Key == key + ":check", token);
        if (draft == null)
        {
            await Record("Prepare check", Maker, p.Scenario, key + ":check", source.Id, payer.Id,
                amount: amount, rail: "Check");
            return;
        }
        if (draft.Actor != Maker || draft.ItemId != source.Id || draft.Correlation != payer.Id
            || draft.Amount != amount || draft.Reason != p.Scenario || p.Approver != Automatic)
        {
            await Record(p.Approver == Suggest ? "Suggest" : "Wait", Approver,
                "Check the original deposit terms and independent approver grant.", key + ":review", rail: "Check");
            return;
        }
        var number = $"{date:yyMMdd}{source.Customer.Bank.RoutingNumber[^4..]}{slot:D3}";
        var parsed = MicrParser.Parse($"t{payer.RoutingNumber}t {party.Account}o {number}");
        var deposit = new CheckDeposit { DepositoryBankId = bank, PayingBankId = payer.Id,
            DepositingAccountId = source.Id, DepositorName = source.Customer.Name,
            PayingRoutingNumber = parsed.RoutingNumber, PayingAccountNumber = parsed.AccountNumber,
            CheckNumber = parsed.CheckNumber, RawMicrLine = parsed.NormalizedLine, Amount = amount, CreatedDate = now,
            Scenario = p.Scenario switch { "Return" => CheckProcessingScenario.PayingBankReturns,
                "Duplicate" => CheckProcessingScenario.DuplicatePresentment, _ => CheckProcessingScenario.Standard } };
        foreach (var side in new[] { CheckImageSide.Front, CheckImageSide.Back })
        {
            var bytes = CheckTiffGenerator.Generate(side, payer.RoutingNumber, party.Account, number, amount);
            var name = $"lab-{number}-{side}.tiff";
            TiffImageValidator.Validate(name, "image/tiff", bytes);
            deposit.Images.Add(new CheckImage { CheckDepositId = deposit.Id, Side = side, Format = CheckImageFormat.Tiff,
                FileName = name, ContentType = "image/tiff", Content = bytes, SizeBytes = bytes.Length,
                Sha256Hash = Convert.ToHexString(SHA256.HashData(bytes)) });
        }
        deposit.Events.Add(new CheckEvent { EventType = "Captured", Description = "Lab check approved for image exchange. Credit remains provisional." });
        AccountAvailabilityPolicy.PlaceProvisionalCredit(source, amount);
        db.CheckDeposits.Add(deposit);
        db.OutboxMessages.Add(Outbox.Message(Queues.CheckDepositCreated, new CheckDepositCreated(deposit.Id), bank));
        await Record("Generate", Approver, p.Scenario, key, deposit.Id, deposit.CorrelationId,
            after: "Captured", amount: amount, rail: "Check");
    }

    private async Task DraftCases(IQueryable<LabProfile> peers)
    {
        var fixtures = History.Where(x => x.Step == "Generate" && x.Actor == Maker
            && (x.Reason == "Investigate" || x.Reason == "Cancel"));
        var work = await (from w in db.WireTransfers
                          join f in fixtures on w.Id equals f.ItemId
                          where w.BankId == bank && w.CreatedBy == Maker && w.CorrelationId == f.Correlation
                            && w.Rail == PaymentRail.Fedwire && peers.Any(peer => peer.BankId == w.ReceiverBankId)
                            && !History.Any(h => h.ItemId == w.Id && (h.Step == "Takeover" || h.Step == "Draft reply"))
                          select new { Wire = w, f.Reason }).ToListAsync(token);
        foreach (var row in work)
        {
            var wire = row.Wire;
            var type = row.Reason == "Cancel" ? WireCaseType.ReturnRequest : WireCaseType.Investigation;
            if (!(type == WireCaseType.ReturnRequest ? WireCasePolicy.CanRequestReturn(wire) : WireCasePolicy.CanInvestigate(wire))) continue;
            var text = Draft(wire, type);
            if (!await Record("Draft reply", Operations, text, $"draft:{wire.Id}", wire.Id, wire.CorrelationId)) continue;
            db.OperationsCases.Add(new OperationsCase { BankId = bank, Reference = wire.Id.ToString(), Rail = "Fedwire",
                CaseType = "LabReply", Summary = text, DueDate = now.AddHours(1), CreatedDate = now, UpdatedDate = now });
        }
        var due = await db.OperationsCases.Where(c => c.BankId == bank && c.CaseType == "LabReply"
            && c.Status != OperationsCaseStatus.Resolved && c.DueDate <= now.AddMinutes(15)
            && c.Severity < OperationsCaseSeverity.High).ToListAsync(token);
        foreach (var item in due)
        {
            if (!Guid.TryParse(item.Reference, out var id) || !await fixtures.AnyAsync(f => f.ItemId == id, token)
                || await History.AnyAsync(h => h.ItemId == id && h.Step == "Takeover", token)) continue;
            if (!await Record("Review due", Operations, $"Draft reply due {item.DueDate:u}. Verify the current outcome.",
                $"draft-due:{item.Id}", id)) continue;
            item.Severity = OperationsCaseSeverity.High;
            item.UpdatedDate = now;
        }
    }
}
