using MySqlConnector;

internal static class OperationsAdmin
{
    internal static async Task<int> RunAsync(ExamGovernance store, AccountStore accounts, AccountDeletion deletion, string[] args)
    {
        if (args is ["deletion-approve", _] or ["deletion-approve", _, "--apply"])
        {
            if (!long.TryParse(args[1], out var id) || id <= 0) return 1;
            return await deletion.ReviewAsync(id, args.Length == 3, CancellationToken.None);
        }
        if (args is ["deletion-receipts"])
            return await deletion.ListReceiptsAsync(CancellationToken.None);
        if (args is ["deletion-reapply", var fingerprint] && fingerprint.Length == 64 && fingerprint.All(Uri.IsHexDigit))
            return await deletion.ReapplyAsync(fingerprint, CancellationToken.None);

        if (args is ["issue-password-recovery", var recoverySchool, var student, var recoveryReason] &&
            long.TryParse(recoverySchool, out var recoverySchoolId) && recoveryReason.Trim().Length is > 0 and <= 1000)
        {
            var credential = await accounts.IssueSchoolRecoveryAsync(recoverySchoolId, student, recoveryReason.Trim(), CancellationToken.None);
            if (credential is null)
            {
                Console.Error.WriteLine("Student account is inactive or outside the specified school.");
                return 1;
            }
            Console.WriteLine(credential);
            return 0;
        }

        if (args is ["grant-reviewer", var school, var reviewer] && long.TryParse(school, out var schoolId))
            return await ExecuteAsync(store, """
                INSERT IGNORE INTO school_reviewers(school_id,user_id)
                SELECT school_id,user_id FROM teacher_school_grants g JOIN app_users u ON u.id=g.user_id
                WHERE school_id=@school AND u.username=@user AND g.redeemed_at IS NOT NULL AND u.disabled_at IS NULL
                """, ("@school", schoolId), ("@user", reviewer));
        if (args is ["revoke-reviewer", var revokeSchool, var revokeReviewer] && long.TryParse(revokeSchool, out var revokeSchoolId))
            return await ExecuteAsync(store, """
                DELETE r FROM school_reviewers r JOIN app_users u ON u.id=r.user_id
                WHERE r.school_id=@school AND u.username=@user
                """, ("@school", revokeSchoolId), ("@user", revokeReviewer));

        if (args is [("disable" or "restore") and var action, var user, var reason] && reason.Trim().Length is > 0 and <= 1000)
        {
            await using var connection = await store.OpenAsync(CancellationToken.None);
            await using var tx = await connection.BeginTransactionAsync();
            using var change = new MySqlCommand("""
                UPDATE app_users SET disabled_at=IF(@disable,UTC_TIMESTAMP(6),NULL)
                WHERE username=@user AND role<>'Deleted' AND (disabled_at IS NULL)=@disable
                  AND (@disable OR NOT EXISTS (SELECT 1 FROM account_deletion_requests r WHERE r.user_id=app_users.id AND r.status IN ('Queued','Processing','Failed')))
                """, connection, tx);
            change.Parameters.AddWithValue("@disable", action == "disable");
            change.Parameters.AddWithValue("@user", user);
            if (await change.ExecuteNonQueryAsync() != 1) return 1;
            using var audit = new MySqlCommand("""
                DELETE s FROM account_sessions s JOIN app_users u ON u.id=s.user_id WHERE u.username=@user;
                DELETE r FROM account_recovery_credentials r JOIN app_users u ON u.id=r.user_id WHERE u.username=@user;
                INSERT INTO account_status_history(user_id,action,operator_name,reason,changed_at)
                SELECT id,@action,@operator,@reason,UTC_TIMESTAMP(6) FROM app_users WHERE username=@user;
                """, connection, tx);
            audit.Parameters.AddWithValue("@user", user);
            audit.Parameters.AddWithValue("@action", action);
            audit.Parameters.AddWithValue("@operator", Environment.UserName);
            audit.Parameters.AddWithValue("@reason", reason.Trim());
            await audit.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return 0;
        }

        if (args is ["deletion-status", var request, ("Reviewing" or "Rejected") and var status] && long.TryParse(request, out var requestId))
            return await ExecuteAsync(store, """
                UPDATE account_deletion_requests SET status=@status,processed_at=IF(@status='Rejected',UTC_TIMESTAMP(6),NULL)
                WHERE id=@request AND status IN ('Pending','Reviewing')
                """, ("@status", status), ("@request", requestId));

        if (args is ["recount-attendance", var target, var recountReason] &&
            long.TryParse(target, out var attendanceExam) && recountReason.Trim().Length is > 0 and <= 1000)
        {
            await using var connection = await store.OpenAsync(CancellationToken.None);
            await using var tx = await connection.BeginTransactionAsync();
            using var locked = new MySqlCommand("SELECT id FROM exams WHERE id=@exam AND grades_published AND voided_at IS NULL FOR UPDATE", connection, tx);
            locked.Parameters.AddWithValue("@exam", attendanceExam);
            if (await locked.ExecuteScalarAsync() is null) return 1;
            using var change = new MySqlCommand("""
                INSERT INTO exam_attendance_history(exam_id,old_assigned,old_submitted,new_assigned,new_submitted,operator_name,reason,changed_at)
                SELECT e.id,e.attendance_assigned,e.attendance_submitted,COUNT(a.user_id),
                    COUNT(CASE WHEN t.status='Submitted' THEN 1 END),@operator,@reason,UTC_TIMESTAMP(6)
                FROM exams e LEFT JOIN exam_assignments a ON a.exam_id=e.id AND a.access_revoked_at IS NULL
                LEFT JOIN exam_attempts t ON t.exam_id=a.exam_id AND t.user_id=a.user_id WHERE e.id=@exam GROUP BY e.id;
                UPDATE exams e JOIN exam_attendance_history h ON h.id=LAST_INSERT_ID() AND h.exam_id=e.id
                SET e.attendance_assigned=h.new_assigned,e.attendance_submitted=h.new_submitted WHERE e.id=@exam;
                """, connection, tx);
            change.Parameters.AddWithValue("@exam", attendanceExam);
            change.Parameters.AddWithValue("@operator", Environment.UserName);
            change.Parameters.AddWithValue("@reason", recountReason.Trim());
            await change.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return 0;
        }

        if (args.FirstOrDefault() == "transfer-class")
            return await ClassOwnershipAdmin.RunAsync(store, args[1..]);

        if (args is ["transfer-exam", var exam, var successor, var transferReason] &&
            long.TryParse(exam, out var examId) && transferReason.Trim().Length is > 0 and <= 1000)
        {
            await using var connection = await store.OpenAsync(CancellationToken.None);
            await using var tx = await connection.BeginTransactionAsync();
            using var lookup = new MySqlCommand("""
                SELECT e.responsible_teacher_id,u.id FROM exams e JOIN app_users owner ON owner.id=e.responsible_teacher_id
                JOIN teacher_school_grants g ON g.school_id=e.school_id AND g.redeemed_at IS NOT NULL
                JOIN app_users u ON u.id=g.user_id AND u.role='Teacher' AND u.disabled_at IS NULL
                WHERE e.id=@exam AND u.username=@successor AND u.id<>owner.id
                AND (owner.disabled_at IS NOT NULL OR e.voided_at IS NOT NULL OR e.end_at<=UTC_TIMESTAMP(6)) FOR UPDATE
                """, connection, tx);
            lookup.Parameters.AddWithValue("@exam", examId);
            lookup.Parameters.AddWithValue("@successor", successor);
            await using var row = await lookup.ExecuteReaderAsync();
            if (!await row.ReadAsync()) return 1;
            var previous = row.GetInt64(0);
            var next = row.GetInt64(1);
            await row.DisposeAsync();
            using var change = new MySqlCommand("""
                UPDATE exams SET responsible_teacher_id=@next WHERE id=@exam;
                INSERT INTO exam_ownership_history(exam_id,previous_owner,next_owner,operator_name,reason,changed_at)
                VALUES(@exam,@previous,@next,@operator,@reason,UTC_TIMESTAMP(6));
                """, connection, tx);
            change.Parameters.AddWithValue("@exam", examId);
            change.Parameters.AddWithValue("@previous", previous);
            change.Parameters.AddWithValue("@next", next);
            change.Parameters.AddWithValue("@operator", Environment.UserName);
            change.Parameters.AddWithValue("@reason", transferReason.Trim());
            await change.ExecuteNonQueryAsync();
            await tx.CommitAsync();
            return 0;
        }

        if (args is ["list-deletion-requests"])
        {
            await using var connection = await store.OpenAsync(CancellationToken.None);
            using var command = new MySqlCommand("""
                SELECT r.id,u.username,r.status,r.requested_at FROM account_deletion_requests r
                JOIN app_users u ON u.id=r.user_id WHERE r.status IN ('Pending','Reviewing','Queued','Processing','Failed') ORDER BY r.id
                """, connection);
            await using var rows = await command.ExecuteReaderAsync();
            while (await rows.ReadAsync())
                Console.WriteLine($"{rows.GetInt64(0)}\t{rows.GetString(1)}\t{rows.GetString(2)}\t{rows.GetDateTime(3):O}");
            return 0;
        }
        Console.Error.WriteLine("operations-admin issue-password-recovery | revoke-reviewer | disable | restore | transfer-class | transfer-exam | recount-attendance | list-deletion-requests | deletion-status | deletion-approve <id> [--apply] | deletion-receipts | deletion-reapply <fingerprint>");
        return 1;
    }

    private static async Task<int> ExecuteAsync(ExamGovernance store, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await store.OpenAsync(CancellationToken.None);
        using var command = new MySqlCommand(sql, connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        return await command.ExecuteNonQueryAsync() == 1 ? 0 : 1;
    }
}
