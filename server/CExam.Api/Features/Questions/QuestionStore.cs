using MySqlConnector;

internal sealed class QuestionStore(string connectionString, ExamDatabase database)
{
    public async Task<IReadOnlyList<TeacherQuestionRecord>> GetTeacherQuestionsAsync(long ownerId, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        var result = new List<TeacherQuestionRecord>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT id, stem, option_a, option_b, option_c, option_d, correct_option, is_published, visibility, points, question_type, definition, owner_id=@owner, practice_explanation, practice_topic, practice_difficulty FROM questions WHERE owner_id=@owner OR owner_id IS NULL ORDER BY id", connection);
        command.Parameters.AddWithValue("@owner", ownerId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
            result.Add(new TeacherQuestionRecord(reader.GetInt64(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4), reader.GetString(5), reader.GetInt32(6), reader.GetBoolean(7), reader.GetString(8), reader.GetInt32(9), reader.GetString(10), ExamDbValues.ReadJson<QuestionDefinition>(reader, 11), !reader.IsDBNull(12) && reader.GetBoolean(12), ExamDbValues.NullableText(reader, 13), ExamDbValues.NullableText(reader, 14), reader.IsDBNull(15) ? null : reader.GetInt32(15)));
        return result;
    }

    public async Task<bool> UpdatePracticeMetadataAsync(long ownerId, long id, string? topic, int difficulty, string? visibility, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            UPDATE questions SET practice_topic=NULLIF(@topic,''), practice_difficulty=NULLIF(@difficulty,0),
                visibility=COALESCE(@visibility,visibility)
            WHERE id=@id AND owner_id=@owner AND
                (COALESCE(@visibility,'')<>'PublicPractice' OR question_type<>'Program' OR
                 COALESCE(NULLIF(JSON_UNQUOTE(JSON_EXTRACT(definition,'$.scoringMode')),''),'Automatic')='Automatic')
            """, connection);
        command.Parameters.AddWithValue("@owner", ownerId);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@topic", topic);
        command.Parameters.AddWithValue("@difficulty", difficulty);
        command.Parameters.AddWithValue("@visibility", visibility);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<bool> UpdatePracticeExplanationAsync(long ownerId, long id, string explanation, CancellationToken ct)
    {
        await database.EnsureReadyAsync(ct);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(ct);
        await using var command = new MySqlCommand("""
            UPDATE questions SET practice_explanation=NULLIF(@explanation,'')
            WHERE id=@id AND owner_id=@owner AND question_type='SingleChoice'
            """, connection);
        command.Parameters.AddWithValue("@explanation", explanation);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@owner", ownerId);
        return await command.ExecuteNonQueryAsync(ct) == 1;
    }

    public async Task<long> CreateQuestionAsync(long ownerId, QuestionInput input, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("INSERT INTO questions(owner_id, stem, option_a, option_b, option_c, option_d, correct_option, is_published, visibility, points, question_type, definition, practice_explanation) VALUES (@owner, @stem, @a, @b, @c, @d, @correct, @published, @visibility, COALESCE(@points,1), @type, @definition, @explanation); SELECT LAST_INSERT_ID();", connection);
        command.Parameters.AddWithValue("@owner", ownerId);
        AddQuestionParameters(command, input);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken));
    }

    public async Task<int> CreateQuestionsAsync(long ownerId, IReadOnlyList<QuestionInput> inputs, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        try
        {
            foreach (var input in inputs)
            {
                await using var command = new MySqlCommand("INSERT INTO questions(owner_id, stem, option_a, option_b, option_c, option_d, correct_option, is_published, visibility, points, question_type, definition, practice_explanation) VALUES (@owner, @stem, @a, @b, @c, @d, @correct, @published, @visibility, COALESCE(@points,1), @type, @definition, @explanation)", connection, transaction);
                command.Parameters.AddWithValue("@owner", ownerId); AddQuestionParameters(command, input);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken); return inputs.Count;
        }
        catch { await transaction.RollbackAsync(cancellationToken); throw; }
    }

    public async Task<bool> UpdateQuestionAsync(long ownerId, long id, QuestionInput input, CancellationToken cancellationToken)
    {
        await database.EnsureReadyAsync(cancellationToken);
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("UPDATE questions SET stem=@stem, option_a=@a, option_b=@b, option_c=@c, option_d=@d, correct_option=@correct, is_published=@published, visibility=@visibility, points=COALESCE(@points,points), question_type=@type, definition=@definition, practice_explanation=COALESCE(@explanation,practice_explanation) WHERE id=@id AND owner_id=@owner", connection);
        command.Parameters.AddWithValue("@id", id);
        command.Parameters.AddWithValue("@owner", ownerId);
        AddQuestionParameters(command, input);
        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    private static void AddQuestionParameters(MySqlCommand command, QuestionInput input)
    {
        var singleChoice = input.QuestionType == ExamQuestionTypes.SingleChoice;
        command.Parameters.AddWithValue("@stem", input.Stem.Trim());
        command.Parameters.AddWithValue("@a", singleChoice ? input.OptionA.Trim() : "");
        command.Parameters.AddWithValue("@b", singleChoice ? input.OptionB.Trim() : "");
        command.Parameters.AddWithValue("@c", singleChoice ? input.OptionC.Trim() : "");
        command.Parameters.AddWithValue("@d", singleChoice ? input.OptionD.Trim() : "");
        command.Parameters.AddWithValue("@correct", singleChoice ? input.CorrectOption : 0);
        command.Parameters.AddWithValue("@published", input.IsPublished);
        command.Parameters.AddWithValue("@visibility", input.Visibility);
        command.Parameters.AddWithValue("@type", input.QuestionType);
        command.Parameters.AddWithValue("@definition", ExamQuestionTypes.Serialize(input.Definition));
        command.Parameters.AddWithValue("@points", (object?)input.Points ?? DBNull.Value);
        command.Parameters.AddWithValue("@explanation", (object?)input.PracticeExplanation?.Trim() ?? DBNull.Value);
    }
}
