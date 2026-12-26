using System.Xml.Linq;
using Banking.Domain;
using Banking.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static Banking.Domain.LabPolicy;
using static Banking.Web.RequestMessages;

namespace Banking.Web;

internal static class RequestMessages
{
    public static void AddExchangeMessages(MessageExchange exchange,
        IReadOnlyList<CreatedWireIsoMessage> messages)
    {
        exchange.Messages = messages.Select(x => new IsoMessage
        {
            MessageExchangeId = exchange.Id, MessageType = x.MessageType,
            Direction = x.Direction, XmlPayload = x.XmlPayload
        }).ToList();
    }

    public static string ReadPaymentAccount(string xml, string accountElement)
    {
        var account = XDocument.Parse(xml).Descendants()
            .First(x => x.Name.LocalName == accountElement);
        return account.Descendants().First(x => x.Name.LocalName == "Id" && !x.HasElements)
            .Value.Trim();
    }

    public static string ReadPaymentParty(string xml, string partyElement)
    {
        var party = XDocument.Parse(xml).Descendants()
            .First(x => x.Name.LocalName == partyElement);
        return party.Descendants().First(x => x.Name.LocalName == "Nm").Value.Trim();
    }

}

internal sealed partial class LabTick
{
    private static readonly INonValueMessageWorkflowService Messages =
        new NonValueMessageWorkflowService(new IsoMessageService());

    private async Task Request(Account creditor, Bank debtor, LabBeneficiary party, decimal amount, string key)
    {
        var exchange = new MessageExchange
        {
            BankId = bank, CounterpartyBankId = debtor.Id, Type = MessageExchangeType.RequestForPayment,
            Status = MessageExchangeStatus.Submitted, Rail = PaymentRail.Fedwire,
            Subject = $"Lab request {amount:C}", Details = $"Lab invoice {date:yyyy-MM-dd}",
            AccountNumber = creditor.AccountNumber, Amount = amount, CreatedDate = now, UpdatedDate = now
        };
        AddExchangeMessages(exchange, Messages.CreateRequestForPayment(exchange.Id, creditor.Customer.Bank, debtor,
            creditor.Customer.Name, creditor.AccountNumber, party.Name, party.Account, amount, exchange.Details, exchange.Rail));
        db.MessageExchanges.Add(exchange);
        await Record("Request", Maker, "pain.013 acknowledged. Awaiting the debtor decision.", key,
            exchange.Id, debtor.Id, after: "Submitted", amount: amount, rail: "Request");
    }

    private async Task Respond(IQueryable<LabProfile> peers)
    {
        if (p.State != "Running" || p.Day.HasValue && p.Day != date && (!p.Continuous || p.Day > date)
            || p.Continuous && !AchBusinessCalendar.IsBankingDay(date) || p.Approver == Manual || p.Scenario is not ("Accept" or "Decline" or "Expire")) return;
        var exchange = await db.MessageExchanges.Include(x => x.Bank).Include(x => x.CounterpartyBank).Include(x => x.Messages)
            .Where(x => x.CounterpartyBankId == bank && x.Status == MessageExchangeStatus.Submitted
                && x.Type == MessageExchangeType.RequestForPayment && x.Rail == PaymentRail.Fedwire
                && peers.Any(peer => peer.BankId == x.BankId && peer.Scenario == "Normal")
                && db.Set<LabDecision>().Any(d => d.BankId == x.BankId && d.Step == "Request" && d.ItemId == x.Id
                    && d.Actor == Maker && d.Correlation == bank && d.Amount == x.Amount)
                && !History.Any(d => d.ItemId == x.Id && d.Step == "Takeover"))
            .OrderBy(x => x.CreatedDate).ThenBy(x => x.Id).FirstOrDefaultAsync(token);
        if (exchange == null || exchange.Amount is not decimal amount || amount is <= 0 or > 250) return;
        var id = exchange.Id;
        var expired = now >= exchange.CreatedDate + RequestLifetime;
        if (p.Scenario == "Expire" && !expired)
        {
            await Record("Wait", Approver, $"Request expires at {exchange.CreatedDate + RequestLifetime:u}.",
                $"expiry:{id}", id, rail: "Request");
            return;
        }
        var accept = !expired && p.Scenario == "Accept";
        if (p.Approver == Suggest || accept && p.Maker == Suggest)
        {
            await Record("Suggest", Approver, expired ? "Reject expired request" : p.Scenario + " lab request",
                $"request?:{id}:{expired}", id, rail: "Request");
            return;
        }
        var debtor = exchange.CounterpartyBank!;
        WireTransfer? wire = null;
        if (accept)
        {
            if (p.Maker != Automatic) return;
            var request = exchange.Messages.Single(x => x.MessageType == "pain.013");
            var number = ReadPaymentAccount(request.XmlPayload, "DbtrAcct");
            var target = ReadPaymentAccount(request.XmlPayload, "CdtrAcct");
            var account = await db.Accounts.Include(x => x.Customer)
                .SingleOrDefaultAsync(x => x.Customer.BankId == bank && x.AccountNumber == number, token);
            var today = History.Where(x => x.Day == date && (x.Step == "Generate" || x.Step == "Request"));
            var pending = await db.WireTransfers.CountAsync(w => w.BankId == bank && w.CreatedBy == Maker
                && w.Status != WireStatus.Settled && w.Status != WireStatus.Rejected && w.Status != WireStatus.Returned, token);
            if (account == null || !AccountAvailabilityPolicy.CanDebit(account, amount) || !CanSend(debtor, amount, exchange.Rail)
                || pending >= p.Pending || !Fits(p, await today.CountAsync(token), await today.SumAsync(x => x.Amount, token), amount)
                || target != exchange.AccountNumber || !await db.Accounts.AnyAsync(a => a.Customer.BankId == exchange.BankId
                    && a.AccountNumber == target && a.Status == AccountStatus.Open, token))
            {
                await Record("Wait", Approver, "Check request funds, customer accounts and daily limits.",
                    $"request-wait:{id}", id, rail: "Request");
                return;
            }
            wire = new WireTransfer { BankId = bank, SenderBankId = bank, ReceiverBankId = exchange.BankId,
                FromAccountId = account.Id, SenderName = account.Customer.Name, ReceiverName = ReadPaymentParty(request.XmlPayload, "Cdtr"),
                BeneficiaryAccountNumber = target, Amount = amount, CreatedBy = Maker, CreatedDate = now,
                CustomerReference = $"RFP-{id:N}"[..35], Direction = WireDirection.Outgoing, Status = WireStatus.PendingApproval,
                Rail = exchange.Rail, TransferType = WireTransferType.CustomerCreditTransfer };
            wire.Events.Add(new WireEvent { EventType = "Created", Description = $"Lab request {id} accepted. Awaiting payment release." });
            LabWireCommands.Submit(db, bank, wire, account, debtor, exchange.Bank);
            await Record("Generate", Maker, "Request payment", $"request-payment:{id}", wire.Id, wire.CorrelationId,
                after: "PendingApproval", amount: amount, rail: "Fedwire");
        }
        var reason = expired ? "Lab request expired" : accept ? "Accepted for separate approval" : "Debtor declined";
        var reply = Messages.CreateRequestForPaymentResponse(id, exchange.Bank, debtor, exchange.Rail, accept, reason);
        db.IsoMessages.Add(new IsoMessage { MessageExchangeId = id, MessageType = reply.MessageType,
            Direction = reply.Direction, XmlPayload = reply.XmlPayload });
        exchange.Status = accept ? MessageExchangeStatus.Responded : MessageExchangeStatus.Rejected;
        exchange.UpdatedDate = now;
        await Record("Response", Approver, reason, $"response:{id}", id, wire?.Id,
            after: expired ? "Expired" : exchange.Status.ToString(), rail: "Request");
    }
}
