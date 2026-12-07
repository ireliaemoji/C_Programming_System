using System.Security.Cryptography;
using MySqlConnector;

public sealed partial class AccountStore
{
    internal async Task<string?> IssueSchoolRecoveryAsync(long schoolId, string username, string reason, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        using var lookup = new MySqlCommand("""
            SELECT u.id FROM app_users u JOIN school_students s ON s.user_id=u.id
            WHERE u.username=@username AND u.role='Student' AND u.disabled_at IS NULL AND s.school_id=@school
            FOR UPDATE
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@username", username);
        lookup.Parameters.AddWithValue("@school", schoolId);
        if (await lookup.ExecuteScalarAsync(ct) is not long userId) return null;

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var issue = new MySqlCommand("""
            INSERT INTO account_recovery_credentials(user_id,school_id,token_hash,expires_at)
            VALUES (@user,@school,@token,UTC_TIMESTAMP(6) + INTERVAL 15 MINUTE)
            ON DUPLICATE KEY UPDATE school_id=@school,token_hash=@token,expires_at=UTC_TIMESTAMP(6) + INTERVAL 15 MINUTE;
            INSERT INTO account_status_history(user_id,action,operator_name,reason,changed_at)
            VALUES (@user,'RecoveryIssued',@operator,@reason,UTC_TIMESTAMP(6));
            """, connection, transaction);
        issue.Parameters.AddWithValue("@user", userId);
        issue.Parameters.AddWithValue("@school", schoolId);
        issue.Parameters.AddWithValue("@token", HashToken(token));
        issue.Parameters.AddWithValue("@operator", Environment.UserName);
        issue.Parameters.AddWithValue("@reason", reason);
        await issue.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return token;
    }

    internal async Task<bool> ConsumeSchoolRecoveryAsync(string token, string newPassword, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var digest = HashToken(token);
        using var lookup = new MySqlCommand("SELECT user_id FROM account_recovery_credentials WHERE token_hash=@token", connection, transaction);
        lookup.Parameters.AddWithValue("@token", digest);
        if (await lookup.ExecuteScalarAsync(ct) is not long userId) return false;

        using var account = new MySqlCommand("""
            SELECT username FROM app_users WHERE id=@user AND role='Student' AND disabled_at IS NULL FOR UPDATE
            """, connection, transaction);
        account.Parameters.AddWithValue("@user", userId);
        if (await account.ExecuteScalarAsync(ct) is not string username) return false;

        using var consume = new MySqlCommand("""
            DELETE r FROM account_recovery_credentials r JOIN school_students s ON s.user_id=r.user_id AND s.school_id=r.school_id
            WHERE r.user_id=@user AND r.token_hash=@token AND r.expires_at>UTC_TIMESTAMP(6)
            """, connection, transaction);
        consume.Parameters.AddWithValue("@user", userId);
        consume.Parameters.AddWithValue("@token", digest);
        if (await consume.ExecuteNonQueryAsync(ct) != 1) return false;

        var user = new UserRecord(userId, username, "", "Student");
        await ReplacePasswordAsync(connection, transaction, userId, passwords.HashPassword(user, newPassword), ct);
        using var audit = new MySqlCommand("""
            INSERT INTO account_status_history(user_id,action,operator_name,reason,changed_at)
            VALUES (@user,'RecoveryUsed','Account','School recovery credential redeemed',UTC_TIMESTAMP(6))
            """, connection, transaction);
        audit.Parameters.AddWithValue("@user", userId);
        await audit.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return true;
    }
}
