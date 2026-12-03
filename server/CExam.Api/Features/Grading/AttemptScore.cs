using MySqlConnector;

internal static class AttemptScore
{
    // This correlated query uses the attempt alias t in all three callers.
    internal const string PendingGrading = """
        SELECT 1 FROM exam_answers pa
        JOIN exam_questions pq ON pq.exam_id=t.exam_id AND pq.question_id=pa.question_id
        LEFT JOIN exam_grade_overrides pg ON pg.attempt_id=pa.attempt_id AND pg.question_id=pa.question_id
        WHERE pa.attempt_id=t.id AND (
            pa.judge_status='Pending' OR
            (pg.attempt_id IS NULL AND (
                pa.judge_status IN ('SystemError','AwaitingManual') OR
                (pa.answer_text IS NOT NULL AND JSON_UNQUOTE(JSON_EXTRACT(pq.definition,'$.scoringMode'))='Mixed')
            ))
        )
        """;

    internal static async Task RefreshAsync(MySqlConnection connection, MySqlTransaction transaction, long attemptId, CancellationToken ct)
    {
        using var updateAttempt = new MySqlCommand("""
            UPDATE exam_attempts t SET total_score=(
                SELECT COALESCE(SUM(COALESCE(g.points,
                    CASE WHEN JSON_UNQUOTE(JSON_EXTRACT(eq.definition,'$.scoringMode'))='Mixed' THEN 0 ELSE a.points END, 0)),0)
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
