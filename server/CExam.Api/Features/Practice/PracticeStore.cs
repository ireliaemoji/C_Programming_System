using System.Security.Cryptography;
using System.Text.Json;
using MySqlConnector;

internal sealed class PracticeStore(string connectionString, ExamDatabase database)
{
    private const string PublicSingleChoice = "is_published=TRUE AND visibility='PublicPractice' AND question_type='SingleChoice'";

    public async Task<OfflinePracticePack> GetOfflinePackAsync(CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        var questions = new List<OfflinePracticeQuestion>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand($"""
            SELECT id, stem, option_a, option_b, option_c, option_d, correct_option, practice_explanation
            FROM questions WHERE {PublicSingleChoice} AND correct_option BETWEEN 1 AND 4 ORDER BY id
            """, connection);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            questions.Add(new OfflinePracticeQuestion(reader.GetInt64(0), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5),
                reader.GetInt32(6), ExamDbValues.NullableText(reader, 7)));
        var version = Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(questions)));
        return new OfflinePracticePack(1, version, questions);
    }

    public async Task<IReadOnlyList<QuestionRecord>> GetQuestionsAsync(CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<QuestionRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand($"SELECT id, stem, option_a, option_b, option_c, option_d FROM questions WHERE {PublicSingleChoice} ORDER BY id", connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new QuestionRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetString(3), reader.GetString(4), reader.GetString(5), QuestionRevision(reader, 1)));
        return result;
    }

    private static string QuestionRevision(MySqlDataReader reader, int stemIndex) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new[]
        {
            reader.GetString(stemIndex), reader.GetString(stemIndex + 1), reader.GetString(stemIndex + 2),
            reader.GetString(stemIndex + 3), reader.GetString(stemIndex + 4)
        })));

    public async Task<PracticeAnswerSave> SaveAnswerAsync(long userId, long questionId, PracticeAnswerRequest request, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        // Serialize submissions for the same account before checking the receipt and updating the wrong-answer book.
        using var account = new MySqlCommand("SELECT id FROM app_users WHERE id=@user AND disabled_at IS NULL FOR UPDATE", connection, transaction);
        account.Parameters.AddWithValue("@user", userId);
        if (await account.ExecuteScalarAsync(cancellationToken) is null) return new(null);
        var submissionId = (request.SubmissionId ?? Guid.NewGuid()).ToString("N");
        var selectedOption = request.SelectedOption;
        using var prior = new MySqlCommand("""
            SELECT question_id, selected_option, correct_option, explanation
            FROM practice_history WHERE user_id=@user AND submission_id=@submission
            """, connection, transaction);
        prior.Parameters.AddWithValue("@user", userId);
        prior.Parameters.AddWithValue("@submission", submissionId);
        await using (var reader = await prior.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                if (reader.GetInt64(0) != questionId || reader.GetInt32(1) != selectedOption)
                    return new(null, "作答编号已用于另一份答案。");
                var previousCorrect = reader.GetInt32(2);
                return new(new PracticeResult(questionId, previousCorrect == selectedOption, previousCorrect,
                    ExamDbValues.NullableText(reader, 3)));
            }
        }

        await using var command = new MySqlCommand($"""
            SELECT correct_option, practice_explanation, stem, option_a, option_b, option_c, option_d
            FROM questions WHERE id=@id AND {PublicSingleChoice}
            FOR SHARE
            """, connection, transaction);
        command.Parameters.AddWithValue("@id", questionId);
        int correct;
        string stem;
        string? explanation;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (!await reader.ReadAsync(cancellationToken)) return new(null);
            if (request.Revision is { } revision && !string.Equals(revision, QuestionRevision(reader, 2), StringComparison.OrdinalIgnoreCase))
                return new(null, "题目内容已更新，请重新加载后作答。");
            correct = reader.GetInt32(0);
            explanation = reader.IsDBNull(1) ? null : reader.GetString(1);
            stem = reader.GetString(2);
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
        using var history = new MySqlCommand("""
            INSERT INTO practice_history(user_id,submission_id,question_id,stem,selected_option,correct_option,explanation,recorded_at)
            VALUES (@user,@submission,@question,@stem,@selected,@correct,@explanation,UTC_TIMESTAMP(6))
            """, connection, transaction);
        history.Parameters.AddWithValue("@user", userId);
        history.Parameters.AddWithValue("@submission", submissionId);
        history.Parameters.AddWithValue("@question", questionId);
        history.Parameters.AddWithValue("@stem", stem);
        history.Parameters.AddWithValue("@selected", selectedOption);
        history.Parameters.AddWithValue("@correct", correct);
        history.Parameters.AddWithValue("@explanation", explanation);
        await history.ExecuteNonQueryAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);
        return new(new PracticeResult(questionId, isCorrect, correct, explanation));
    }

    public async Task<PracticeHistoryPage> GetHistoryAsync(long userId, long? beforeId, CancellationToken ct)
    {
        const int pageSize = 20;
        await database.EnsureReadyAsync(ct);
        var records = new List<PracticeHistoryEntry>(pageSize + 1);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        using var command = new MySqlCommand("""
            SELECT id,question_id,stem,selected_option,correct_option,recorded_at
            FROM practice_history WHERE user_id=@user AND (@before IS NULL OR id<@before)
            ORDER BY id DESC LIMIT @limit
            """, connection);
        command.Parameters.AddWithValue("@user", userId);
        command.Parameters.AddWithValue("@before", beforeId);
        command.Parameters.AddWithValue("@limit", pageSize + 1);
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
            records.Add(new PracticeHistoryEntry(reader.GetInt64(0), reader.GetInt64(1), reader.GetString(2),
                reader.GetInt32(3), reader.GetInt32(4), DateTime.SpecifyKind(reader.GetDateTime(5), DateTimeKind.Utc)));
        var hasMore = records.Count > pageSize;
        if (hasMore) records.RemoveAt(pageSize);
        return new(records, hasMore ? records[^1].Id : null);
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
                reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetBoolean(6), QuestionRevision(reader, 1)));
        return result;
    }
}

internal sealed record OfflinePracticeQuestion(long Id, string Stem, string OptionA, string OptionB,
    string OptionC, string OptionD, int CorrectOption, string? Explanation);
internal sealed record OfflinePracticePack(int SchemaVersion, string Version, IReadOnlyList<OfflinePracticeQuestion> Items);
