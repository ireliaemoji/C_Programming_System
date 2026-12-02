param([string]$BaseUrl = 'http://127.0.0.1:51731')
$ErrorActionPreference = 'Stop'
function Call($method, $path, $token, $body = $null, $expected = 200) {
    $request = @{ Method = $method; Uri = "$BaseUrl$path"; SkipHttpErrorCheck = $true; TimeoutSec = 10 }
    if ($token) { $request.Headers = @{ Authorization = "Bearer $token" } }
    if ($null -ne $body) { $request.ContentType = 'application/json'; $request.Body = ConvertTo-Json $body -Depth 8 -Compress }
    $result = Invoke-WebRequest @request
    if ($result.StatusCode -ne $expected) { throw "$method $path returned $($result.StatusCode): $($result.Content)" }
    if ($result.Content) { return ConvertFrom-Json -InputObject $result.Content -NoEnumerate }
}
$teacher = (Call POST /api/auth/login $null @{ username='teacher'; password='teacher123' }).token
$student = (Call POST /api/auth/login $null @{ username='student'; password='student123' }).token
$name = 'template-'+[guid]::NewGuid().ToString('N').Substring(0,12)
$other = Call POST /api/auth/register $null @{ username=$name; password='Synthetic-test!123' }
$otherToken = (Call POST /api/auth/login $null @{ username=$name; password='Synthetic-test!123' }).token
$questionDraft = @{ stem='Template snapshot original'; optionA='A'; optionB='B'; optionC='C'; optionD='D'; correctOption=1; isPublished=$true; visibility='TeacherPrivate' }
$question = (Call POST /api/teacher/questions $teacher $questionDraft).id
$classOne = (Call POST /api/teacher/classes $teacher @{ name="Template One $name" }).id
$classTwo = (Call POST /api/teacher/classes $teacher @{ name="Template Two $name" }).id
$null = Call POST "/api/teacher/classes/$classOne/members" $teacher @{ usernames=@('student') }
$null = Call POST "/api/teacher/classes/$classTwo/members" $teacher @{ usernames=@($name) }
$draft = @{ name="Fixture $name"; instructions='Read the original instructions'; items=@(@{ questionId=$question; points=17 }) }
$template = Call POST /api/teacher/exam-templates $teacher $draft
$path = "/api/teacher/exam-templates/$($template.id)"
$null = Call GET /api/teacher/exam-templates $student $null 403
if (!( (Call GET /api/teacher/exam-templates $teacher).id -contains $template.id )) { throw 'Template list omitted saved template.' }
$preview = Call GET "$path/preview" $teacher
$publication = @{ title="First $name"; templateId=$template.id; templatePreview=$preview.preview; classIds=@($classOne) }
$first = (Call POST /api/teacher/exams $teacher $publication).id
$draft.instructions = 'Read the revised instructions'
$draft.items[0].points = 23
$draft.version = 1
$updated = Call PUT $path $teacher $draft
$null = Call PUT $path $teacher $draft 409
$null = Call POST /api/teacher/exams $teacher $publication 409
$publication.title = "Second $name"
$publication.classIds = @($classTwo)
$publication.templatePreview = (Call GET "$path/preview" $teacher).preview
$questionDraft.stem = 'Template snapshot revised'
$null = Call PUT "/api/teacher/questions/$question" $teacher $questionDraft
$null = Call POST /api/teacher/exams $teacher $publication 409
$publication.templatePreview = (Call GET "$path/preview" $teacher).preview
$second = (Call POST /api/teacher/exams $teacher $publication).id
$firstView = Call GET "/api/exams/$first/instructions" $student
$secondView = Call GET "/api/exams/$second/instructions" $otherToken
if ($firstView.totalPoints -ne 17 -or $firstView.instructions -ne 'Read the original instructions' -or !$firstView.canStart -or
    $secondView.totalPoints -ne 23 -or $secondView.instructions -ne $draft.instructions -or $updated.version -ne 2) {
    throw 'Incorrect instructions or points snapshot.'
}
$null = Call GET "/api/exams/$second/instructions" $student $null 404
$null = Call GET "/api/exams/$first/instructions" $otherToken $null 404
$before = Call GET /api/exams $student
if (($before | Where-Object id -eq $first).attemptId) { throw 'Reading instructions started an attempt.' }
$attempt = Call POST "/api/exams/$first/start" $student @{}
if (!$attempt.canWrite) { throw 'Existing start flow failed.' }
$originalItems = Call GET "/api/exam-attempts/$($attempt.id)/questions" $student
if ($originalItems[0].stem -ne 'Template snapshot original') { throw 'Published question was modified by a later question-bank edit.' }
$direct = (Call POST /api/teacher/exams $teacher @{ title="Direct $name"; templateId=0; questionIds=@($question); classIds=@($classOne); startDelayMinutes=15; durationMinutes=10 }).id
$directView = Call GET "/api/exams/$direct/instructions" $student
if ($directView.instructions -or $directView.canStart) { throw 'Direct publication or future exam behavior changed.' }
$null = Call POST "/api/exams/$direct/start" $student @{} 404
'Exam template and instructions checks passed.'
