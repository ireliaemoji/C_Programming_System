using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

public sealed class AccountPasswordHasher(IOptions<PasswordHasherOptions> options) : PasswordHasher<UserRecord>(options)
{
    public override PasswordVerificationResult VerifyHashedPassword(UserRecord user, string hashedPassword, string providedPassword)
    {
        if (!hashedPassword.StartsWith("v1$", StringComparison.Ordinal))
            return base.VerifyHashedPassword(user, hashedPassword, providedPassword);

        var parts = hashedPassword.Split('$');
        if (parts.Length != 4 || parts[1] != "120000") return PasswordVerificationResult.Failed;
        try
        {
            var expected = Convert.FromBase64String(parts[3]);
            var salt = Convert.FromBase64String(parts[2]);
            if (salt.Length != 16 || expected.Length != 32) return PasswordVerificationResult.Failed;
            var actual = Rfc2898DeriveBytes.Pbkdf2(providedPassword, salt, 120_000, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected)
                ? PasswordVerificationResult.SuccessRehashNeeded
                : PasswordVerificationResult.Failed;
        }
        catch (FormatException) { return PasswordVerificationResult.Failed; }
    }
}

public sealed class AccountAuthentication(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    AccountStore accounts) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "Bearer";
    public const string SessionClaim = "cexam:session";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var authorization = Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return AuthenticateResult.NoResult();

        var token = authorization[7..].Trim();
        if (token.Length != 64 || !token.All(Uri.IsHexDigit))
            return AuthenticateResult.Fail("Invalid session.");

        var user = await accounts.FindSessionAsync(token, Context.RequestAborted);
        if (user is null) return AuthenticateResult.Fail("Invalid or expired session.");

        Claim[] claims =
        [
            new(ClaimTypes.NameIdentifier, user.Id.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, user.Username),
            new(ClaimTypes.Role, user.Role),
            new(SessionClaim, Convert.ToHexString(AccountStore.HashToken(token)))
        ];
        var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, SchemeName));
        return AuthenticateResult.Success(new AuthenticationTicket(principal, SchemeName));
    }
}
