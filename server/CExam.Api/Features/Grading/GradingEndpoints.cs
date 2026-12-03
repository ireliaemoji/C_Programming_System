using System.Security.Claims;

internal static class GradingEndpoints
{
    internal static void Map(RouteGroupBuilder teacher, RouteGroupBuilder api)
    {
        teacher.MapPut("/exams/{examId:long}/attempts/{attemptId:long}/validity", async (long examId, long attemptId, AttemptValidityRequest request, ClaimsPrincipal user, GradeStore store, CancellationToken ct) =>
        {
            var reason = request.Reason?.Trim();
            if (request.IsInvalid is not bool isInvalid || string.IsNullOrEmpty(reason) || reason.Length > ExamQuestionTypes.MaxFeedbackCharacters)
                return Results.BadRequest(new { message = "请选择判定状态并填写 1–1000 字的原因。" });

            var category = request.PublicCategory?.Trim();
            var note = request.PublicNote?.Trim();
            if (category?.Length > 40 || note?.Length > 500)
                return Results.BadRequest(new { message = "学生可见分类最多 40 字，说明最多 500 字。" });
            var changed = await store.SetAttemptValidityAsync(user.UserId(), examId, attemptId, isInvalid, reason,
                isInvalid ? (string.IsNullOrWhiteSpace(category) ? "答卷复核" : category) : null,
                isInvalid ? (string.IsNullOrWhiteSpace(note) ? "如需复核，请联系课程教师。" : note) : null, ct);
            return changed is null ? Results.NotFound() : changed.Value ? Results.Ok(new { isInvalid })
                : Results.Conflict(new { message = "仅可在考试结束且成绩开放前调整仍有考试访问权的已交答卷。" });
        });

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
