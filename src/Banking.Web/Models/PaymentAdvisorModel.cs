using Banking.Domain;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.Rendering;
using System.ComponentModel.DataAnnotations;

namespace Banking.Web.Models;

public sealed class PaymentAdvisorModel
{
    [Display(Name = "Pay from")] public Guid AccountId { get; set; }
    [Display(Name = "Recipient bank")] public Guid DestinationId { get; set; }
    [Range(typeof(decimal), "0.01", "999999999999.99")]
    [Display(Name = "Amount (USD)")] public decimal Amount { get; set; } = 5000m;
    [Display(Name = "Delivery within minutes (optional)"), Range(1, 525600)]
    public int? Minutes { get; set; }
    [EnumDataType(typeof(RoutingPreference))]
    public RoutingPreference Preference { get; set; }
    [BindNever] public List<SelectListItem> Accounts { get; set; } = [];
    [BindNever] public List<SelectListItem> Destinations { get; set; } = [];
    [BindNever] public DateTimeOffset Now { get; set; }
    [BindNever] public RoutingAdvice? Advice { get; set; }
}
