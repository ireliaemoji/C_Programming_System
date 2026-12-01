using MySqlConnector;

internal static class AttemptScore
{
    internal static async Task RefreshAsync(MySqlConnection connection, MySqlTransaction transaction, long attemptId, CancellationToken ct)
    {
        using var updateAttempt = new MySqlCommand("""
            UPDATE exam_attempts t SET total_score=(
                SELECT COALESCE(SUM(COALESCE(g.points, a.points, 0)),0)
                FROM exam_questions eq
                LEFT JOIN exam_answers a ON a.attempt_id=@attempt AND a.question_id=eq.question_id
                LEFT JOIN exam_grade_overrides g ON g.attempt_id=@attempt AND g.question_id=eq.question_id
                WHERE eq.exam_id=t.exam_id
            ) WHERE t.id=@attempt
            """, connection, transaction);
        updateAttempt.Parameters.AddWithValue("@attempt", attemptId);
        await updateAttempt.ExecuteNonQueryAsync(ct);
    }
}
