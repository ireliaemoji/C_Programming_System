using MySqlConnector;

internal sealed class PracticeStore(string connectionString, ExamDatabase database)
{
    public async Task<IReadOnlyList<QuestionRecord>> GetQuestionsAsync(CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<QuestionRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT id, stem, option_a, option_b, option_c, option_d FROM questions WHERE is_published = TRUE AND visibility = 'PublicPractice' AND question_type='SingleChoice' ORDER BY id", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new QuestionRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5)));
        return result;
    }

    public async Task<PracticeResult?> SaveAnswerAsync(long userId, long questionId, int selectedOption, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await using var command = new MySqlCommand("""
            SELECT correct_option, practice_explanation FROM questions
            WHERE id=@id AND is_published=TRUE AND visibility='PublicPractice' AND question_type='SingleChoice'
            FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", questionId);
        int correct;
        string? explanation;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return null;
            correct = reader.GetInt32(0);
            explanation = reader.IsDBNull(1) ? null : reader.GetString(1);
        }
        var isCorrect = correct == selectedOption;
        await using var save = new MySqlCommand("INSERT INTO question_answers(user_id, question_id, selected_option, is_correct) VALUES (@user, @question, @selected, @correct) ON DUPLICATE KEY UPDATE selected_option = VALUES(selected_option), is_correct = VALUES(is_correct), created_at = CURRENT_TIMESTAMP", connection, transaction);
        save.Parameters.AddWithValue("@user", userId);
        save.Parameters.AddWithValue("@question", questionId);
        save.Parameters.AddWithValue("@selected", selectedOption);
        save.Parameters.AddWithValue("@correct", isCorrect);
        await save.ExecuteNonQueryAsync(cancellationToken);
        var reviewSql = isCorrect
            ? "UPDATE practice_review SET corrected_at=UTC_TIMESTAMP(6), updated_at=UTC_TIMESTAMP(6) WHERE user_id=@user AND question_id=@question AND corrected_at IS NULL"
            : """
                INSERT INTO practice_review(user_id, question_id, updated_at) VALUES (@user, @question, UTC_TIMESTAMP(6))
                ON DUPLICATE KEY UPDATE corrected_at=NULL, updated_at=UTC_TIMESTAMP(6)
                """;
        await using var review = new MySqlCommand(reviewSql, connection, transaction);
        review.Parameters.AddWithValue("@user", userId);
        review.Parameters.AddWithValue("@question", questionId);
        await review.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new PracticeResult(questionId, isCorrect, correct, explanation);
    }

    public async Task<IReadOnlyList<PracticeReviewQuestion>> GetPracticeReviewAsync(long userId, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        var result = new List<PracticeReviewQuestion>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            SELECT q.id, q.stem, q.option_a, q.option_b, q.option_c, q.option_d, r.corrected_at IS NOT NULL
            FROM practice_review r JOIN questions q ON q.id=r.question_id
            WHERE r.user_id=@user AND q.is_published=TRUE AND q.visibility='PublicPractice' AND q.question_type='SingleChoice'
            ORDER BY r.corrected_at IS NOT NULL, r.updated_at DESC, q.id
            """, connection);
        command.Parameters.AddWithValue("@user", userId);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            result.Add(new PracticeReviewQuestion(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetBoolean(6)));
        return result;
    }
}
