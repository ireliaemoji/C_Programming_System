using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using MySqlConnector;

var schoolConsole = args.FirstOrDefault() == "school-console";
var checkPilot = args is ["--check-pilot"];
var issueStudentActivation = args.FirstOrDefault() == "issue-student-activation";
var issueTeacherInvite = args.FirstOrDefault() == "issue-teacher-invite";
var administerClasses = args.FirstOrDefault() == "class-admin";
var administerSchools = args.FirstOrDefault() == "school-admin";
var administerOperations = args.FirstOrDefault() == "operations-admin";
var builder = WebApplication.CreateBuilder(schoolConsole || checkPilot || issueStudentActivation || issueTeacherInvite || administerClasses || administerSchools || administerOperations ? [] : args);
var connectionString = builder.Configuration.GetConnectionString("Default") ?? string.Empty;
builder.Services.AddSingleton(new HealthOptions(
    connectionString));
var localAccountOutbox = builder.Configuration["Accounts:LocalOutbox"];
var resendApiKey = builder.Configuration["Accounts:Resend:ApiKey"];
var resendFrom = builder.Configuration["Accounts:Resend:From"];
var resendConfigured = !string.IsNullOrWhiteSpace(resendApiKey) || !string.IsNullOrWhiteSpace(resendFrom);
if (resendConfigured && !string.IsNullOrWhiteSpace(localAccountOutbox))
    throw new InvalidOperationException("Choose either local account outbox or Resend.");
if (resendConfigured && (string.IsNullOrWhiteSpace(resendApiKey) || !System.Net.Mail.MailAddress.TryCreate(resendFrom, out _)))
    throw new InvalidOperationException("Resend requires an API key and valid sender address.");
var mode = builder.Configuration["Deployment:Mode"] ?? "Local";
if (mode is not ("Local" or "Pilot") || (checkPilot && mode != "Pilot"))
    throw new InvalidOperationException("Expected Deployment__Mode=Local or Pilot. Preflight requires Pilot.");
if (mode == "Pilot")
{
    if (!resendConfigured || !string.IsNullOrWhiteSpace(localAccountOutbox))
        throw new InvalidOperationException("Pilot requires Resend and forbids local outbox.");
    if (builder.Environment.IsDevelopment())
        throw new InvalidOperationException("Pilot cannot run with Development hosting.");
    try { await PilotDeployment.ValidateAsync(builder.Configuration, connectionString); }
    catch (Exception error) when (error is not InvalidOperationException)
    {
        Console.Error.WriteLine($"Pilot preflight failed ({error.GetType().Name}). Check certificate and database settings.");
        Environment.ExitCode = 1;
        return;
    }
    if (checkPilot)
    {
        Console.WriteLine("Pilot preflight passed. Certificate trust, mail and schema migration not tested.");
        return;
    }
}
builder.Services.AddHttpClient<AccountCodeDelivery>(client => client.Timeout = TimeSpan.FromSeconds(8));
builder.Services.AddSingleton<IPasswordHasher<UserRecord>, AccountPasswordHasher>();
builder.Services.AddDataProtection().SetApplicationName("CExam.Accounts");
builder.Services.AddSingleton(services => new ExamDatabase(connectionString,
    services.GetRequiredService<IPasswordHasher<UserRecord>>(), !string.IsNullOrWhiteSpace(localAccountOutbox)));
builder.Services.AddSingleton(services => new QuestionStore(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new PracticeStore(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new TeacherClassStore(connectionString, services.GetRequiredService<ExamDatabase>(), !string.IsNullOrWhiteSpace(localAccountOutbox)));
builder.Services.AddSingleton(services => new ExamPublication(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new ExamTemplates(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new ExamEvents(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new ExamGovernance(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new ExamAttempts(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new ExamSettlement(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new GradeStore(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new ProgramJudgeStore(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new TeacherGradeReportQuery(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new GradeExportRegister(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new AccountStore(connectionString,
    services.GetRequiredService<ExamDatabase>(), services.GetRequiredService<IPasswordHasher<UserRecord>>(),
    services.GetRequiredService<IDataProtectionProvider>()));
builder.Services.AddAuthentication(AccountAuthentication.SchemeName)
    .AddScheme<AuthenticationSchemeOptions, AccountAuthentication>(AccountAuthentication.SchemeName, _ => { });
builder.Services.AddAuthorizationBuilder().AddPolicy("Teacher", policy => policy.RequireRole("Teacher"))
    .AddPolicy("Student", policy => policy.RequireRole("Student"));
builder.Services.AddSingleton(_ => PartitionedRateLimiter.Create<string, string>(key =>
    RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        { PermitLimit = 10, Window = TimeSpan.FromMinutes(1) })));
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("login", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 120, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy("account", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
    options.AddPolicy("practice-text", context => RateLimitPartition.GetFixedWindowLimiter(
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) ?? context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 20, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddHostedService<ExamDeadlineWorker>();
builder.Services.AddHostedService<ExamEventRetention>();
builder.Services.AddHostedService<SchoolExamRetention>();
builder.Services.AddSingleton<AccountDeletion>();
builder.Services.AddHostedService<AccountDeletionWorker>();
builder.Services.AddSingleton<DockerProgramJudge>();
builder.Services.AddHostedService<ProgramJudgeWorker>();
builder.Services.AddSingleton<QuestionImportService>();
builder.Services.AddSingleton(services => new SchoolIdentity(connectionString, services.GetRequiredService<ExamDatabase>()));

builder.Services.AddSingleton(services => new TeacherSchool(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new SchoolRoster(connectionString, services.GetRequiredService<ExamDatabase>()));
builder.Services.AddSingleton(services => new SchoolClassMembership(connectionString, services.GetRequiredService<ExamDatabase>()));

await using var app = builder.Build();
if (schoolConsole)
{
    if (args.Length != 1 || string.IsNullOrWhiteSpace(connectionString))
    {
        Console.Error.WriteLine("Usage: configure ConnectionStrings__Default and run school-console");
        Environment.ExitCode = 1;
        return;
    }
    var selection = SchoolRoster.SelectCommand(new MySqlConnectionStringBuilder(connectionString), mode);
    if (selection is null) return;
    args = selection;
    administerSchools = args[0] == "school-admin";
    issueTeacherInvite = args[0] == "issue-teacher-invite";
}
if (administerOperations)
{
    Environment.ExitCode = await OperationsAdmin.RunAsync(app.Services.GetRequiredService<ExamGovernance>(),
        app.Services.GetRequiredService<AccountStore>(), app.Services.GetRequiredService<AccountDeletion>(), args[1..]);
    return;
}
if (administerSchools)
{
    Environment.ExitCode = await app.Services.GetRequiredService<SchoolRoster>().AdminAsync(args[1..], CancellationToken.None);
    return;
}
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
if (mode == "Pilot")
    app.Use(async (context, next) =>
    {
        if (!context.Request.IsHttps) { context.Response.StatusCode = 400; return; }
        await next();
    });
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapAccounts();
SchoolIdentity.Map(app);
TeacherSchool.Map(app);
SchoolRoster.Map(app);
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

QuestionsEndpoints.Map(teacher);

ExamsEndpoints.Map(teacher, api);
ExamEvents.Map(teacher, api);
ExamGovernance.Map(teacher, api);

teacher.MapTeacherGradeReports();
GradeExportRegister.Map(api);

GradingEndpoints.Map(teacher, api);

ClassesEndpoints.Map(teacher);

PracticeEndpoints.Map(api);

app.Run();

public sealed record HealthOptions(string ConnectionString);
