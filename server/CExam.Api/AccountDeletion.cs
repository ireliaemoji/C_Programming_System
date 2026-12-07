using System.Text.Json;
using MySqlConnector;

internal sealed class AccountDeletion(ExamGovernance store, IConfiguration configuration)
{
    internal async Task<int> ReviewAsync(long requestId, bool apply, CancellationToken ct)
    {
        await using var connection = await store.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await ClassAdministration.LockAsync(connection, transaction, ct);
        using var review = Command(connection, transaction, """
            SELECT r.user_id,r.status,
                (SELECT COUNT(*) FROM practice_history WHERE user_id=r.user_id),
                (SELECT COUNT(*) FROM exam_attempts WHERE user_id=r.user_id),
                (SELECT COUNT(*) FROM exam_assignments WHERE user_id=r.user_id),
                (SELECT COUNT(*) FROM classes WHERE teacher_id=r.user_id),
                (SELECT COUNT(*) FROM exams WHERE responsible_teacher_id=r.user_id)
            FROM account_deletion_requests r JOIN app_users u ON u.id=r.user_id
            WHERE r.id=@id FOR UPDATE
            """, requestId);
        long userId;
        long classes, exams;
        string status;
        await using (var row = await review.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return 1;
            userId = row.GetInt64(0);
            status = row.GetString(1);
            classes = row.GetInt64(5);
            exams = row.GetInt64(6);
            Console.WriteLine($"Request {requestId}: {status}. Practice history: {row.GetInt64(2)}, attempts: {row.GetInt64(3)}, assignments: {row.GetInt64(4)}, managed classes: {classes}, managed exams: {exams}.");
        }
        if (!apply || status is "Queued" or "Processing" or "Completed") return 0;
        if (status is not ("Pending" or "Reviewing" or "Failed") || classes > 0 || exams > 0)
        {
            Console.Error.WriteLine("Request must be open and all managed classes and exams must be handed over.");
            return 1;
        }

        using var queue = Command(connection, transaction, """
            UPDATE account_deletion_requests SET status='Queued',processed_at=NULL,approved_at=UTC_TIMESTAMP(6),approved_by=@operator WHERE id=@id;
            UPDATE app_users SET disabled_at=COALESCE(disabled_at,UTC_TIMESTAMP(6)) WHERE id=@user;
            DELETE FROM account_sessions WHERE user_id=@user;
            DELETE FROM account_recovery_credentials WHERE user_id=@user;
            DELETE FROM account_email_codes WHERE user_id=@user;
            """, requestId, userId);
        queue.Parameters.AddWithValue("@operator", Environment.UserName);
        await queue.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
        return 0;
    }

    internal async Task<long?> FindWorkAsync(CancellationToken ct)
    {
        await using var connection = await store.OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT r.id FROM account_deletion_requests r
            WHERE r.status IN ('Queued','Processing') AND NOT EXISTS (
                SELECT 1 FROM exam_attempts t JOIN exam_answers a ON a.attempt_id=t.id
                WHERE t.user_id=r.user_id AND a.judge_lease_until>UTC_TIMESTAMP(6)
            )
            ORDER BY r.id LIMIT 1
            """, connection);
        return (long?)await command.ExecuteScalarAsync(ct);
    }

    internal async Task ProcessAsync(long requestId, CancellationToken ct)
    {
        await using var connection = await store.OpenAsync(ct);
        using var start = Command(connection, null, """
            UPDATE account_deletion_requests SET status='Processing' WHERE id=@id AND status='Queued'
            """, requestId);
        await start.ExecuteNonQueryAsync(ct);

        await using var transaction = await connection.BeginTransactionAsync(ct);
        await ClassAdministration.LockAsync(connection, transaction, ct);
        using var request = Command(connection, transaction, """
            SELECT u.id,e.email,EXISTS(SELECT 1 FROM classes WHERE teacher_id=u.id),
                EXISTS(SELECT 1 FROM exams WHERE responsible_teacher_id=u.id)
            FROM account_deletion_requests r JOIN app_users u ON u.id=r.user_id
            LEFT JOIN account_emails e ON e.user_id=u.id WHERE r.id=@id AND r.status='Processing' FOR UPDATE
            """, requestId);
        long user;
        string? email;
        await using (var row = await request.ExecuteReaderAsync(ct))
        {
            if (!await row.ReadAsync(ct)) return;
            user = row.GetInt64(0);
            email = row.IsDBNull(1) ? null : row.GetString(1);
            if (row.GetBoolean(2) || row.GetBoolean(3))
                throw new InvalidOperationException("Managed classes and exams must be handed over before deleting an account.");
        }

        await GradeExportRegister.NotifyAsync(connection, transaction, "Remove", requestId, null, user, ct);
        using var purge = Command(connection, transaction, """
            INSERT IGNORE INTO account_deletion_receipts(account_fingerprint,completed_at)
            SELECT UNHEX(SHA2(CONCAT(id,':',UNIX_TIMESTAMP(created_at),':',username),256)),UTC_TIMESTAMP(6)
            FROM app_users WHERE id=@user;
            DELETE c FROM exam_result_changes c JOIN exam_attempts t ON t.id=c.attempt_id WHERE t.user_id=@user;
            DELETE h FROM exam_attempt_validity_history h JOIN exam_attempts t ON t.id=h.attempt_id WHERE t.user_id=@user;
            DELETE h FROM exam_grade_history h JOIN exam_attempts t ON t.id=h.attempt_id WHERE t.user_id=@user;
            DELETE g FROM exam_grade_overrides g JOIN exam_attempts t ON t.id=g.attempt_id WHERE t.user_id=@user;
            DELETE e FROM exam_attempt_events e JOIN exam_attempts t ON t.id=e.attempt_id WHERE t.user_id=@user;
            DELETE a FROM exam_answers a JOIN exam_attempts t ON t.id=a.attempt_id WHERE t.user_id=@user;
            DELETE FROM exam_attempts WHERE user_id=@user;
            DELETE FROM exam_assignments WHERE user_id=@user;
            DELETE FROM grade_export_students WHERE user_id=@user;
            DELETE FROM grade_export_recipients WHERE user_id=@user;
            DELETE FROM practice_history WHERE user_id=@user;
            DELETE FROM practice_favorites WHERE user_id=@user;
            DELETE FROM practice_review WHERE user_id=@user;
            DELETE FROM question_answers WHERE user_id=@user;
            DELETE FROM class_members WHERE user_id=@user;
            DELETE FROM class_administration_history WHERE student_id=@user;
            UPDATE school_roster_history SET former_user_id=NULL,reason=NULL WHERE former_user_id=@user;
            UPDATE school_students SET user_id=NULL,bound_at=NULL,activation_expires_at=NULL,
                activation_hash=RANDOM_BYTES(32) WHERE user_id=@user;
            DELETE FROM account_email_codes WHERE user_id=@user;
            DELETE FROM account_emails WHERE user_id=@user;
            DELETE FROM account_sessions WHERE user_id=@user;
            DELETE FROM account_recovery_credentials WHERE user_id=@user;
            DELETE FROM school_reviewers WHERE user_id=@user;
            DELETE FROM teacher_school_grants WHERE user_id=@user;
            DELETE FROM exam_templates WHERE teacher_id=@user;
            UPDATE questions SET is_published=FALSE WHERE owner_id=@user;
            DELETE FROM account_status_history WHERE user_id=@user;
            DELETE FROM account_deletion_requests WHERE user_id=@user AND id<>@id;
            UPDATE app_users SET username=CONCAT('deleted-',LOWER(HEX(RANDOM_BYTES(24)))),
                password_hash='',role='Deleted',disabled_at=UTC_TIMESTAMP(6) WHERE id=@user;
            UPDATE account_deletion_requests SET status='Completed',processed_at=UTC_TIMESTAMP(6) WHERE id=@id;
            """, requestId, user);
        if (email is not null) await RemoveLocalMailAsync(email, ct);
        await purge.ExecuteNonQueryAsync(ct);
        await transaction.CommitAsync(ct);
    }

    internal async Task MarkFailedAsync(long requestId, CancellationToken ct)
    {
        await using var connection = await store.OpenAsync(ct);
        using var command = Command(connection, null, """
            UPDATE account_deletion_requests SET status='Failed',processed_at=UTC_TIMESTAMP(6)
            WHERE id=@id AND status='Processing'
            """, requestId);
        await command.ExecuteNonQueryAsync(ct);
    }

    internal async Task<int> ListReceiptsAsync(CancellationToken ct)
    {
        await using var connection = await store.OpenAsync(ct);
        using var select = new MySqlCommand("SELECT HEX(account_fingerprint) FROM account_deletion_receipts ORDER BY account_fingerprint", connection);
        await using var rows = await select.ExecuteReaderAsync(ct);
        while (await rows.ReadAsync(ct)) Console.WriteLine(rows.GetString(0));
        return 0;
    }

    internal async Task<int> ReapplyAsync(string fingerprint, CancellationToken ct)
    {
        await using var connection = await store.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        using var lookup = new MySqlCommand("""
            SELECT id FROM app_users
            WHERE UNHEX(SHA2(CONCAT(id,':',UNIX_TIMESTAMP(created_at),':',username),256))=@fingerprint
                AND role<>'Deleted' FOR UPDATE
            """, connection, transaction);
        lookup.Parameters.AddWithValue("@fingerprint", Convert.FromHexString(fingerprint));
        if (await lookup.ExecuteScalarAsync(ct) is not long user)
        {
            Console.WriteLine("No matching account in this database.");
            return 0;
        }

        using var create = new MySqlCommand("""
            INSERT INTO account_deletion_requests(user_id,requested_at)
            SELECT @user,UTC_TIMESTAMP(6) WHERE NOT EXISTS
            (SELECT 1 FROM account_deletion_requests WHERE user_id=@user AND status IN ('Pending','Reviewing','Failed','Queued','Processing'));
            SELECT MAX(id) FROM account_deletion_requests WHERE user_id=@user;
            """, connection, transaction);
        create.Parameters.AddWithValue("@user", user);
        var requestId = (long)(await create.ExecuteScalarAsync(ct))!;
        await transaction.CommitAsync(ct);
        var result = await ReviewAsync(requestId, apply: true, ct);
        if (result != 0) return result;
        await ProcessAsync(requestId, ct);

        using var verify = new MySqlCommand("SELECT status FROM account_deletion_requests WHERE id=@id", connection);
        verify.Parameters.AddWithValue("@id", requestId);
        return (string?)await verify.ExecuteScalarAsync(ct) == "Completed" ? 0 : 1;
    }

    private async Task RemoveLocalMailAsync(string email, CancellationToken ct)
    {
        var outbox = configuration["Accounts:LocalOutbox"];
        if (string.IsNullOrWhiteSpace(outbox) || !Directory.Exists(outbox)) return;
        foreach (var path in Directory.EnumerateFiles(outbox))
        {
            var name = Path.GetFileName(path);
            if (!(name.EndsWith(".json", StringComparison.Ordinal) || name.EndsWith(".json.tmp", StringComparison.Ordinal)) ||
                name.Length is not (37 or 41) || !Guid.TryParseExact(name[..32], "N", out _)) continue;
            string json;
            try { json = await File.ReadAllTextAsync(path, ct); }
            catch (FileNotFoundException) { continue; }
            using var message = JsonDocument.Parse(json);
            if (message.RootElement.TryGetProperty("to", out var recipient) &&
                string.Equals(recipient.GetString(), email, StringComparison.OrdinalIgnoreCase))
                File.Delete(path);
        }
    }

    private static MySqlCommand Command(MySqlConnection connection, MySqlTransaction? transaction, string sql, long requestId, long? user = null)
    {
        var command = new MySqlCommand(sql, connection, transaction);
        command.Parameters.AddWithValue("@id", requestId);
        if (user.HasValue) command.Parameters.AddWithValue("@user", user.Value);
        return command;
    }
}
