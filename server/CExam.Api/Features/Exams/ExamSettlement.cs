using MySqlConnector;

internal sealed class ExamSettlement(string connectionString, ExamDatabase database)
{
    public async Task FinalizeExpiredAttemptsAsync(CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await FinalizeAsync(connection, dueOnly: true, cancellationToken);
    }

    internal static async Task FinalizeAsync(MySqlConnection connection, bool dueOnly,
        CancellationToken cancellationToken, long? userId = null, long? attemptId = null, long? examId = null, string? sessionHash = null)
    {
        await using var update = new MySqlCommand("""
            UPDATE exam_attempts a
            JOIN exams e ON e.id=a.exam_id
            LEFT JOIN exam_assignments ea ON ea.exam_id=a.exam_id AND ea.user_id=a.user_id
            SET a.status='Submitted', a.submitted_at=CASE WHEN e.end_at <= UTC_TIMESTAMP(6) THEN e.end_at ELSE CURRENT_TIMESTAMP END,
                a.total_score=(SELECT COALESCE(SUM(points),0) FROM exam_answers WHERE attempt_id=a.id)
            WHERE a.status='InProgress' AND e.voided_at IS NULL
              AND (@attempt IS NULL OR a.id=@attempt) AND (@user IS NULL OR a.user_id=@user)
              AND (@exam IS NULL OR e.id=@exam)
              AND (@dueOnly OR ea.access_revoked_at IS NULL)
              AND (@dueOnly OR EXISTS (SELECT 1 FROM app_users u WHERE u.id=a.user_id AND u.disabled_at IS NULL))
              AND ((e.end_at <= UTC_TIMESTAMP(6)) OR (NOT @dueOnly AND a.write_session_hash=@session AND (e.start_at IS NULL OR e.start_at <= UTC_TIMESTAMP(6))))
            """, connection);
        update.Parameters.AddWithValue("@attempt", (object?)attemptId ?? DBNull.Value);
        update.Parameters.AddWithValue("@user", (object?)userId ?? DBNull.Value);
        update.Parameters.AddWithValue("@exam", (object?)examId ?? DBNull.Value);
        update.Parameters.AddWithValue("@dueOnly", dueOnly);
        update.Parameters.AddWithValue("@session", sessionHash);
        await update.ExecuteNonQueryAsync(cancellationToken);
    }
}
