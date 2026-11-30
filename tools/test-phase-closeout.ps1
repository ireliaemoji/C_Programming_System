param([string]$BaseUrl = 'http://127.0.0.1:5037')
$ErrorActionPreference = 'Stop'
if ([uri]$BaseUrl -and !([uri]$BaseUrl).IsLoopback) { throw 'Use the isolated loopback fixture API.' }

function Request($method, $path, $token, $body, $expected=200) {
    $params = @{Uri="$BaseUrl$path";Method=$method;TimeoutSec=12;SkipHttpErrorCheck=$true}
    if ($token) {$params.Headers=@{Authorization="Bearer $token"}}
    if ($null -ne $body) {$params.ContentType='application/json';$params.Body=ConvertTo-Json -InputObject $body -Depth 8 -Compress}
    $response=Invoke-WebRequest @params
    if ([int]$response.StatusCode -ne $expected) {throw "$method $path expected $expected, got $($response.StatusCode)"}
    if ($response.Content -and "$($response.Headers['Content-Type'])" -match 'application/json') {
        return $response.Content | ConvertFrom-Json
    }
    return $response.Content
}
function Assert($condition, $message) { if (!$condition) {throw $message} }

$teacher=(Request POST '/api/auth/login' $null @{username='teacher';password='teacher123'}).token
$student=(Request POST '/api/auth/login' $null @{username='student';password='student123'}).token
$suffix=[guid]::NewGuid().ToString('N').Substring(0,8)
$account='=' + 'closeout,' + $suffix
$fixturePassword='Synthetic-Closeout-123!'
$absent=Request POST '/api/auth/register' $null @{username=$account;password=$fixturePassword}
$other=(Request POST '/api/auth/login' $null @{username=$account;password=$fixturePassword}).token

$practice=Request POST '/api/teacher/questions' $teacher @{
    stem='Closeout practice fixture';optionA='Wrong';optionB='Right';optionC='C';optionD='D';correctOption=2
    isPublished=$true;visibility='PublicPractice';practiceExplanation='Review explanation fixture'
}
$private=Request POST '/api/teacher/questions' $teacher @{
    stem='Private fixture';optionA='Wrong';optionB='Right';optionC='C';optionD='D';correctOption=2
    isPublished=$true;visibility='TeacherPrivate';points=7
}
$questions=@(Request GET '/api/questions' $student $null)
Assert ($questions.id -contains $practice.id -and $questions.id -notcontains $private.id) 'Visibility boundary'
Assert (!$questions[0].PSObject.Properties['correctOption'] -and !$questions[0].PSObject.Properties['explanation']) 'Answer disclosure before practice'
Request POST "/api/questions/$($private.id)/answer" $student @{selectedOption=1} 404 | Out-Null
$wrong=Request POST "/api/questions/$($practice.id)/answer" $student @{selectedOption=1}
Assert (!$wrong.isCorrect -and $wrong.correctOption -eq 2 -and $wrong.explanation -eq 'Review explanation fixture') 'Practice answer detail'
Request POST '/api/auth/logout' $student $null 204 | Out-Null
$student=(Request POST '/api/auth/login' $null @{username='student';password='student123'}).token
$review=@(Request GET '/api/practice-review' $student $null | Where-Object id -EQ $practice.id)
Assert ($review.Count -eq 1 -and !$review[0].corrected) 'Review did not survive login'
Assert (@(Request GET '/api/practice-review' $other $null | Where-Object id -EQ $practice.id).Count -eq 0) 'Review leaked across students'
$right=Request POST "/api/questions/$($practice.id)/answer" $student @{selectedOption=2}
Assert ($right.isCorrect -and @(Request GET '/api/practice-review' $student $null | Where-Object id -EQ $practice.id)[0].corrected) 'Correction not persisted'
Request POST "/api/questions/$($practice.id)/answer" $student @{selectedOption=1} | Out-Null
Assert (!@(Request GET '/api/practice-review' $student $null | Where-Object id -EQ $practice.id)[0].corrected) 'New error did not reopen review'
$seed=Request POST '/api/questions/1/answer' $student @{selectedOption=2}
Assert (![string]::IsNullOrWhiteSpace($seed.explanation)) 'Seed explanation missing'
'PASS practice answer, visibility, login persistence, user isolation, correction and reopening'

$class=Request POST '/api/teacher/classes' $teacher @{name="Closeout $suffix"}
Request POST "/api/teacher/classes/$($class.id)/members" $teacher @{usernames=@('student')} | Out-Null
$exam=Request POST '/api/teacher/exams' $teacher @{
    title="Report $suffix";questionIds=@([long]$private.id);classIds=@([long]$class.id);studentIds=@([long]$absent.id)
    startDelayMinutes=0;durationMinutes=0
}
$report="/api/teacher/exams/$($exam.id)/grade-report"
Request GET $report $student $null 403 | Out-Null
Request GET "$report.csv" $student $null 403 | Out-Null
Request GET '/api/teacher/exams/9000001/grade-report' $teacher $null 404 | Out-Null
$attempt=Request POST "/api/exams/$($exam.id)/start" $student $null
Request POST "/api/exam-attempts/$($attempt.id)/answers" $student @{questionId=$private.id;selectedOption=2;revision=1} | Out-Null
Request POST "/api/exam-attempts/$($attempt.id)/submit" $student $null | Out-Null
$draft=Request GET $report $teacher $null
Assert ($draft.assignedCount -eq 2 -and $draft.submittedCount -eq 1 -and $draft.pendingCount -eq 0 -and $draft.publishedCount -eq 0 -and $null -eq $draft.averageScore) 'Draft report counts or average'
Assert (@($draft.rows | Where-Object status -EQ '未开考').Count -eq 1) 'Unstarted student missing'
Start-Sleep -Seconds 2
Request POST "/api/teacher/exams/$($exam.id)/close" $teacher $null | Out-Null
Request POST "/api/teacher/exams/$($exam.id)/publish-grades" $teacher $null | Out-Null
$published=Request GET $report $teacher $null
Assert ($published.assignedCount -eq 2 -and $published.publishedCount -eq 1 -and $published.averageScore -eq 7) 'Published report counts or mean'
Assert (@($published.rows | Where-Object status -EQ '缺考').Count -eq 1) 'Absent student missing'
$export=Request GET "$report.csv" $teacher $null
if ($export -is [byte[]]) {$export=[Text.Encoding]::UTF8.GetString($export)}
$rows=@($export.TrimStart([char]0xFEFF) | ConvertFrom-Csv)
Assert ($rows.Count -eq 2 -and ($rows | Where-Object 状态 -EQ '已发布').最终分 -eq '7') 'CSV scores differ from report'
Assert (($rows | Where-Object 状态 -EQ '缺考').学生账号 -eq ("'" + $account)) 'CSV spreadsheet formula escaping'
'PASS grade report assigned, submitted, draft, published average, absent, CSV and role scope'
