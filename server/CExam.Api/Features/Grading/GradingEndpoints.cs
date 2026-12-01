using System.Security.Claims;

internal static class GradingEndpoints
{
    internal static void Map(RouteGroupBuilder teacher, RouteGroupBuilder api)
    {
        teacher.MapPost("/exams/{id:long}/publish-grades", async (long id, ClaimsPrincipal user, GradeStore store, CancellationToken cancellationToken) =>
        {
            var published = await store.PublishTeacherGradesAsync(user.UserId(), id, cancellationToken);
            return published is null ? Results.NotFound() : published.Value ? Results.Ok(new { published = true }) : Results.Conflict(new { message = "请在考试结束、评测完成并处理系统错误后发布成绩。" });
        });

        teacher.MapGet("/attempts/{id:long}/answers", async (long id, ClaimsPrincipal user, GradeStore store, CancellationToken cancellationToken) =>
        {
            var answers = await store.GetReviewAnswersAsync(user.UserId(), id, teacher: true, cancellationToken);
            return answers is null ? Results.NotFound() : Results.Ok(answers);
        });

        teacher.MapPost("/attempts/{attemptId:long}/answers/{questionId:long}/grade", async (long attemptId, long questionId, GradeAnswerRequest request, ClaimsPrincipal user, GradeStore store, CancellationToken cancellationToken) =>
        {
            if (request.Points is not int points) return Results.BadRequest(new { message = "请选择要给的分值。" });
            try
            {
                var result = await store.GradeTeacherAnswerAsync(user.UserId(), attemptId, questionId, points, request.Feedback, cancellationToken);
                return result is null ? Results.NotFound() : Results.Ok(result);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
        });

        api.MapGet("/grades", async (ClaimsPrincipal user, GradeStore store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetGradesAsync(user.UserId(), cancellationToken));
        });

        api.MapGet("/grades/{id:long}/answers", async (long id, ClaimsPrincipal user, GradeStore store, CancellationToken cancellationToken) =>
        {
            var answers = await store.GetReviewAnswersAsync(user.UserId(), id, teacher: false, cancellationToken);
            return answers is null ? Results.NotFound() : Results.Ok(answers);
        }).RequireAuthorization("Student");
    }
}
