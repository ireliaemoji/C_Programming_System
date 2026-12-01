using System.Security.Claims;
using System.Security.Cryptography;
using MySqlConnector;

public sealed class TeacherSchool(string connectionString, ExamDatabase database)
{
    public static void Map(WebApplication app)
    {
        app.MapPost("/api/teacher-school/redeem", async (InviteRequest request, ClaimsPrincipal user, TeacherSchool store, CancellationToken ct) =>
        {
            var school = await store.RedeemAsync(user.UserId(), request.InviteCode, ct);
            return school is null
                ? Results.BadRequest(new { message = "邀请码无效，或当前账号不符合兑换条件。" })
                : Results.Ok(new { school });
        }).RequireAuthorization().RequireRateLimiting("account");
    }

    public async Task<string?> IssueAsync(string school, string username, CancellationToken ct)
    {
        school = school.Trim();
        username = username.Trim();
        if (school.Length is < 1 or > 120 || username.Length is < 1 or > 64)
            throw new ArgumentException("请填写学校和现有账号。");

        var code = RandomNumberGenerator.GetBytes(16);
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using var account = new MySqlCommand("SELECT id FROM app_users WHERE username=@username FOR UPDATE", connection, transaction);
        account.Parameters.AddWithValue("@username", username);
        if (await account.ExecuteScalarAsync(ct) is not long userId || await HasStudentIdentityAsync(connection, transaction, userId, ct))
            return null;

        await using var issue = new MySqlCommand("""
            INSERT INTO teacher_school_grants(user_id, school_id, invite_hash, expires_at)
            SELECT @user, id, @hash, UTC_TIMESTAMP(6) + INTERVAL 7 DAY FROM schools WHERE name=@school
            ON DUPLICATE KEY UPDATE
                school_id=IF(redeemed_at IS NULL, (SELECT id FROM schools WHERE name=@school), school_id),
                invite_hash=IF(redeemed_at IS NULL, @hash, invite_hash),
                expires_at=IF(redeemed_at IS NULL, UTC_TIMESTAMP(6) + INTERVAL 7 DAY, expires_at)
            """, connection, transaction);
        issue.Parameters.AddWithValue("@user", userId);
        issue.Parameters.AddWithValue("@school", school);
        issue.Parameters.AddWithValue("@hash", SHA256.HashData(code));
        await issue.ExecuteNonQueryAsync(ct);

        await using var check = new MySqlCommand("""
            SELECT 1 FROM teacher_school_grants WHERE user_id=@user AND invite_hash=@hash AND redeemed_at IS NULL
            """, connection, transaction);
        check.Parameters.AddWithValue("@user", userId);
        check.Parameters.AddWithValue("@hash", SHA256.HashData(code));
        if (await check.ExecuteScalarAsync(ct) is null) return null;
        await transaction.CommitAsync(ct);
        return Convert.ToHexString(code);
    }

    private async Task<string?> RedeemAsync(long userId, string? code, CancellationToken ct)
    {
        code = code?.Trim();
        if (code is not { Length: 32 } || !code.All(char.IsAsciiHexDigit)) return null;
        var hash = SHA256.HashData(Convert.FromHexString(code));
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        if (await LockRoleAsync(connection, transaction, userId, ct) is not ("Student" or "Teacher") ||
            await HasStudentIdentityAsync(connection, transaction, userId, ct))
            return null;

        await using var redeem = new MySqlCommand("""
            UPDATE teacher_school_grants SET redeemed_at=UTC_TIMESTAMP(6)
            WHERE user_id=@user AND invite_hash=@hash AND redeemed_at IS NULL AND expires_at>UTC_TIMESTAMP(6)
            """, connection, transaction);
        redeem.Parameters.AddWithValue("@user", userId);
        redeem.Parameters.AddWithValue("@hash", hash);
        if (await redeem.ExecuteNonQueryAsync(ct) == 1)
        {
            await using var promote = new MySqlCommand("UPDATE app_users SET role='Teacher' WHERE id=@user", connection, transaction);
            promote.Parameters.AddWithValue("@user", userId);
            await promote.ExecuteNonQueryAsync(ct);
        }

        await using var read = new MySqlCommand("""
            SELECT s.name FROM teacher_school_grants g JOIN schools s ON s.id=g.school_id
            WHERE g.user_id=@user AND g.invite_hash=@hash AND g.redeemed_at IS NOT NULL
            """, connection, transaction);
        read.Parameters.AddWithValue("@user", userId);
        read.Parameters.AddWithValue("@hash", hash);
        var school = (string?)await read.ExecuteScalarAsync(ct);
        await transaction.CommitAsync(ct);
        return school;
    }

    internal static async Task<string?> LockRoleAsync(MySqlConnection connection, MySqlTransaction transaction, long userId, CancellationToken ct)
    {
        await using var command = new MySqlCommand("SELECT role FROM app_users WHERE id=@user FOR UPDATE", connection, transaction);
        command.Parameters.AddWithValue("@user", userId);
        return (string?)await command.ExecuteScalarAsync(ct);
    }

    private static async Task<bool> HasStudentIdentityAsync(MySqlConnection connection, MySqlTransaction transaction, long userId, CancellationToken ct)
    {
        await using var command = new MySqlCommand("SELECT 1 FROM school_students WHERE user_id=@user", connection, transaction);
        command.Parameters.AddWithValue("@user", userId);
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    private sealed record InviteRequest(string? InviteCode);
}
