using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

internal sealed class AccountCodeDelivery(HttpClient client, IConfiguration configuration, ILogger<AccountCodeDelivery> logger)
{
    private readonly string? outbox = configuration["Accounts:LocalOutbox"];
    private readonly string? apiKey = configuration["Accounts:Resend:ApiKey"];
    private readonly string? from = configuration["Accounts:Resend:From"];

    internal bool Enabled(HttpContext context)
    {
        if (!string.IsNullOrWhiteSpace(outbox))
            return context.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote);

        return context.Request.IsHttps && !string.IsNullOrWhiteSpace(apiKey);
    }

    internal bool RequiresEmail => !string.IsNullOrWhiteSpace(apiKey);

    internal async Task DeliverAsync(AccountStore accounts, string email, string purpose, CancellationToken ct)
    {
        var code = await accounts.IssueCodeAsync(email, purpose, ct);
        if (code is null) return;

        if (!string.IsNullOrWhiteSpace(outbox))
        {
            Directory.CreateDirectory(outbox);
            var path = Path.Combine(outbox, Guid.NewGuid().ToString("N") + ".json");
            await File.WriteAllTextAsync(path + ".tmp", JsonSerializer.Serialize(new { to = email, purpose, code }), ct);
            File.Move(path + ".tmp", path);
            if (!await accounts.CanDeliverCodeAsync(email, CancellationToken.None)) File.Delete(path);
            return;
        }

        var subject = purpose == AccountEndpoints.ResetPurpose ? "重置密码验证码" : "邮箱验证验证码";
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.resend.com/emails");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        request.Content = JsonContent.Create(new
        {
            from,
            to = new[] { email },
            subject = $"C 语言考试系统 · {subject}",
            text = $"您的{subject}为 {code}，10 分钟内有效。"
        });

        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode)
                logger.LogWarning("Resend rejected an account email (HTTP {StatusCode}).", (int)response.StatusCode);
        }
        catch (Exception error) when (error is HttpRequestException || (error is OperationCanceledException && !ct.IsCancellationRequested))
        {
            logger.LogWarning("Account email delivery to Resend failed ({ExceptionType}).", error.GetType().Name);
        }
    }
}
