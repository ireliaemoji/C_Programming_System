using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;

public sealed partial class AccountStore(
    string connectionString,
    ExamDatabase database,
    IPasswordHasher<UserRecord> passwords,
    IDataProtectionProvider protection)
{
    private readonly IDataProtector codeProtector = protection.CreateProtector("CExam.AccountCodes.v1");

    public async Task<long?> RegisterAsync(string username, string password, string? email, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var user = new UserRecord(0, username, "", "Student");
        var hash = passwords.HashPassword(user, password);
        using var insert = new MySqlCommand(
            "INSERT INTO app_users(username, password_hash, role) VALUES (@username, @hash, 'Student')", connection, transaction);
        insert.Parameters.AddWithValue("@username", username);
        insert.Parameters.AddWithValue("@hash", hash);
        try
        {
            await insert.ExecuteNonQueryAsync(ct);
            if (email is not null)
            {
                using var contact = new MySqlCommand("INSERT INTO account_emails(user_id,email) VALUES (@user,@email)", connection, transaction);
                contact.Parameters.AddWithValue("@user", insert.LastInsertedId);
                contact.Parameters.AddWithValue("@email", email);
                await contact.ExecuteNonQueryAsync(ct);
            }
            await transaction.CommitAsync(ct);
            return insert.LastInsertedId;
        }
        catch (MySqlException exception) when (exception.ErrorCode == MySqlErrorCode.DuplicateKeyEntry) { return null; }
    }

    public async Task<(AuthResponse? Session, bool EmailPending)> LoginAsync(string username, string password, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        using var lookup = new MySqlCommand("""
            SELECT id, username, password_hash, role FROM app_users WHERE username=@username AND disabled_at IS NULL FOR UPDATE
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@username", username);
        UserRecord user;
        await using (var reader = await lookup.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) return (null, false);
            user = new UserRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3));
        }

        var verified = passwords.VerifyHashedPassword(user, user.PasswordHash, password);
        if (verified == PasswordVerificationResult.Failed) return (null, false);
        using var checkEmail = new MySqlCommand("SELECT confirmed FROM account_emails WHERE user_id=@user", connection, transaction);
        checkEmail.Parameters.AddWithValue("@user", user.Id);
        if (await checkEmail.ExecuteScalarAsync(ct) is { } confirmed && !Convert.ToBoolean(confirmed)) return (null, true);

        if (verified == PasswordVerificationResult.SuccessRehashNeeded)
            await UpdatePasswordAsync(connection, transaction, user.Id, passwords.HashPassword(user, password), ct);

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        using var insert = new MySqlCommand("""
            DELETE FROM account_sessions WHERE user_id=@user AND expires_at <= UTC_TIMESTAMP(6);
            INSERT INTO account_sessions(token_hash,user_id,expires_at) VALUES (@hash,@user,UTC_TIMESTAMP(6) + INTERVAL 8 HOUR);
            """, connection, transaction);
        insert.Parameters.AddWithValue("@hash", HashToken(token));
        insert.Parameters.AddWithValue("@user", user.Id);
        await insert.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return (new AuthResponse(token, user.Username, user.Role, user.Id), false);
    }

    public async Task<UserRecord?> FindSessionAsync(string token, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT u.id,u.username,u.role
            FROM account_sessions s JOIN app_users u ON u.id=s.user_id
            WHERE s.token_hash=@hash AND s.expires_at>UTC_TIMESTAMP(6) AND u.disabled_at IS NULL
            """, connection);
        command.Parameters.AddWithValue("@hash", HashToken(token));
        await using var reader = await command.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? new UserRecord(reader.GetInt64(0), reader.GetString(1), "", reader.GetString(2)) : null;
    }

    public async Task RevokeSessionAsync(string token, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        using var command = new MySqlCommand("DELETE FROM account_sessions WHERE token_hash=@hash", connection);
        command.Parameters.AddWithValue("@hash", HashToken(token));
        await command.ExecuteNonQueryAsync(ct);
    }

    internal async Task<bool> RequestDeletionAsync(long userId, string password, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var tx = await connection.BeginTransactionAsync(ct);
        using var lookup = new MySqlCommand("SELECT username,password_hash,role FROM app_users WHERE id=@user AND disabled_at IS NULL FOR UPDATE", connection, tx);
        lookup.Parameters.AddWithValue("@user", userId);
        await using var reader = await lookup.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct)) return false;
        var user = new UserRecord(userId, reader.GetString(0), reader.GetString(1), reader.GetString(2));
        await reader.DisposeAsync();
        if (passwords.VerifyHashedPassword(user, user.PasswordHash, password) == PasswordVerificationResult.Failed) return false;
        using var queue = new MySqlCommand("""
            INSERT INTO account_deletion_requests(user_id,requested_at)
            SELECT @user,UTC_TIMESTAMP(6) WHERE NOT EXISTS
            (SELECT 1 FROM account_deletion_requests WHERE user_id=@user AND status IN ('Pending','Reviewing'))
            """, connection, tx);
        queue.Parameters.AddWithValue("@user", userId);
        await queue.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return true;
    }

    internal async Task<DeletionPreview> GetDeletionPreviewAsync(long userId, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT (SELECT status FROM account_deletion_requests WHERE user_id=@user ORDER BY id DESC LIMIT 1),
                (SELECT COUNT(*) FROM practice_history WHERE user_id=@user),
                (SELECT COUNT(*) FROM exam_attempts WHERE user_id=@user),
                (SELECT COUNT(*) FROM exam_attempts t JOIN exam_answers a ON a.attempt_id=t.id
                    JOIN exam_questions q ON q.exam_id=t.exam_id AND q.question_id=a.question_id
                    WHERE t.user_id=@user AND q.question_type='Program' AND a.answer_text IS NOT NULL),
                (SELECT COUNT(*) FROM exam_attempts t JOIN exams e ON e.id=t.exam_id
                    WHERE t.user_id=@user AND e.grades_published AND t.status='Submitted'),
                EXISTS (SELECT 1 FROM school_students WHERE user_id=@user),
                (SELECT COUNT(*) FROM classes WHERE teacher_id=@user),
                (SELECT COUNT(*) FROM exams WHERE responsible_teacher_id=@user)
            """, connection);
        command.Parameters.AddWithValue("@user", userId);
        await using var row = await command.ExecuteReaderAsync(ct);
        await row.ReadAsync(ct);
        return new DeletionPreview(row.IsDBNull(0) ? null : row.GetString(0), row.GetInt64(1), row.GetInt64(2),
            row.GetInt64(3), row.GetInt64(4), row.GetBoolean(5), row.GetInt64(6), row.GetInt64(7));
    }

    internal sealed record DeletionPreview(string? Status, long PracticeEntries, long ExamAttempts, long CodeAnswers,
        long PublishedExamResults, bool SchoolIdentity, long ManagedClasses, long ManagedExams);

    public async Task<string?> IssueCodeAsync(string email, string purpose, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var userId = await FindEmailAccountAsync(connection, transaction, email, purpose, ct);
        if (userId is null) return null;
        using var cooldown = new MySqlCommand("""
            SELECT sent_at > UTC_TIMESTAMP(6) - INTERVAL 60 SECOND
            FROM account_email_codes WHERE user_id=@user AND purpose=@purpose
            """, connection, transaction);
        cooldown.Parameters.AddWithValue("@user", userId);
        cooldown.Parameters.AddWithValue("@purpose", purpose);
        if (await cooldown.ExecuteScalarAsync(ct) is { } recent && Convert.ToBoolean(recent)) return null;

        using var enabled = new MySqlCommand("SELECT id FROM app_users WHERE id=@user AND disabled_at IS NULL", connection, transaction);
        enabled.Parameters.AddWithValue("@user", userId);
        if (await enabled.ExecuteScalarAsync(ct) is null) return null;

        var code = RandomNumberGenerator.GetInt32(1_000_000).ToString("D6", CultureInfo.InvariantCulture);
        using var insert = new MySqlCommand("""
            INSERT INTO account_email_codes(user_id,purpose,code_digest,sent_at,expires_at)
            VALUES (@user,@purpose,@digest,UTC_TIMESTAMP(6),UTC_TIMESTAMP(6) + INTERVAL 10 MINUTE)
            ON DUPLICATE KEY UPDATE code_digest=@digest, sent_at=UTC_TIMESTAMP(6),
                expires_at=UTC_TIMESTAMP(6) + INTERVAL 10 MINUTE, failures=0, consumed=FALSE
            """, connection, transaction);
        insert.Parameters.AddWithValue("@user", userId);
        insert.Parameters.AddWithValue("@purpose", purpose);
        insert.Parameters.AddWithValue("@digest", codeProtector.Protect(CodeDigest(userId.Value, purpose, code)));
        await insert.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return code;
    }

    internal async Task<bool> CanDeliverCodeAsync(string email, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT u.id FROM account_emails e JOIN app_users u ON u.id=e.user_id
            WHERE e.email=@email AND u.disabled_at IS NULL
            """, connection);
        command.Parameters.AddWithValue("@email", email);
        return await command.ExecuteScalarAsync(ct) is not null;
    }

    public async Task<bool> ConsumeCodeAsync(string email, string purpose, string code, string? newPassword, CancellationToken ct)
    {
        await using var connection = await OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        var userId = await FindEmailAccountAsync(connection, transaction, email, purpose, ct);
        if (userId is null) return false;

        using var account = new MySqlCommand("SELECT id FROM app_users WHERE id=@user AND disabled_at IS NULL FOR UPDATE", connection, transaction);
        account.Parameters.AddWithValue("@user", userId);
        if (await account.ExecuteScalarAsync(ct) is null) return false;

        using var lookup = new MySqlCommand("""
            SELECT code_digest FROM account_email_codes WHERE user_id=@user AND purpose=@purpose
            AND NOT consumed AND failures<5 AND expires_at>UTC_TIMESTAMP(6) FOR UPDATE
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@user", userId);
        lookup.Parameters.AddWithValue("@purpose", purpose);
        if (await lookup.ExecuteScalarAsync(ct) is not byte[] digest) return false;

        bool matches;
        try { matches = CryptographicOperations.FixedTimeEquals(codeProtector.Unprotect(digest), CodeDigest(userId.Value, purpose, code)); }
        catch (CryptographicException) { matches = false; }

        using var update = new MySqlCommand("""
            UPDATE account_email_codes SET consumed=@matches, failures=failures + @failure
            WHERE user_id=@user AND purpose=@purpose
            """, connection, transaction);
        update.Parameters.AddWithValue("@user", userId);
        update.Parameters.AddWithValue("@purpose", purpose);
        update.Parameters.AddWithValue("@matches", matches);
        update.Parameters.AddWithValue("@failure", matches ? 0 : 1);
        await update.ExecuteNonQueryAsync(ct);

        if (matches && newPassword is null)
        {
            using var confirm = new MySqlCommand("UPDATE account_emails SET confirmed=TRUE WHERE user_id=@user", connection, transaction);
            confirm.Parameters.AddWithValue("@user", userId);
            await confirm.ExecuteNonQueryAsync(ct);
        }
        else if (matches)
        {
            var user = new UserRecord(userId.Value, "", "", "");
            await ReplacePasswordAsync(connection, transaction, user.Id, passwords.HashPassword(user, newPassword!), ct);
        }
        await transaction.CommitAsync(ct);
        return matches;
    }

    private async Task<MySqlConnection> OpenAsync(CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        var connection = new MySqlConnection(connectionString);
        try
        {
            await connection.OpenAsync(ct);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync();
            throw;
        }
    }

    private static async Task<long?> FindEmailAccountAsync(MySqlConnection connection, MySqlTransaction transaction, string email, string purpose, CancellationToken ct)
    {
        using var command = new MySqlCommand("SELECT user_id FROM account_emails WHERE email=@email AND confirmed=@confirmed FOR UPDATE", connection, transaction);
        command.Parameters.AddWithValue("@email", email);
        command.Parameters.AddWithValue("@confirmed", purpose == AccountEndpoints.ResetPurpose);
        return await command.ExecuteScalarAsync(ct) is long userId ? userId : null;
    }

    private static async Task UpdatePasswordAsync(MySqlConnection connection, MySqlTransaction transaction, long userId, string hash, CancellationToken ct)
    {
        using var command = new MySqlCommand("UPDATE app_users SET password_hash=@hash WHERE id=@user", connection, transaction);
        command.Parameters.AddWithValue("@hash", hash);
        command.Parameters.AddWithValue("@user", userId);
        await command.ExecuteNonQueryAsync(ct);
    }

    private static async Task ReplacePasswordAsync(MySqlConnection connection, MySqlTransaction transaction, long userId, string hash, CancellationToken ct)
    {
        await UpdatePasswordAsync(connection, transaction, userId, hash, ct);
        using var revoke = new MySqlCommand("""
            DELETE FROM account_sessions WHERE user_id=@user;
            DELETE FROM account_recovery_credentials WHERE user_id=@user;
            DELETE FROM account_email_codes WHERE user_id=@user AND purpose='reset';
            """, connection, transaction);
        revoke.Parameters.AddWithValue("@user", userId);
        await revoke.ExecuteNonQueryAsync(ct);
    }

    internal static byte[] HashToken(string token) => SHA256.HashData(Convert.FromHexString(token));
    private static byte[] CodeDigest(long userId, string purpose, string code) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant($"{userId}:{purpose}:{code}")));
}
