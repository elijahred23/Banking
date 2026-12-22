using System.Security.Claims;

namespace Banking.Web;

internal static class BankSecurity
{
    public const string BankIdClaim = "bank_id";
    public const string AllPermissionsClaim = "all_permissions";
    public const string PaymentCreator = "PaymentCreator";
    public const string PaymentApprover = "PaymentApprover";
    public const string ComplianceOfficer = "ComplianceOfficer";
    public const string NetworkOperator = "NetworkOperator";
    public const string Operations = "Operations";

    public static Guid BankId(this ClaimsPrincipal user) =>
        Guid.TryParse(user.FindFirstValue(BankIdClaim), out var bankId)
            ? bankId : throw new InvalidOperationException("The signed-in user has no bank assignment.");

    private static readonly Dictionary<string, string> PersonaRoles = new()
    {
        ["maker"] = PaymentCreator,
        ["approver"] = PaymentApprover,
        ["compliance"] = ComplianceOfficer,
        ["operations"] = Operations,
        ["network"] = NetworkOperator
    };

    public static string[]? ResolveRoles(string persona) => persona == "all"
        ? PersonaRoles.Values.ToArray()
        : PersonaRoles.TryGetValue(persona, out var role) ? [role] : null;

    public static bool HasAllPermissions(this ClaimsPrincipal user) =>
        PersonaRoles.Values.All(user.IsInRole);

    // Upgrade signed All permissions tickets issued before a role was added.
    public static bool RefreshAllPermissions(ClaimsPrincipal user)
    {
        if (user.Identity is not ClaimsIdentity { IsAuthenticated: true } identity
            || !identity.HasClaim(AllPermissionsClaim, "true")) return false;

        var missing = PersonaRoles.Values.Where(role => !user.IsInRole(role)).ToArray();
        foreach (var role in missing)
            identity.AddClaim(new Claim(identity.RoleClaimType, role));
        return missing.Length > 0;
    }
}
