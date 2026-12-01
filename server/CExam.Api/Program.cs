using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;

var issueStudentActivation = args.FirstOrDefault() == "issue-student-activation";
var issueTeacherInvite = args.FirstOrDefault() == "issue-teacher-invite";
var administerClasses = args.FirstOrDefault() == "class-admin";
var builder = WebApplication.CreateBuilder(issueStudentActivation || issueTeacherInvite || administerClasses ? [] : args);
var connectionString = builder.Configuration.GetConnectionString("Default") ?? string.Empty;
builder.Services.AddSingleton(new HealthOptions(
    connectionString));
var localAccounts = new LocalAccountOptions(builder.Configuration["Accounts:LocalOutbox"]);
builder.Services.AddSingleton(localAccounts);
builder.Services.AddSingleton<IPasswordHasher<UserRecord>, AccountPasswordHasher>();
builder.Services.AddDataProtection().SetApplicationName("CExam.Accounts");
builder.Services.AddSingleton(services => new ExamDatabase(connectionString,
    services.GetRequiredService<IPasswordHasher<UserRecord>>(), !string.IsNullOrWhiteSpace(localAccounts.Outbox)));
builder.Services.AddSingleton(services => new ExamStore(connectionString, services.GetRequiredService<ExamDatabase>(),
    !string.IsNullOrWhiteSpace(localAccounts.Outbox)));
builder.Services.AddSingleton(services => new AccountStore(connectionString,
    services.GetRequiredService<ExamDatabase>(), services.GetRequiredService<IPasswordHasher<UserRecord>>(),
    services.GetRequiredService<IDataProtectionProvider>()));
builder.Services.AddAuthentication(AccountAuthentication.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, AccountAuthentication>(AccountAuthentication.SchemeName, _ => { });
builder.Services.AddAuthorizationBuilder().AddPolicy("Teacher", policy => policy.RequireRole("Teacher"))
    .AddPolicy("Student", policy => policy.RequireRole("Student"));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("account", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddHostedService<ExamDeadlineWorker>();
builder.Services.AddSingleton<DockerProgramJudge>();
builder.Services.AddHostedService<ProgramJudgeWorker>();
builder.Services.AddSingleton<QuestionImportService>();
builder.Services.AddSingleton(services => new SchoolIdentity(connectionString, services.GetRequiredService<ExamDatabase>()));

builder.Services.AddSingleton(services => new TeacherSchool(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new SchoolClassMembership(connectionString, services.GetRequiredService<ExamDatabase>()));

await using var app = builder.Build();
if (administerClasses)
{
    Environment.ExitCode = await ClassAdministration.RunAsync(connectionString,
        app.Services.GetRequiredService<ExamDatabase>(), args[1..]);
    return;
}
if (issueTeacherInvite)
{
    if (args.Length != 3)
    {
        Console.Error.WriteLine("Usage: issue-teacher-invite <school> <username>");
        Environment.ExitCode = 1;
        return;
    }

    try
    {
        var code = await app.Services.GetRequiredService<TeacherSchool>().IssueAsync(args[1], args[2], CancellationToken.None);
        if (code is not null) Console.WriteLine(code);
        else
        {
            Console.Error.WriteLine("学校或账号不存在，或账号已有学校身份。");
            Environment.ExitCode = 1;
        }
    }
    catch (ArgumentException exception)
    {
        Console.Error.WriteLine(exception.Message);
        Environment.ExitCode = 1;
    }
    return;
}
if (issueStudentActivation)
{
    if (args.Length != 5)
    {
        Console.Error.WriteLine("Usage: issue-student-activation <school> <student-number> <name> <administrative-class>");
        Environment.ExitCode = 1;
        return;
    }

    try
    {
        var identity = app.Services.GetRequiredService<SchoolIdentity>();
        var code = await identity.IssueAsync(args[1], args[2], args[3], args[4], CancellationToken.None);
        if (code is null)
        {
            Console.Error.WriteLine("该名单已绑定，或姓名、行政班级与现有名单不一致。");
            Environment.ExitCode = 1;
        }
        else Console.WriteLine(code);
    }
    catch (ArgumentException exception)
    {
        Console.Error.WriteLine(exception.Message);
        Environment.ExitCode = 1;
    }
    return;
}
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapAccounts();
SchoolIdentity.Map(app);
TeacherSchool.Map(app);
SchoolClassMembership.Map(app);

var api = app.MapGroup("/api").RequireAuthorization();
var teacher = api.MapGroup("/teacher").RequireAuthorization("Teacher");

app.MapGet("/health", async (HealthOptions options, ExamDatabase database, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    try
    {
        await using var connection = new MySqlConnection(options.ConnectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand("SELECT 1", connection);
        await command.ExecuteScalarAsync(cancellationToken);
        await database.EnsureReadyAsync(cancellationToken);
        return Results.Ok(new { status = "ok", database = "ok" });
    }
    catch (Exception exception) when (exception is MySqlException or InvalidOperationException or ArgumentException)
    {
        logger.LogWarning("Health check database connection failed ({ExceptionType}).", exception.GetType().Name);
        return Results.Json(
            new { status = "degraded", database = "unavailable" },
            statusCode: StatusCodes.Status503ServiceUnavailable);
    }
});

app.MapGet("/health/judge", async (IConfiguration configuration, DockerProgramJudge judge, CancellationToken ct) =>
{
    if (!configuration.GetValue<bool>("Judge:Enabled"))
        return Results.Json(new { status = "disabled" }, statusCode: StatusCodes.Status503ServiceUnavailable);

    return await judge.CanRunAsync(ct)
        ? Results.Ok(new { status = "ready" })
        : Results.Json(new { status = "unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

teacher.MapGet("/questions", async (ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    return Results.Ok(await store.GetTeacherQuestionsAsync(user.UserId(), cancellationToken));
});

teacher.MapPost("/questions", async (QuestionInput request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    if (ExamQuestionTypes.Validate(request) is { } message) return Results.BadRequest(new { message });
    return Results.Ok(new { id = await store.CreateQuestionAsync(user.UserId(), request, cancellationToken) });
});

teacher.MapPut("/questions/{id:long}", async (long id, QuestionInput request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    if (ExamQuestionTypes.Validate(request) is { } message) return Results.BadRequest(new { message });
    return await store.UpdateQuestionAsync(user.UserId(), id, request, cancellationToken) ? Results.Ok() : Results.NotFound();
});

teacher.MapPost("/questions/import", async (HttpRequest http, ClaimsPrincipal user, ExamStore store, QuestionImportService importer, CancellationToken cancellationToken) =>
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

teacher.MapPost("/exams", async (ExamCreateRequest request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 200) return Results.BadRequest(new { message = "考试标题不能为空且不能超过200个字符。" });
    try { return Results.Ok(new { id = await store.CreateExamAsync(user.UserId(), request, cancellationToken) }); }
    catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
});

teacher.MapGet("/exams", async (ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    return Results.Ok(await store.GetTeacherExamsAsync(user.UserId(), cancellationToken));
});

teacher.MapGet("/exams/{id:long}/attempts", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    return Results.Ok(await store.GetTeacherAttemptsAsync(user.UserId(), id, cancellationToken));
});

teacher.MapGet("/exams/{id:long}/grade-report", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken ct) =>
{
    var report = await store.GetTeacherGradeReportAsync(user.UserId(), id, ct);
    return report is null ? Results.NotFound() : Results.Ok(report);
});

teacher.MapGet("/exams/{id:long}/grade-report.csv", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken ct) =>
{
    var report = await store.GetTeacherGradeReportAsync(user.UserId(), id, ct);
    return report is null ? Results.NotFound() : Results.File(System.Text.Encoding.UTF8.GetBytes(report.ToCsv()),
        "text/csv; charset=utf-8", $"exam-{id}-grades.csv");
});

teacher.MapPost("/exams/{id:long}/publish-grades", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    var published = await store.PublishTeacherGradesAsync(user.UserId(), id, cancellationToken);
    return published is null ? Results.NotFound() : published.Value ? Results.Ok(new { published = true }) : Results.Conflict(new { message = "请在考试结束、评测完成并处理系统错误后发布成绩。" });
});

teacher.MapPost("/exams/{id:long}/close", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    return await store.CloseUntimedExamAsync(user.UserId(), id, cancellationToken)
        ? Results.Ok()
        : Results.Conflict(new { message = "只有本人已开放且未设置截止时间的考试可以手动结束。" });
});

teacher.MapGet("/attempts/{id:long}/answers", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    var answers = await store.GetReviewAnswersAsync(user.UserId(), id, teacher: true, cancellationToken);
    return answers is null ? Results.NotFound() : Results.Ok(answers);
});

teacher.MapPost("/attempts/{attemptId:long}/answers/{questionId:long}/grade", async (long attemptId, long questionId, GradeAnswerRequest request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    if (request.Points is not int points) return Results.BadRequest(new { message = "请选择要给的分值。" });
    try
    {
        var result = await store.GradeTeacherAnswerAsync(user.UserId(), attemptId, questionId, points, request.Feedback, cancellationToken);
        return result is null ? Results.NotFound() : Results.Ok(result);
    }
    catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
});

teacher.MapPost("/classes", async (ClassCreateRequest request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    if (string.IsNullOrWhiteSpace(request.Name) || request.Name.Length > 120) return Results.BadRequest(new { message = "班级名称不能为空且不能超过120个字符。" });
    var id = await store.CreateClassAsync(user.UserId(), request.Name, cancellationToken);
    return id is null ? Results.Conflict(new { message = "请先完成教师学校授权。" }) : Results.Ok(new { id });
});

teacher.MapGet("/classes", async (ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    return Results.Ok(await store.GetTeacherClassesAsync(user.UserId(), cancellationToken));
});

teacher.MapPost("/classes/{id:long}/members", async (long id, ClassMemberRequest request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    if (request.Usernames is null || request.Usernames.Count == 0) return Results.BadRequest(new { message = "至少需要一个学生账号。" });
    try { return Results.Ok(new { added = await store.AddClassMembersAsync(user.UserId(), id, request.Usernames, cancellationToken) }); }
    catch (ArgumentException exception) { return Results.BadRequest(new { message = exception.Message }); }
});

api.MapGet("/questions", async (ExamStore store, CancellationToken cancellationToken) =>
{
    return Results.Ok(await store.GetQuestionsAsync(cancellationToken));
});

api.MapGet("/practice-review", async (ClaimsPrincipal user, ExamStore store, CancellationToken ct) =>
{
    return Results.Ok(await store.GetPracticeReviewAsync(user.UserId(), ct));
}).RequireAuthorization("Student");

api.MapPost("/questions/{id:long}/answer", async (long id, AnswerRequest request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    if (request.SelectedOption is < 1 or > 4) return Results.BadRequest(new { message = "选项必须是 1 到 4。" });
    var result = await store.SaveAnswerAsync(user.UserId(), id, request.SelectedOption, cancellationToken);
    return result is null ? Results.NotFound() : Results.Ok(result);
});

api.MapGet("/exams", async (ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    return Results.Ok(await store.GetExamsAsync(user.UserId(), cancellationToken));
});

api.MapPost("/exams/{id:long}/start", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    var attempt = await store.StartAttemptAsync(user.UserId(), id, user.FindFirstValue(AccountAuthentication.SessionClaim)!, cancellationToken);
    return attempt is null ? Results.NotFound() : Results.Ok(attempt);
});

api.MapGet("/exam-attempts/{id:long}", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    var attempt = await store.GetAttemptAsync(user.UserId(), id, user.FindFirstValue(AccountAuthentication.SessionClaim)!, cancellationToken);
    return attempt is null ? Results.NotFound() : Results.Ok(attempt);
});

api.MapGet("/exam-attempts/{id:long}/questions", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    var questions = await store.GetAttemptQuestionsAsync(user.UserId(), id, cancellationToken);
    return questions is null ? Results.NotFound() : Results.Ok(questions);
});

api.MapPost("/exam-attempts/{id:long}/answers", async (long id, ExamAnswerRequest request, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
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

api.MapPost("/exam-attempts/{id:long}/submit", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    var submission = await store.SubmitAttemptAsync(user.UserId(), id, user.FindFirstValue(AccountAuthentication.SessionClaim)!, cancellationToken);
    if (submission.SessionChanged)
        return Results.Conflict(new { code = "attempt_session_changed", message = "当前登录会话没有答卷写入权限，请从考试列表重新进入。" });
    return submission.Result is null ? Results.NotFound() : Results.Ok(submission.Result);
});

api.MapGet("/grades", async (ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    return Results.Ok(await store.GetGradesAsync(user.UserId(), cancellationToken));
});

api.MapGet("/grades/{id:long}/answers", async (long id, ClaimsPrincipal user, ExamStore store, CancellationToken cancellationToken) =>
{
    var answers = await store.GetReviewAnswersAsync(user.UserId(), id, teacher: false, cancellationToken);
    return answers is null ? Results.NotFound() : Results.Ok(answers);
}).RequireAuthorization("Student");

app.Run();

public sealed record HealthOptions(string ConnectionString);
