using System.Globalization;
using System.Xml;
using System.Xml.Linq;

namespace Banking.Domain;

public sealed record OutgoingWireImport(PaymentRail Rail, string Sender, string Receiver,
    string Debtor, string DebtorAccount, string Beneficiary, string BeneficiaryAccount,
    decimal Amount, string Reference)
{
    public const int MaxLength = 65536;

    public static OutgoingWireImport Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml.Trim()), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxLength
        });
        XElement root;
        try { root = XElement.Load(reader); }
        catch (XmlException) { throw new FormatException("Enter well-formed XML without a DTD (maximum 65,536 characters)."); }

        XNamespace p = IsoMessageService.Pacs008Namespace;
        XNamespace h = IsoMessageService.HeaderNamespace;
        XNamespace envelope = IsoMessageService.EnvelopeNamespace;
        var wrapped = root.Name == envelope + "Message";
        if (root.DescendantsAndSelf().Count(e => e.Name.LocalName == "Document") != 1 ||
            root.DescendantsAndSelf().Count(e => e.Name.LocalName == "CdtTrfTxInf") != 1 ||
            root.Elements().Count() != (wrapped ? 2 : 1))
            throw new FormatException("Provide one pacs.008 Document with a single transfer.");

        var doc = wrapped ? One(root, p + "Document") : root;
        if (doc.Name != p + "Document" || doc.Elements().Count() != 1)
            throw new FormatException("Expected a pacs.008.001.08 Document.");
        var payment = One(doc, p + "FIToFICstmrCdtTrf");
        if (Field(One(payment, p + "GrpHdr"), "NbOfTxs") != "1")
            throw new FormatException("NbOfTxs must be 1.");
        var tx = One(payment, p + "CdtTrfTxInf");
        var amount = One(tx, p + "IntrBkSttlmAmt");
        var value = Field(tx, "IntrBkSttlmAmt");
        if ((string?)amount.Attribute("Ccy") != "USD" ||
            !decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var usd) ||
            usd is < 0.01m or > 999999999.99m || (value.Contains('.') && value.Length - value.IndexOf('.') > 3))
            throw new FormatException("Enter a USD settlement amount from 0.01 to 999999999.99 with at most two decimal places.");

        var sender = One(One(tx, p + "DbtrAgt"), p + "FinInstnId");
        var receiver = One(One(tx, p + "CdtrAgt"), p + "FinInstnId");
        var header = wrapped ? One(root, h + "AppHdr") : null;
        var rail = header is null
            ? (sender.Element(p + "BICFI") is null ? PaymentRail.Fedwire : PaymentRail.SwiftCbprPlus)
            : Field(header, "BizSvc") switch
            {
                "fedwire-lab" => PaymentRail.Fedwire,
                FedNowProfile.BusinessService => PaymentRail.FedNow,
                CbprPlusProfile.BusinessService => PaymentRail.SwiftCbprPlus,
                _ => throw new FormatException("Unsupported lab business service.")
            };

        string Agent(XElement institution)
        {
            var ns = institution.Name.Namespace;
            if (institution.Element(ns + "BICFI") != null && institution.Element(ns + "ClrSysMmbId") != null)
                throw new FormatException("Use one bank identifier per agent.");
            return rail == PaymentRail.SwiftCbprPlus ? Field(institution, "BICFI")
                : Field(institution, "ClrSysMmbId", "MmbId");
        }
        var from = Agent(sender);
        var to = Agent(receiver);
        if (header != null && (Field(header, "MsgDefIdr") != "pacs.008.001.08" ||
            Agent(One(One(One(header, h + "Fr"), h + "FIId"), h + "FinInstnId")) != from ||
            Agent(One(One(One(header, h + "To"), h + "FIId"), h + "FinInstnId")) != to))
            throw new FormatException("The application header must match the payment type and agents.");

        string Account(string name)
        {
            var id = One(One(tx, p + name), p + "Id");
            if (id.Elements().Count() != 1) throw new FormatException($"Expected one {name} identifier.");
            return id.Element(p + "IBAN") != null ? Field(id, "IBAN") : Field(id, "Othr", "Id");
        }
        return new(rail, from, to, Field(tx, "Dbtr", "Nm"), Account("DbtrAcct"),
            Field(tx, "Cdtr", "Nm"), Account("CdtrAcct"), usd, Field(tx, "PmtId", "EndToEndId"));
    }

    private static XElement One(XElement parent, XName name) =>
        parent.Elements(name).Take(2).ToArray() is [var element] ? element
            : throw new FormatException($"Expected exactly one {name.LocalName} in {parent.Name.LocalName}.");

    private static string Field(XElement parent, params string[] path)
    {
        foreach (var name in path) parent = One(parent, parent.Name.Namespace + name);
        if (parent.HasElements || string.IsNullOrWhiteSpace(parent.Value))
            throw new FormatException($"Enter a text value for {parent.Name.LocalName}.");
        return parent.Value.Trim();
    }
}
