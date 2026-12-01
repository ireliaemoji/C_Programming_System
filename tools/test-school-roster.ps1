param(
    [Parameter(Mandatory)][string]$ApiDll,
    [string]$BaseUrl = 'http://127.0.0.1:5197'
)

$ErrorActionPreference = 'Stop'
if (-not $env:ConnectionStrings__Default) { throw 'Set ConnectionStrings__Default to the isolated API database.' }

function Call($path, $body, $token, $expected = 200) {
    $headers = @{}
    if ($token) { $headers.Authorization = "Bearer $token" }
    $response = Invoke-WebRequest -Uri "$BaseUrl$path" -Method Post -Headers $headers `
        -ContentType 'application/json' -Body (ConvertTo-Json -Compress -InputObject $body) -SkipHttpErrorCheck -TimeoutSec 15
    if ($response.StatusCode -ne $expected) { throw "$path returned $($response.StatusCode), expected $expected." }
    if ($response.Content) { return ConvertFrom-Json -InputObject $response.Content }
}

function Run-SchoolCommand($arguments, $pattern = '^OK$') {
    $output = @(& dotnet $ApiDll @arguments)
    if ($LASTEXITCODE -ne 0 -or $output[-1] -notmatch $pattern) { throw 'School administration command failed.' }
    return $output[-1]
}

function Register($name) {
    $account = @{ username = $name; password = 'Synthetic-Pass!123' }
    $null = Call '/api/auth/register' $account $null
    return (Call '/api/auth/login' $account $null).token
}

function Payload($lines, $mode = 'import', $review = $null) {
    return @{ csv = "studentNumber,studentName,administrativeClass`n$lines"; mode = $mode; review = $review }
}

$run = [guid]::NewGuid().ToString('N')
$school = "Roster A $run"
$otherSchool = "Roster B $run"
$teacherName = "roster-a-$run"
$otherName = "roster-b-$run"
$teacher = Register $teacherName
$other = Register $otherName
$student = Register "roster-student-$run"
$previewPath = '/api/teacher/school-roster/preview'
$commitPath = '/api/teacher/school-roster/commit'
$activationPath = '/api/student/school-identity/confirm'

$null = Run-SchoolCommand @('school-admin', 'open', $school)
$null = Run-SchoolCommand @('school-admin', 'open', $school)
$null = Run-SchoolCommand @('school-admin', 'open', $otherSchool)
foreach ($scope in @(@($school, $teacherName, $teacher), @($otherSchool, $otherName, $other))) {
    $invite = Run-SchoolCommand @('issue-teacher-invite', $scope[0], $scope[1]) '^[0-9A-F]{32}$'
    $null = Call '/api/teacher-school/redeem' @{ inviteCode = $invite } $scope[2]
}

$row = '00123,"Synthetic, Student",Class X'
$second = '00124,Other Student,Class X'
$batch = "$row`n$second`n$row"
$null = Call $previewPath (Payload $row) $student 403
$null = Call $previewPath (Payload $row) $teacher 403
$null = Run-SchoolCommand @('school-admin', 'grant-roster', $school, $teacherName)
$null = Run-SchoolCommand @('school-admin', 'grant-roster', $otherSchool, $otherName)

$invalid = Call $previewPath (Payload "$row`nabc,") $teacher
if ($invalid.canCommit -or $invalid.rows[1].status -ne 'invalid') { throw 'Malformed row did not block the batch.' }
$conflict = Call $previewPath (Payload "$row`n00123,Different,Class X") $teacher
if ($conflict.canCommit -or ($conflict.rows.status -join ',') -ne 'conflict,conflict') { throw 'Conflicting duplicate accepted.' }
$null = Call $commitPath (Payload "$row`n00123,Different,Class X" 'import' $conflict.review) $teacher 400

$plan = Call $previewPath (Payload $batch) $teacher
if (!$plan.canCommit -or $plan.school -ne $school -or ($plan.rows.status -join ',') -ne 'new,new,duplicate') {
    throw 'Unexpected import preview.'
}
if (@($plan.rows | Where-Object activationCode).Count) { throw 'Preview exposed codes.' }
$null = Call $commitPath (Payload $batch 'import' $plan.review) $other 409
$null = Call $commitPath (Payload $row 'import' $plan.review) $teacher 409
$issued = Call $commitPath (Payload $batch 'import' $plan.review) $teacher
if ($issued.rows.Count -ne 2 -or $issued.rows[0].studentNumber -ne '00123' -or
    $issued.rows[0].activationCode -notmatch '^[0-9A-F]{32}$') { throw 'Expected two codes and leading zero.' }
$null = Call $commitPath (Payload $batch 'import' $plan.review) $teacher 409
$duplicate = Call $previewPath (Payload $batch) $teacher
if ($duplicate.canCommit -or ($duplicate.rows.status -join ',') -ne 'duplicate,duplicate,duplicate') { throw 'Repeated imports would rotate codes.' }
$crossSchool = Call $previewPath (Payload $row) $other
if (!$crossSchool.canCommit -or $crossSchool.school -ne $otherSchool) { throw 'Schools did not retain separate rosters.' }

$reissue = Call $previewPath (Payload $row 'reissue') $teacher
$replacement = Call $commitPath (Payload $row 'reissue' $reissue.review) $teacher
$null = Call $activationPath @{ studentNumber = '00123'; activationCode = $issued.rows[0].activationCode } $student 400
$bound = Call $activationPath @{ studentNumber = '00123'; activationCode = $replacement.rows[0].activationCode } $student
if ($bound.school -ne $school) { throw 'Replacement code bound to wrong school.' }
$blocked = Call $previewPath (Payload '00123,Corrected,Class X' 'correct') $teacher
if ($blocked.canCommit -or $blocked.rows[0].status -ne 'bound') { throw 'Teacher can edit a bound identity.' }
$null = Run-SchoolCommand @('school-admin', 'review', $school, '00123', 'Synthetic dispute reviewed')
$correctRow = '00124,Corrected,Class Y'
$correction = Call $previewPath (Payload $correctRow 'correct') $teacher
if (!$correction.canCommit -or $correction.rows[0].status -ne 'correct') { throw 'Unbound correction rejected.' }
$null = Call $commitPath (Payload $correctRow 'correct' $correction.review) $teacher
'School roster checks passed.'
