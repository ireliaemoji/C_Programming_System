using MySqlConnector;

internal static class ExamDbValues
{
    internal static string? NullableText(MySqlDataReader reader, int column) => reader.IsDBNull(column) ? null : reader.GetString(column);
    internal static T? ReadJson<T>(MySqlDataReader reader, int column) => ExamQuestionTypes.Deserialize<T>(NullableText(reader, column));
}
