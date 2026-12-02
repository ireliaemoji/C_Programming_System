# Run on a disposable local test database. The script redeems school authorization for the seeded demo teacher.
param(
    [Parameter(Mandatory)][string]$ApiDll,
    [string]$BaseUrl = 'http://127.0.0.1:5137'
)

$ErrorActionPreference = 'Stop'
if (-not $env:ConnectionStrings__Default) { throw 'Set ConnectionStrings__Default to the isolated API database.' }

function Call($path, $body, $token, $expected = 200) {
    $arguments = @{ Uri = "$BaseUrl$path"; SkipHttpErrorCheck = $true; TimeoutSec = 10 }
    if ($token) { $arguments.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $body) {
        $arguments.Method = 'Post'
        $arguments.ContentType = 'application/json'
        $arguments.Body = ConvertTo-Json -Compress -InputObject $body
    }
    $response = Invoke-WebRequest @arguments
    if ($response.StatusCode -ne $expected) { throw "$path returned $($response.StatusCode), expected $expected." }
    if ($response.Content) { return ConvertFrom-Json -InputObject $response.Content -NoEnumerate }
}

function Issue($arguments) {
    $result = @(& dotnet $ApiDll @arguments)
    if ($LASTEXITCODE -ne 0 -or $result[-1] -notmatch '^[0-9A-F]{32}$') { throw 'Issuance failed.' }
    return $result[-1]
}

function Register($name) {
    $account = @{ username = $name; password = 'Synthetic-Pass!123' }
    $accountId = (Call '/api/auth/register' $account $null).id
    return @{ id = $accountId; token = (Call '/api/auth/login' $account $null).token }
}

$prefix = [guid]::NewGuid().ToString('N')
$school = "Admin school $prefix"
$studentName = "transfer-$prefix"
$student = Register $studentName
$demo = (Call '/api/auth/login' @{ username = 'teacher'; password = 'teacher123' } $null).token
$legacy = (Call '/api/teacher/classes' @{ name = "Legacy $prefix" } $demo).id
$problem = (Call '/api/teacher/classes' @{ name = "Conflicted $prefix" } $demo).id
$otherName = "unbound-$prefix"
$null = Register $otherName
$null = Call "/api/teacher/classes/$legacy/members" @{ usernames = @($studentName) } $demo
$null = Call "/api/teacher/classes/$problem/members" @{ usernames = @($otherName) } $demo
$questions = Call '/api/teacher/questions' $null $demo
$question = ($questions | Where-Object questionType -eq 'SingleChoice' | Select-Object -First 1).id
if (!$question) { throw 'A single-choice fixture is required.' }
$demoExam = (Call '/api/teacher/exams' @{ title = "Demo $prefix"; questionIds = @($question); classIds = @($legacy) } $demo).id
$null = Call "/api/teacher/exams/$demoExam/close" @{} $demo
$studentCode = Issue @('issue-student-activation', $school, '00123', 'Synthetic Student', 'Class X')
$null = Call '/api/student/school-identity/confirm' @{ studentNumber = '00123'; activationCode = $studentCode } $student.token
$invite = Issue @('issue-teacher-invite', $school, 'teacher')
$null = Call '/api/teacher-school/redeem' @{ inviteCode = $invite } $demo

$inspection = @(& dotnet $ApiDll class-admin inspect)
if ($LASTEXITCODE -ne 0) { throw 'Legacy inspection failed.' }
$rows = @($inspection | ForEach-Object { ConvertFrom-Json -InputObject $_ })
$mapped = $rows | Where-Object classId -eq $legacy
$unmapped = $rows | Where-Object classId -eq $problem
$schoolId = $mapped.teacherSchoolId.ToString()
if ($mapped.memberSchoolId -ne $mapped.teacherSchoolId -or $null -ne $unmapped.memberSchoolId) { throw 'Incorrect inspection.' }

function Admin($arguments, $expected = 0) {
    $result = @(& dotnet $ApiDll class-admin @arguments 2>&1)
    if ($LASTEXITCODE -ne $expected) { throw "Unexpected admin result: $result" }
    return ($result -join ' ')
}

$path = '/api/student/class-membership'
$null = Admin @('adopt', "$problem", $schoolId, '--apply') 1
$null = Admin @('adopt', "$legacy", $schoolId)
if ((Call $path $null $student.token).membership) { throw 'Adoption preview wrote a membership.' }
$null = Admin @('adopt', "$legacy", $schoolId, '--apply')
$null = Admin @('adopt', "$legacy", $schoolId, '--apply')
if ((Call $path $null $student.token).membership.id -ne $legacy) { throw 'Adoption failed.' }
$target = (Call '/api/teacher/classes' @{ name = "New class $prefix" } $demo).id
$transfer = @('transfer', $schoolId, '00123', "$legacy", "$target", 'Synthetic transfer')
$title = "Old exam $prefix"
$oldExam = (Call '/api/teacher/exams' @{ title = $title; questionIds = @($question); classIds = @($legacy) } $demo).id
$blocked = Admin ($transfer + '--apply') 1
if ($blocked -notlike '*尚未交卷*') { throw 'Wrong open exam rejection.' }
$attempt = (Invoke-RestMethod "$BaseUrl/api/exams/$oldExam/start" -Headers @{ Authorization = "Bearer $($student.token)" } -Method Post).id
$null = Admin ($transfer + '--apply') 1
$null = Invoke-RestMethod "$BaseUrl/api/exam-attempts/$attempt/submit" -Headers @{ Authorization = "Bearer $($student.token)" } -Method Post
foreach ($action in @('close','publish-grades')) {
    $null = Invoke-RestMethod "$BaseUrl/api/teacher/exams/$oldExam/$action" -Headers @{ Authorization = "Bearer $demo" } -Method Post
}

$null = Admin $transfer
if ((Call $path $null $student.token).membership.id -ne $legacy) { throw 'Transfer preview wrote the class.' }
$null = Admin ($transfer + '--apply')
$null = Admin ($transfer + '--apply')
if ((Call $path $null $student.token).membership.id -ne $target) { throw 'Transfer failed.' }
if (!(Call "/api/grades/$attempt/answers" $null $student.token)) { throw 'Prior grade review disappeared.' }
if (!(Call "/api/teacher/exams/$oldExam/attempts" $null $demo)) { throw 'Prior teacher attempt disappeared.' }

$null = Admin @('archive', $schoolId, "$legacy")
$null = Admin @('archive', $schoolId, "$legacy", '--apply')
$null = Admin @('archive', $schoolId, "$legacy", '--apply')
$null = Call "/api/teacher/classes/$legacy/members" @{ usernames = @($studentName) } $demo 400
$null = Call '/api/teacher/exams' @{ title = 'Archived'; questionIds = @($question); classIds = @($legacy, $target) } $demo 400
if ((Call '/api/teacher/classes' $null $demo | Where-Object id -eq $legacy).isOpen) { throw 'Archive failed.' }
$newTitle = "New exam $prefix"
$newExam = (Call '/api/teacher/exams' @{ title = $newTitle; questionIds = @($question); classIds = @($target) } $demo).id
$assigned = Call '/api/exams' $null $student.token
if (!($assigned | Where-Object title -eq $title) -or !($assigned | Where-Object title -eq $newTitle)) {
    throw 'Assigned exam snapshots missing.'
}
'Class administration checks passed.'

$members = "/api/teacher/classes/$target/members"
foreach ($query in @('00123', 'Synthetic', 'Class%20X')) {
    $page = Call "${members}?query=$query" $null $demo
    if ($page.page -ne 1 -or $page.items.Count -ne 1 -or $page.items[0].studentNumber -cne '00123') {
        throw "Member filter failed for $query."
    }
}
if ((Call "${members}?page=2" $null $demo).items.Count -ne 0 -or
    (Call "${members}?query=%25" $null $demo).items.Count -ne 0) { throw 'Page offset or literal search failed.' }
$null = Call "${members}?page=0" $null $demo 400
$null = Call $members $null $student.token 403
$null = Call '/api/teacher/classes/9223372036854775807/members' $null $demo 404

$otherTeacherName = "instructor-$prefix"
$otherTeacher = Register $otherTeacherName
$otherSchool = "Other school $prefix"
$null = & dotnet $ApiDll school-admin open $otherSchool
if ($LASTEXITCODE -ne 0) { throw 'Could not create the other school.' }
$otherInvite = Issue @('issue-teacher-invite', $otherSchool, $otherTeacherName)
$null = Call '/api/teacher-school/redeem' @{ inviteCode = $otherInvite } $otherTeacher.token
$otherTeacherToken = (Call '/api/auth/login' @{ username = $otherTeacherName; password = 'Synthetic-Pass!123' } $null).token
$null = Call $members $null $otherTeacherToken 404

$activeAttempt = (Call "/api/exams/$newExam/start" @{} $student.token).id
$answer = @{ questionId = $question; selectedOption = 1; revision = 1 }
$null = Call "/api/exam-attempts/$activeAttempt/answers" $answer $student.token
function Revoke($arguments, $expected = 0) {
    $result = @(& dotnet $ApiDll school-admin revoke @arguments 2>&1)
    if ($LASTEXITCODE -ne $expected) { throw "Unexpected revocation result: $result" }
    return ($result -join ' ')
}
$null = Revoke @($school, '00123', $otherName, 'Synthetic review', '--apply') 1
$revoke = @($school, '00123', $studentName, 'Synthetic review')
$null = Revoke $revoke
if ((Call $path $null $student.token).membership.id -ne $target) { throw 'Revocation preview wrote the class.' }
$null = Revoke ($revoke + '--apply')
$null = Revoke ($revoke + '--apply') 1
if ((Call '/api/student/school-identity' $null $student.token).identity -or
    (Call $path $null $student.token).membership -or
    (Call $members $null $demo).items.Count -ne 0) { throw 'Identity or membership still visible.' }
$visibleExams = Call '/api/exams' $null $student.token
if (($visibleExams.id -contains $oldExam) -or ($visibleExams.id -contains $newExam) -or ($visibleExams.id -notcontains $demoExam)) {
    throw 'Revocation did not isolate school exams.'
}
$null = Call "/api/exams/$newExam/start" @{} $student.token 404
$null = Call "/api/exam-attempts/$activeAttempt" $null $student.token 404
$null = Call "/api/exam-attempts/$activeAttempt/questions" $null $student.token 404
$answer.revision = 2
$null = Call "/api/exam-attempts/$activeAttempt/answers" $answer $student.token 404
$null = Call "/api/exam-attempts/$activeAttempt/submit" @{} $student.token 404
$null = Call "/api/grades/$attempt/answers" $null $student.token 404
if ((Call '/api/grades' $null $student.token).attemptId -contains $attempt) { throw 'Revoked grade still visible.' }
if (!(Call "/api/teacher/exams/$oldExam/attempts" $null $demo) -or
    !(Call "/api/teacher/exams/$newExam/attempts" $null $demo)) { throw 'Teacher history was lost.' }

$correctStudent = Register "correct-$prefix"
$null = Call '/api/student/school-identity/confirm' @{ studentNumber = '00123'; activationCode = $studentCode } $correctStudent.token 400
$replacement = Issue @('issue-student-activation', $school, '00123', 'Synthetic Student', 'Class X')
$null = Call '/api/student/school-identity/confirm' @{ studentNumber = '00123'; activationCode = $replacement } $correctStudent.token
$null = Call "/api/exams/$oldExam/start" @{} $correctStudent.token 404
'Member filtering and identity revocation checks passed.'
