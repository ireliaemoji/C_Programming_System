param([Parameter(Mandatory)][string]$BaseUrl, [Parameter(Mandatory)][string]$FixtureContainer)
$ErrorActionPreference = 'Stop'
if (([uri]$BaseUrl).Host -ne '127.0.0.1' -or $FixtureContainer -notlike 'cexam-invalid-policy-*') {
    throw 'Use a dedicated cexam-invalid-policy-* loopback fixture.'
}
function Sql([string]$sql) {
    $output = $sql | docker exec -i $FixtureContainer sh -c 'MYSQL_PWD="$MYSQL_ROOT_PASSWORD" exec mysql -uroot -N -B cexam'
    if ($LASTEXITCODE) { throw 'Fixture SQL failed.' }
    $output
}
function Request($method, $path, $token, $body = $null, $expected = 200) {
    $request = @{ Method=$method; Uri="$BaseUrl$path"; SkipHttpErrorCheck=$true; TimeoutSec=10 }
    if ($token) { $request.Headers = @{ Authorization="Bearer $token" } }
    if ($null -ne $body) { $request.ContentType='application/json'; $request.Body=ConvertTo-Json $body -Compress }
    $response = Invoke-WebRequest @request
    if ($response.StatusCode -ne $expected) { throw "$method $path returned $($response.StatusCode), expected $expected" }
    if ($response.Headers.'Content-Type' -match 'json') { return ConvertFrom-Json $response.Content -NoEnumerate }
    return $response.Content
}

$teacherCred = @{username='teacher';password='teacher123'}
$studentCred = @{username='student';password='student123'}
$teacher = (Request POST /api/auth/login $null $teacherCred).token
$student = (Request POST /api/auth/login $null $studentCred).token
$tag = [guid]::NewGuid().ToString('N').Substring(0,8)
$null = Sql @"
INSERT INTO schools(name) VALUES('review-$tag'),('other-$tag');
INSERT INTO app_users(username,password_hash,role)
SELECT CONCAT(prefix,'$tag'),password_hash,role FROM app_users u
CROSS JOIN (SELECT 'review' prefix UNION ALL SELECT 'outside') r WHERE u.username='teacher';
INSERT INTO school_reviewers(school_id,user_id)
SELECT s.id,u.id FROM schools s JOIN app_users u
WHERE (s.name='review-$tag' AND u.username IN ('review$tag','teacher'))
OR (s.name='other-$tag' AND u.username='outside$tag');
"@
$reviewer = (Request POST /api/auth/login $null @{username="review$tag";password='teacher123'}).token
$outsider = (Request POST /api/auth/login $null @{username="outside$tag";password='teacher123'}).token
$draft = @{title="Governance $tag"; questionIds=@(1); studentIds=@(1); durationMinutes=0}

$voidExam = (Request POST /api/teacher/exams $teacher $draft).id
$voidAttempt = (Request POST "/api/exams/$voidExam/start" $student @{}).id
$null = Request POST "/api/exam-attempts/$voidAttempt/answers" $student @{questionId=1;revision=1;selectedOption=2}
$void = Request POST "/api/teacher/exams/$voidExam/void" $teacher @{reason='Internal incident';publicNote='Makeup fixture'}
$null = Request POST "/api/exams/$voidExam/start" $student @{} 404
$null = Request POST "/api/exam-attempts/$voidAttempt/submit" $student @{} 404
$null = Request POST "/api/exam-attempts/$voidAttempt/answers" $student @{questionId=1;revision=2;selectedOption=1} 404
$list = Request GET /api/exams $student
$voidRow = $list.Where({$_.id -eq $voidExam})[0]
if ($void.pending -or $voidRow.attemptStatus -ne 'Voided' -or $voidRow.voidPublicNote -ne 'Makeup fixture' -or
    (Sql "SELECT selected_option FROM exam_answers WHERE attempt_id=$voidAttempt") -ne '2') {
    throw 'Void did not preserve the original attempt or show makeup information.'
}
$voidReport = Request GET "/api/teacher/exams/$voidExam/grade-report" $teacher
if (!$voidReport.isVoided -or $null -ne $voidReport.attendanceRate -or $null -ne $voidReport.averageScore) {
    throw 'A void exam appeared in outcome statistics.'
}

$exam = (Request POST /api/teacher/exams $teacher $draft).id
$attempt = (Request POST "/api/exams/$exam/start" $student @{}).id
$null = Request POST "/api/exam-attempts/$attempt/answers" $student @{questionId=1;revision=1;selectedOption=2}
$null = Request POST "/api/exam-attempts/$attempt/submit" $student @{}
$null = Request POST "/api/teacher/exams/$exam/close" $teacher @{}
$null = Sql "UPDATE exams SET school_id=(SELECT id FROM schools WHERE name='review-$tag') WHERE id=$exam;"
$null = Request PUT "/api/teacher/exams/$exam/attempts/$attempt/validity" $teacher @{
    isInvalid=$true;reason='Private reason';publicCategory='Answer review';publicNote='Contact the teacher'
}
$null = Request POST "/api/teacher/exams/$exam/publish-grades" $teacher @{}
$grades = Request GET /api/grades $student
$grade = $grades.Where({$_.attemptId -eq $attempt})[0]
$report = Request GET "/api/teacher/exams/$exam/grade-report" $teacher
if (!$grade.isInvalid -or $grade.invalidPublicNote -ne 'Contact the teacher' -or $grade.PSObject.Properties.Name -contains 'invalidReason' -or
    $report.attendanceRate -ne 100 -or !$report.attendanceFinal -or $report.invalidCount -ne 1 -or $report.validSubmittedCount -ne 0) {
    throw 'Public reason, privacy or frozen attendance failed.'
}
$exportPath = "/api/teacher/exams/$exam/grade-report.csv"
$noticePath = '/api/grade-export-notices'
$null = Request POST $exportPath $teacher @{recipients=@()}
$correction = Request POST "/api/teacher/exams/$exam/attempts/$attempt/correction" $teacher @{reason='Adjust and restore';score=0;isInvalid=$false}
$null = Request POST "/api/exam-result-reviews/$($correction.id)" $outsider @{approve=$true} 404
$null = Request POST "/api/exam-result-reviews/$($correction.id)" $teacher @{approve=$true} 404
$null = Request POST "/api/exam-result-reviews/$($correction.id)" $reviewer @{} 400
$queue = Request GET /api/exam-result-reviews $reviewer
$reviewItem = $queue.Where({$_.id -eq $correction.id})[0]
if (!$reviewItem.canReview -or $reviewItem.studentUsername -ne 'student' -or $reviewItem.attemptId -ne $attempt) { throw 'Review target absent.' }
if ((Request GET $noticePath $teacher).Where({$_.examId -eq $exam}).Count) {
    throw 'Unapproved correction triggered an export notice.'
}
$null = Request POST "/api/exam-result-reviews/$($correction.id)" $reviewer @{approve=$true}
$notices = (Request GET $noticePath $teacher).Where({$_.examId -eq $exam})
if ($notices.Count -ne 1 -or $notices[0].action -ne 'Replace' -or $notices[0].read -or
    $notices[0].fileName -notlike '*.csv') { throw 'Missing or invalid CSV replacement notice.' }
$noticeId = $notices[0].id
$readPath = "$noticePath/$noticeId/read"
if ((Request GET $noticePath $outsider).Where({$_.id -eq $noticeId}).Count) {
    throw 'Export notice visible to unrelated account.'
}
$null = Request PUT $readPath $outsider $null 404
$null = Request PUT $readPath $teacher $null 204
$null = Request PUT $readPath $teacher $null 204
if ((Request GET $noticePath $teacher).Where({$_.id -eq $noticeId -and $_.read}).Count -ne 1) {
    throw 'Export notice read state did not persist.'
}
'PASS CSV replacement after approval, recipient isolation and repeated read'
$grades = Request GET /api/grades $student
$grade = $grades.Where({$_.attemptId -eq $attempt})[0]
$csv = Request GET "/api/teacher/exams/$exam/grade-report.csv" $teacher
if ($grade.isInvalid -or $grade.totalScore -ne 0 -or !$grade.correctedAt -or $csv -notmatch ',已发布,0,') {
    throw 'Approved correction failed to reach student or CSV.'
}
$null = Sql "UPDATE exam_assignments SET access_revoked_at=UTC_TIMESTAMP(6) WHERE exam_id=$exam AND user_id=1;"
if ((Request GET "/api/teacher/exams/$exam/grade-report" $teacher).attendanceRate -ne 100) {
    throw 'Access revocation silently changed frozen attendance.'
}
$voidRequest = Request POST "/api/teacher/exams/$exam/void" $teacher @{reason='Review fixture';publicNote='New sitting'}
if (!$voidRequest.pending) { throw 'Published void bypassed review.' }
$null = Request POST "/api/exam-result-reviews/$($voidRequest.id)" $reviewer @{approve=$true}
if (!(Request GET "/api/teacher/exams/$exam/grade-report" $teacher).isVoided) { throw 'Reviewed void did not take effect.' }

$deleteAccount = @{username="delete$tag";password='FixturePass123'}
$null = Request POST /api/auth/register $null $deleteAccount
$deleteLogin = Request POST /api/auth/login $null $deleteAccount
$null = Request POST /api/auth/deletion-request $deleteLogin.token @{password='incorrect'} 400
$null = Request POST /api/auth/deletion-request $deleteLogin.token @{password=$deleteAccount.password} 202
$null = Request POST /api/auth/deletion-request $deleteLogin.token @{password=$deleteAccount.password} 202
if ((Request GET /api/auth/deletion-request $deleteLogin.token).status -ne 'Pending' -or
    (Sql "SELECT COUNT(*) FROM account_deletion_requests WHERE user_id=$($deleteLogin.userId) AND status='Pending'") -ne '1') {
    throw 'Account deletion request was not idempotent.'
}
'Exam governance API checks passed.'
