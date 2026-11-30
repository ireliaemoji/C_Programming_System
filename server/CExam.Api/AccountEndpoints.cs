using System.Net;
using System.Net.Mail;
using System.Security.Claims;
using System.Text.Json;

public sealed record LocalAccountOptions(string? Outbox);

public static class AccountEndpoints
{
    private const string VerifyPurpose = "verify";
    public const string ResetPurpose = "reset";
    private const string InvalidCode = "验证码无效或已过期，请重新获取。";

    public static void MapAccounts(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");
        var limited = auth.MapGroup("").RequireRateLimiting("account");
        limited.MapPost("/login", async (LoginRequest request, AccountStore accounts, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Trim().Length > 64 ||
                string.IsNullOrEmpty(request.Password) || request.Password.Length > 1024)
                return Results.Unauthorized();

            var login = await accounts.LoginAsync(request.Username.Trim(), request.Password, ct);
            if (login.EmailPending) return Results.Conflict(new { message = "请先验证邮箱。" });
            return login.Session is null ? Results.Unauthorized() : Results.Ok(login.Session);
        });

        limited.MapPost("/register", async (RegisterRequest request, HttpContext context, LocalAccountOptions local, AccountStore accounts, CancellationToken ct) =>
        {
            if (!LocalEnabled(context, local)) return Results.NotFound();
            var username = request.Username?.Trim();
            if (string.IsNullOrWhiteSpace(username) || username.Length > 64 || !ValidPassword(request.Password))
                return Results.BadRequest(new { message = "用户名不能为空且密码须为 8 至 1024 位。" });

            var email = NormalizeEmail(request.Email);
            if (request.Email is not null && email is null)
                return Results.BadRequest(new { message = "请输入有效邮箱。" });

            var id = await accounts.RegisterAsync(username, request.Password, email, ct);
            if (id is null) return Results.Conflict(new { message = "用户名或邮箱已存在。" });
            if (email is not null) await DeliverCodeAsync(accounts, local.Outbox!, email, VerifyPurpose, ct);
            return Results.Ok(new { id, verificationRequired = email is not null });
        });

        limited.MapPost("/email-code", async (EmailCodeRequest request, HttpContext context, LocalAccountOptions local, AccountStore accounts, CancellationToken ct) =>
        {
            if (!LocalEnabled(context, local)) return Results.NotFound();
            var email = NormalizeEmail(request.Email);
            if (email is null || request.Purpose is not (VerifyPurpose or ResetPurpose))
                return Results.BadRequest(new { message = "邮箱或验证码用途无效。" });

            await DeliverCodeAsync(accounts, local.Outbox!, email, request.Purpose, ct);
            return Results.Accepted();
        });

        limited.MapPost("/verify-email", async (VerifyEmailRequest request, HttpContext context, LocalAccountOptions local, AccountStore accounts, CancellationToken ct) =>
        {
            if (!LocalEnabled(context, local)) return Results.NotFound();
            var email = NormalizeEmail(request.Email);
            return email is not null && ValidCode(request.Code) &&
                await accounts.ConsumeCodeAsync(email, VerifyPurpose, request.Code, null, ct)
                ? Results.Ok() : Results.BadRequest(new { message = InvalidCode });
        });

        limited.MapPost("/reset-password", async (ResetPasswordRequest request, HttpContext context, LocalAccountOptions local, AccountStore accounts, CancellationToken ct) =>
        {
            if (!LocalEnabled(context, local)) return Results.NotFound();
            var email = NormalizeEmail(request.Email);
            if (!ValidPassword(request.NewPassword))
                return Results.BadRequest(new { message = "新密码须为 8 至 1024 位。" });

            return email is not null && ValidCode(request.Code) &&
                await accounts.ConsumeCodeAsync(email, ResetPurpose, request.Code, request.NewPassword, ct)
                ? Results.Ok() : Results.BadRequest(new { message = InvalidCode });
        });

        var authenticated = auth.MapGroup("").RequireAuthorization();
        authenticated.MapGet("/session", (ClaimsPrincipal user) =>
            Results.Ok(new { username = user.Identity!.Name, role = user.FindFirstValue(ClaimTypes.Role) }));
        authenticated.MapPost("/logout", async (HttpRequest request, AccountStore accounts, CancellationToken ct) =>
        {
            await accounts.RevokeSessionAsync(request.Headers.Authorization.ToString()[7..].Trim(), ct);
            return Results.NoContent();
        });
    }

    public static long UserId(this ClaimsPrincipal user) =>
        long.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!, System.Globalization.CultureInfo.InvariantCulture);

    private static bool LocalEnabled(HttpContext context, LocalAccountOptions local) =>
        !string.IsNullOrWhiteSpace(local.Outbox) &&
        context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote);

    private static bool ValidPassword(string? password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length is >= 8 and <= 1024;

    private static bool ValidCode(string? code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);

    private static string? NormalizeEmail(string? value)
    {
        var email = value?.Trim();
        return email is { Length: <= 254 } && MailAddress.TryCreate(email, out var address) && address.Address == email
            ? email.ToLowerInvariant() : null;
    }

    private static async Task DeliverCodeAsync(AccountStore accounts, string outbox, string email, string purpose, CancellationToken ct)
    {
        var code = await accounts.IssueCodeAsync(email, purpose, ct);
        if (code is null) return;

        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(outbox, id + ".json");
        Directory.CreateDirectory(outbox);
        var message = JsonSerializer.Serialize(new { to = email, purpose, code });
        await File.WriteAllTextAsync(path + ".tmp", message, ct);
        File.Move(path + ".tmp", path);
    }

    private sealed record RegisterRequest(string Username, string Password, string? Email);
    private sealed record LoginRequest(string Username, string Password);
    private sealed record EmailCodeRequest(string Email, string Purpose);
    private sealed record VerifyEmailRequest(string Email, string Code);
    private sealed record ResetPasswordRequest(string Email, string Code, string NewPassword);
}
