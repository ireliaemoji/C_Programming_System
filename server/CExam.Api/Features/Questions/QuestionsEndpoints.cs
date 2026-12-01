using System.Security.Claims;

internal static class QuestionsEndpoints
{
    internal static void Map(RouteGroupBuilder teacher)
    {
        teacher.MapGet("/questions", async (ClaimsPrincipal user, QuestionStore store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetTeacherQuestionsAsync(user.UserId(), cancellationToken));
        });

        teacher.MapPost("/questions", async (QuestionInput request, ClaimsPrincipal user, QuestionStore store, CancellationToken cancellationToken) =>
        {
            if (ExamQuestionTypes.Validate(request) is { } message) return Results.BadRequest(new { message });
            return Results.Ok(new { id = await store.CreateQuestionAsync(user.UserId(), request, cancellationToken) });
        });

        teacher.MapPut("/questions/{id:long}", async (long id, QuestionInput request, ClaimsPrincipal user, QuestionStore store, CancellationToken cancellationToken) =>
        {
            if (ExamQuestionTypes.Validate(request) is { } message) return Results.BadRequest(new { message });
            return await store.UpdateQuestionAsync(user.UserId(), id, request, cancellationToken) ? Results.Ok() : Results.NotFound();
        });

        teacher.MapPost("/questions/import", async (HttpRequest http, ClaimsPrincipal user, QuestionStore store, QuestionImportService importer, CancellationToken cancellationToken) =>
        {
            if (!http.HasFormContentType) return Results.BadRequest(new { message = "请使用 multipart/form-data 上传 CSV 或 XLSX 题库文件。" });
            var form = await http.ReadFormAsync(cancellationToken);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0 || file.Length > 5 * 1024 * 1024) return Results.BadRequest(new { message = "文件不能为空且不能超过5MB。" });
            await using var stream = file.OpenReadStream();
            var parsed = await importer.ParseAsync(stream, file.FileName, cancellationToken);
            if (parsed.Errors.Count > 0) return Results.BadRequest(new { errors = parsed.Errors });
            var count = await store.CreateQuestionsAsync(user.UserId(), parsed.Rows, cancellationToken);
            return Results.Ok(new { imported = count, visibility = "TeacherPrivate" });
        });
    }
}
