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
$question = (Call '/api/teacher/questions' $null $demo | Select-Object -First 1).id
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
$null = Call '/api/teacher/exams' @{ title = $newTitle; questionIds = @($question); classIds = @($target) } $demo
$assigned = Call '/api/exams' $null $student.token
if (!($assigned | Where-Object title -eq $title) -or !($assigned | Where-Object title -eq $newTitle)) {
    throw 'Assigned exam snapshots missing.'
}
'Class administration checks passed.'
