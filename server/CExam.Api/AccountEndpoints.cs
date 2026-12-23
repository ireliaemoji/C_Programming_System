using System.Net.Mail;
using System.Security.Claims;

public static class AccountEndpoints
{
    private const string VerifyPurpose = "verify";
    public const string ResetPurpose = "reset";
    private const string InvalidCode = "验证码无效或已过期，请重新获取。";

    public static void MapAccounts(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");
        var limited = auth.MapGroup("").RequireRateLimiting("account");
        auth.MapPost("/login", async (LoginRequest request, AccountStore accounts, HttpContext context,
            System.Threading.RateLimiting.PartitionedRateLimiter<string> limiter, CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(request.Username) || request.Username.Trim().Length > 64 ||
                string.IsNullOrEmpty(request.Password) || request.Password.Length > 1024)
                return Results.Unauthorized();

            var key = $"{context.Connection.RemoteIpAddress}|{request.Username.Trim().ToUpperInvariant()}";
            using var lease = limiter.AttemptAcquire(key);
            if (!lease.IsAcquired) return Results.StatusCode(StatusCodes.Status429TooManyRequests);
            var login = await accounts.LoginAsync(request.Username.Trim(), request.Password, ct);
            if (login.EmailPending) return Results.Conflict(new { message = "请先验证邮箱。" });
            return login.Session is null ? Results.Unauthorized() : Results.Ok(login.Session);
        }).RequireRateLimiting("login");

        limited.MapPost("/register", async (RegisterRequest request, HttpContext context, AccountCodeDelivery delivery, AccountStore accounts, CancellationToken ct) =>
        {
            if (!delivery.Enabled(context)) return Results.NotFound();
            var username = request.Username?.Trim();
            if (string.IsNullOrWhiteSpace(username) || username.Length > 64 || !ValidPassword(request.Password))
                return Results.BadRequest(new { message = "用户名不能为空且密码须为 8 至 1024 位。" });

            if (context.RequestServices.GetRequiredService<IConfiguration>()["Deployment:Mode"] == "Pilot"
                && PilotDeployment.IsReserved(username))
                return Results.BadRequest(new { message = "该用户名为系统保留名称。" });
            var email = NormalizeEmail(request.Email);
            if ((request.Email is not null || delivery.RequiresEmail) && email is null)
                return Results.BadRequest(new { message = "请输入有效邮箱。" });

            var id = await accounts.RegisterAsync(username, request.Password, email, ct);
            if (id is null) return Results.Conflict(new { message = "用户名或邮箱已存在。" });
            if (email is not null) await delivery.DeliverAsync(accounts, email, VerifyPurpose, ct);
            return Results.Ok(new { id, verificationRequired = email is not null });
        });

        limited.MapPost("/email-code", async (EmailCodeRequest request, HttpContext context, AccountCodeDelivery delivery, AccountStore accounts, CancellationToken ct) =>
        {
            if (!delivery.Enabled(context)) return Results.NotFound();
            var email = NormalizeEmail(request.Email);
            if (email is null || request.Purpose is not (VerifyPurpose or ResetPurpose))
                return Results.BadRequest(new { message = "邮箱或验证码用途无效。" });

            await delivery.DeliverAsync(accounts, email, request.Purpose, ct);
            return Results.Accepted();
        });

        limited.MapPost("/verify-email", async (VerifyEmailRequest request, HttpContext context, AccountCodeDelivery delivery, AccountStore accounts, CancellationToken ct) =>
        {
            if (!delivery.Enabled(context)) return Results.NotFound();
            var email = NormalizeEmail(request.Email);
            return email is not null && ValidCode(request.Code) &&
                await accounts.ConsumeCodeAsync(email, VerifyPurpose, request.Code, null, ct)
                ? Results.Ok() : Results.BadRequest(new { message = InvalidCode });
        });

        limited.MapPost("/reset-password", async (ResetPasswordRequest request, HttpContext context, AccountCodeDelivery delivery, AccountStore accounts, CancellationToken ct) =>
        {
            if (!delivery.Enabled(context)) return Results.NotFound();
            var email = NormalizeEmail(request.Email);
            if (!ValidPassword(request.NewPassword))
                return Results.BadRequest(new { message = "新密码须为 8 至 1024 位。" });

            return email is not null && ValidCode(request.Code) &&
                await accounts.ConsumeCodeAsync(email, ResetPurpose, request.Code, request.NewPassword, ct)
                ? Results.Ok() : Results.BadRequest(new { message = InvalidCode });
        });

        limited.MapPost("/school-password-recovery", async (SchoolRecoveryRequest request, HttpContext context, IConfiguration configuration, AccountStore accounts, CancellationToken ct) =>
        {
            if (!context.Request.IsHttps &&
                !(!string.IsNullOrWhiteSpace(configuration["Accounts:LocalOutbox"]) &&
                  context.Connection.RemoteIpAddress is { } remote && System.Net.IPAddress.IsLoopback(remote) &&
                  context.Connection.LocalIpAddress is { } local && System.Net.IPAddress.IsLoopback(local)))
                return Results.NotFound();

            if (!ValidPassword(request.NewPassword))
                return Results.BadRequest(new { message = "新密码须为 8 至 1024 位。" });

            return request.Code is { Length: 64 } && request.Code.All(Uri.IsHexDigit) &&
                await accounts.ConsumeSchoolRecoveryAsync(request.Code, request.NewPassword, ct)
                ? Results.Ok() : Results.BadRequest(new { message = "恢复凭证无效或已过期，请联系学校管理员。" });
        });

        var authenticated = auth.MapGroup("").RequireAuthorization();
        authenticated.MapGet("/deletion-request", async (ClaimsPrincipal user, AccountStore accounts, CancellationToken ct) =>
            Results.Ok(await accounts.GetDeletionPreviewAsync(user.UserId(), ct)));
        authenticated.MapPost("/deletion-request", async (DeletionRequest request, ClaimsPrincipal user, AccountStore accounts, CancellationToken ct) =>
            request.Password is { Length: > 0 and <= 1024 } && await accounts.RequestDeletionAsync(user.UserId(), request.Password, ct)
                ? Results.Accepted() : Results.BadRequest(new { message = "请重新输入当前密码。" }))
            .RequireRateLimiting("account");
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

    private static bool ValidPassword(string? password) =>
        !string.IsNullOrWhiteSpace(password) && password.Length is >= 8 and <= 1024;

    private static bool ValidCode(string? code) => code is { Length: 6 } && code.All(char.IsAsciiDigit);

    private static string? NormalizeEmail(string? value)
    {
        var email = value?.Trim();
        return email is { Length: <= 254 } && MailAddress.TryCreate(email, out var address) && address.Address == email
            ? email.ToLowerInvariant() : null;
    }

    private sealed record RegisterRequest(string Username, string Password, string? Email);
    private sealed record LoginRequest(string Username, string Password);
    private sealed record DeletionRequest(string Password);
    private sealed record EmailCodeRequest(string Email, string Purpose);
    private sealed record VerifyEmailRequest(string Email, string Code);
    private sealed record SchoolRecoveryRequest(string Code, string NewPassword);
    private sealed record ResetPasswordRequest(string Email, string Code, string NewPassword);
}
