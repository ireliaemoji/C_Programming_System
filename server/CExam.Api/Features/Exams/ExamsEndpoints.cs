using System.Security.Claims;

internal static class ExamsEndpoints
{
    internal static void Map(RouteGroupBuilder teacher, RouteGroupBuilder api)
    {
        teacher.MapGet("/exam-templates", async (ClaimsPrincipal user, ExamTemplates templates, CancellationToken ct) =>
            Results.Ok(await templates.ListAsync(user.UserId(), ct)));
        teacher.MapPost("/exam-templates", (ExamTemplateInput input, ClaimsPrincipal user, ExamTemplates templates, CancellationToken ct) =>
            SaveTemplate(null, input, user, templates, ct));
        teacher.MapPut("/exam-templates/{id:long}", (long id, ExamTemplateInput input, ClaimsPrincipal user, ExamTemplates templates, CancellationToken ct) =>
            SaveTemplate(id, input, user, templates, ct));
        teacher.MapGet("/exam-templates/{id:long}/preview", async (long id, ClaimsPrincipal user, ExamTemplates templates, CancellationToken ct) =>
        {
            try
            {
                var preview = await templates.PreviewAsync(user.UserId(), id, ct);
                return preview is null ? Results.NotFound() : Results.Ok(preview);
            }
            catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
        });

        teacher.MapPost("/exams", async (ExamCreateRequest request, ClaimsPrincipal user, ExamPublication store, CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200) return Results.BadRequest(new { message = "考试标题不能为空且不能超过200个字符。" });
            try { return Results.Ok(new { id = await store.CreateExamAsync(user.UserId(), request, cancellationToken) }); }
            catch (ExamPreviewChangedException) { return Results.Conflict(new { message = "模板或题目有更新，请重新预览。" }); }
            catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
        });

        teacher.MapGet("/exams", async (ClaimsPrincipal user, ExamPublication store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetTeacherExamsAsync(user.UserId(), cancellationToken));
        });

        teacher.MapGet("/exams/{id:long}/attempts", async (long id, ClaimsPrincipal user, ExamAttempts store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetTeacherAttemptsAsync(user.UserId(), id, cancellationToken));
        });

        teacher.MapPost("/exams/{id:long}/close", async (long id, ClaimsPrincipal user, ExamAttempts store, CancellationToken cancellationToken) =>
        {
            return await store.CloseUntimedExamAsync(user.UserId(), id, cancellationToken)
                ? Results.Ok()
                : Results.Conflict(new { message = "只有本人已开放且未设置截止时间的考试可以手动结束。" });
        });

        api.MapGet("/exams", async (ClaimsPrincipal user, ExamPublication store, CancellationToken cancellationToken) =>
        {
            return Results.Ok(await store.GetExamsAsync(user.UserId(), cancellationToken));
        });

        api.MapGet("/exams/{id:long}/instructions", async (long id, ClaimsPrincipal user, ExamPublication store, CancellationToken ct) =>
        {
            var instructions = await store.GetInstructionsAsync(user.UserId(), id, ct);
            return instructions is null ? Results.NotFound() : Results.Ok(instructions);
        }).RequireAuthorization("Student");

        api.MapPost("/exams/{id:long}/start", async (long id, ClaimsPrincipal user, ExamAttempts store, CancellationToken cancellationToken) =>
        {
            var attempt = await store.StartAttemptAsync(user.UserId(), id, user.FindFirstValue(AccountAuthentication.SessionClaim)!, cancellationToken);
            return attempt is null ? Results.NotFound() : Results.Ok(attempt);
        });

        api.MapGet("/exam-attempts/{id:long}", async (long id, ClaimsPrincipal user, ExamAttempts store, CancellationToken cancellationToken) =>
        {
            var attempt = await store.GetAttemptAsync(user.UserId(), id, user.FindFirstValue(AccountAuthentication.SessionClaim)!, cancellationToken);
            return attempt is null ? Results.NotFound() : Results.Ok(attempt);
        });

        api.MapGet("/exam-attempts/{id:long}/questions", async (long id, ClaimsPrincipal user, ExamAttempts store, CancellationToken cancellationToken) =>
        {
            var questions = await store.GetAttemptQuestionsAsync(user.UserId(), id, cancellationToken);
            return questions is null ? Results.NotFound() : Results.Ok(questions);
        });

        api.MapPost("/exam-attempts/{id:long}/answers", async (long id, ExamAnswerRequest request, ClaimsPrincipal user, ExamAttempts store, CancellationToken cancellationToken) =>
        {
            if (request.AnswerText?.Length > ExamQuestionTypes.MaxCodeCharacters || request.SelectedOption is < 0 or > 4)
                return Results.BadRequest(new { message = "选项或文本答案超出有效范围。" });
            if (request.Revision is null or <= 0) return Results.BadRequest(new { message = "答案版本必须为正整数。" });
            return await store.SaveExamAnswerAsync(user.UserId(), id, user.FindFirstValue(AccountAuthentication.SessionClaim)!, request, cancellationToken) switch
            {
                ExamAnswerSave.Saved => Results.Ok(),
                ExamAnswerSave.Invalid => Results.BadRequest(new { message = "答案格式不符合题型。" }),
                ExamAnswerSave.Stale => Results.Conflict(new { code = "stale_revision", message = "服务器已有相同或更新的答案版本。" }),
                ExamAnswerSave.SessionChanged => Results.Conflict(new { code = "attempt_session_changed", message = "当前登录会话没有答卷写入权限，请从考试列表重新进入。" }),
                _ => Results.NotFound()
            };
        });

        api.MapPost("/exam-attempts/{id:long}/submit", async (long id, ClaimsPrincipal user, ExamAttempts store, CancellationToken cancellationToken) =>
        {
            var submission = await store.SubmitAttemptAsync(user.UserId(), id, user.FindFirstValue(AccountAuthentication.SessionClaim)!, cancellationToken);
            if (submission.SessionChanged)
                return Results.Conflict(new { code = "attempt_session_changed", message = "当前登录会话没有答卷写入权限，请从考试列表重新进入。" });
            return submission.Result is null ? Results.NotFound() : Results.Ok(submission.Result);
        });
    }

    private static async Task<IResult> SaveTemplate(long? id, ExamTemplateInput input, ClaimsPrincipal user, ExamTemplates templates, CancellationToken ct)
    {
        try
        {
            var template = await templates.SaveAsync(user.UserId(), id, input, ct);
            return template is null ? Results.NotFound() : Results.Ok(template);
        }
        catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
        catch (InvalidOperationException exception) { return Results.Conflict(new { message = exception.Message }); }
    }
}
