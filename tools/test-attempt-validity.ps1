param(
    [Parameter(Mandatory)][string]$BaseUrl,
    [Parameter(Mandatory)][string]$FixtureContainer
)
$ErrorActionPreference = 'Stop'
if ($FixtureContainer -notlike 'cexam-invalid-*' -or ([uri]$BaseUrl).Host -ne '127.0.0.1') {
    throw 'Use a dedicated cexam-invalid-* MySQL fixture container with database cexam and a loopback API.'
}

function Sql([string]$query) {
    $result = $query | docker exec -i $FixtureContainer sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" exec mysql -uroot -N -B cexam'
    if ($LASTEXITCODE -ne 0) { throw 'Fixture SQL failed.' }
    return $result
}

function Request($method, $path, $token, $body = $null, $expected = 200) {
    $request = @{ Method=$method; Uri="$BaseUrl$path"; SkipHttpErrorCheck=$true; TimeoutSec=10 }
    if ($token) { $request.Headers = @{ Authorization="Bearer $token" } }
    if ($null -ne $body) { $request.ContentType = 'application/json'; $request.Body = ConvertTo-Json $body -Compress }
    $response = Invoke-WebRequest @request
    if ($response.StatusCode -ne $expected) { throw "$method $path returned $($response.StatusCode), expected $expected" }
    if ($response.Headers.'Content-Type' -match 'json') { return ConvertFrom-Json $response.Content -NoEnumerate }
    return $response.Content
}

$tag = [guid]::NewGuid().ToString('N').Substring(0,8)
$teacher = (Request POST /api/auth/login $null @{ username='teacher'; password='teacher123' }).token
$student = (Request POST /api/auth/login $null @{ username='student'; password='student123' }).token
$null = Sql @"
INSERT INTO app_users(username,password_hash,role)
SELECT 'other$tag',password_hash,role FROM app_users WHERE username='teacher'
UNION ALL SELECT CONCAT(f.label,'$tag'),u.password_hash,u.role FROM app_users u
CROSS JOIN (SELECT 'absent' label UNION ALL SELECT 'zero' UNION ALL SELECT 'revoked' UNION ALL SELECT 'pending') f
WHERE u.username='student';
"@
$other = (Request POST /api/auth/login $null @{ username="other$tag"; password='teacher123' }).token
$ids = @(Sql "SELECT id FROM app_users WHERE username IN ('student','absent$tag','zero$tag','revoked$tag','pending$tag')" | ForEach-Object { [long]$_ })
$exam = (Request POST /api/teacher/exams $teacher @{ title="Validity $tag"; questionIds=@(1); studentIds=$ids; durationMinutes=0 }).id
$attempt = (Request POST "/api/exams/$exam/start" $student @{}).id
$null = Request POST "/api/exam-attempts/$attempt/submit" $student @{}
$validity = "/api/teacher/exams/$exam/attempts/$attempt/validity"
$reportPath = "/api/teacher/exams/$exam/grade-report"
$publish = "/api/teacher/exams/$exam/publish-grades"
$invalidate = @{ isInvalid=$true; reason='Synthetic review' }
$restore = @{ isInvalid=$false; reason='Synthetic reversal' }
$null = Request PUT $validity $teacher $invalidate 409
$null = Request POST "/api/teacher/exams/$exam/close" $teacher @{}
$null = Sql @"
INSERT INTO exam_attempts(exam_id,user_id,status,total_score,submitted_at)
SELECT $exam,id,'Submitted',0,UTC_TIMESTAMP() FROM app_users WHERE username='zero$tag';
INSERT INTO exam_attempts(exam_id,user_id,status,total_score,submitted_at)
SELECT $exam,id,'Submitted',NULL,UTC_TIMESTAMP() FROM app_users WHERE username IN ('pending$tag','revoked$tag');
UPDATE exam_assignments a JOIN app_users u ON u.id=a.user_id
SET a.access_revoked_at=UTC_TIMESTAMP(6) WHERE a.exam_id=$exam AND u.username='revoked$tag';
INSERT INTO exam_answers(attempt_id,question_id,selected_option,is_correct,points,judge_status)
VALUES ($attempt,1,0,FALSE,0,'AwaitingManual');
"@
$null = Request PUT $validity $student $invalidate 403
$null = Request PUT $validity $other $invalidate 404
$null = Request PUT "/api/teacher/exams/$exam/attempts/0/validity" $teacher $invalidate 404
$null = Request PUT $validity $teacher @{ isInvalid=$true; reason=' ' } 400
$null = Request PUT $validity $teacher $invalidate
$null = Request PUT $validity $teacher $invalidate
if ((Sql "SELECT COUNT(*) FROM exam_attempt_validity_history WHERE attempt_id=$attempt") -ne 1) {
    throw 'A repeated request wrote another audit entry.'
}
$report = Request GET $reportPath $teacher
$csv = Request GET "$reportPath.csv" $teacher
if ($report.originalAssignedCount -ne 5 -or $report.assignedCount -ne 4 -or $report.submittedCount -ne 3 -or
    $report.invalidCount -ne 1 -or $report.revokedCount -ne 1 -or $report.pendingCount -ne 1 -or
    $null -ne $report.averageScore -or (@($report.rows.status | Sort-Object) -join ',') -ne
    (@('缺考','待评分','待发布','答卷无效','访问已撤销') | Sort-Object | Join-String -Separator ',') -or
    $csv -notmatch ',答卷无效,,' -or $csv -notmatch ',访问已撤销,,') {
    throw 'Report row states, CSV or totals differ.'
}
if ((Request GET /api/grades $student).attemptId -contains $attempt) { throw 'Unreleased result is visible.' }
$null = Request PUT $validity $teacher $restore
if ((Request GET $reportPath $teacher).pendingCount -ne 2) { throw 'Restoring the answer did not restore pending status.' }
$null = Sql "UPDATE exam_attempts a JOIN app_users u ON u.id=a.user_id SET a.total_score=0 WHERE a.exam_id=$exam AND u.username='pending$tag';"
$null = Request POST $publish $teacher @{} 409
$null = Request PUT $validity $teacher $invalidate
$null = Request POST $publish $teacher @{}
$null = Request PUT $validity $teacher $restore 409
$null = Request GET "/api/grades/$attempt/answers" $student $null 404
$teacherAnswers = Request GET "/api/teacher/attempts/$attempt/answers" $teacher
if ($teacherAnswers.Count -ne 1) { throw 'Teacher review lost the original answer.' }
$grades = Request GET /api/grades $student
$grade = $grades.Where({ $_.attemptId -eq $attempt }, 'First')[0]
$report = Request GET $reportPath $teacher
$csv = Request GET "$reportPath.csv" $teacher
if (!$grade.isInvalid -or $null -ne $grade.totalScore -or $grade.PSObject.Properties.Name -contains 'invalidReason' -or
    $report.averageScore -ne 0 -or $report.publishedCount -ne 2 -or $csv -notmatch ',已发布,0,') {
    throw 'The released invalid result, valid zero or CSV is incorrect.'
}

$raceExam = (Request POST /api/teacher/exams $teacher @{ title="Release race $tag"; questionIds=@(1); studentIds=@(1); durationMinutes=0 }).id
$raceAttempt = (Request POST "/api/exams/$raceExam/start" $student @{}).id
$null = Request POST "/api/exam-attempts/$raceAttempt/submit" $student @{}
$null = Request POST "/api/teacher/exams/$raceExam/close" $teacher @{}
$http = [Net.Http.HttpClient]::new()
try {
    $http.DefaultRequestHeaders.Authorization = [Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $teacher)
    $json = [Net.Http.StringContent]::new((ConvertTo-Json $invalidate -Compress), [Text.Encoding]::UTF8, 'application/json')
    $change = $http.PutAsync("$BaseUrl/api/teacher/exams/$raceExam/attempts/$raceAttempt/validity", $json)
    $release = $http.PostAsync("$BaseUrl/api/teacher/exams/$raceExam/publish-grades", $null)
    $changeStatus = [int]($change.GetAwaiter().GetResult().StatusCode)
    $releaseStatus = [int]($release.GetAwaiter().GetResult().StatusCode)
} finally { $http.Dispose() }
$raceGrades = Request GET /api/grades $student
$raceGrade = $raceGrades.Where({ $_.attemptId -eq $raceAttempt }, 'First')[0]
$auditCount = [int](Sql "SELECT COUNT(*) FROM exam_attempt_validity_history WHERE attempt_id=$raceAttempt")
if ($releaseStatus -ne 200 -or $changeStatus -notin 200,409 -or !$raceGrade -or
    $raceGrade.isInvalid -ne ($changeStatus -eq 200) -or $auditCount -ne [int]($changeStatus -eq 200)) {
    throw 'Concurrent change and release disagreed with the published result or audit.'
}
'Attempt validity checks passed.'
