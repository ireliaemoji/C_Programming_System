"""Run from repository root with an isolated Unity project copy and a built API."""
import base64, hashlib, json, os, secrets, shutil, socket, subprocess as sp, sys, time, uuid
from pathlib import Path
from urllib.request import Request, build_opener, ProxyHandler

unity, project = sys.argv[1:]
project = Path(project).resolve()
if not project.is_relative_to(Path('.local').resolve()) or not (project/'Assets').is_dir():
    raise ValueError('Use a disposable project copy under .local')
for folder in ['Assets/Scripts', 'Packages', 'ProjectSettings']:
    for source in (Path('client')/folder).rglob('*'):
        if source.is_file():
            target = project/source.relative_to('client')
            if not target.exists() or source.read_bytes() != target.read_bytes():
                raise ValueError(f'Project copy differs from workspace: {source}')
fixture = project/'Assets/PracticeRestartCheck.cs'
if fixture.exists() and fixture.read_bytes()!=Path('tools/PracticeRestartCheck.cs').read_bytes():
    raise ValueError('Unexpected test fixture in project copy')
shutil.copyfile('tools/PracticeRestartCheck.cs', fixture)
env = dict(os.environ)
env['MYSQL_ROOT_PASSWORD'] = secrets.token_hex(24)
env['MYSQL_PWD'] = env['MYSQL_ROOT_PASSWORD']
def command(*args):
    return sp.check_output(args, env=env, text=True).strip()

cid = command('docker','run','--rm','-d','--tmpfs','/var/lib/mysql:rw,size=1g',
              '-e','MYSQL_ROOT_PASSWORD','-e','MYSQL_ROOT_HOST=%','-e','MYSQL_DATABASE=fixture',
              '-p','127.0.0.1::3306','mysql:8.4.9')
api = None
try:
    db = command('docker','port',cid,'3306').split(':')[-1]
    with socket.socket() as sock:
        sock.bind(('127.0.0.1',0))
        port = str(sock.getsockname()[1])
    url = 'http://127.0.0.1:' + port
    env.update(ASPNETCORE_URLS=url, Accounts__LocalOutbox=str(project.parent/'test-mail'),
               ConnectionStrings__Default=f"Server=127.0.0.1;Port={db};Database=fixture;User=root;Password={env['MYSQL_PWD']};")
    http = build_opener(ProxyHandler({}))
    def call(path, body=None, token=None):
        req = Request(url+path, json.dumps(body).encode() if body else None,
                      {'Content-Type':'application/json'})
        if token:
            req.add_header('Authorization','Bearer '+token)
        with http.open(req, timeout=10) as response:
            return json.load(response)
    def start():
        global api
        api = sp.Popen(['dotnet','bin/Debug/net10.0/CExam.Api.dll'],env=env,
                       cwd='server/CExam.Api',stdout=sp.DEVNULL,stderr=sp.DEVNULL)
        for _ in range(60):
            if api.poll() is not None:
                raise RuntimeError('API exited')
            try:
                if call('/health')['database']=='ok':
                    return
            except OSError:
                pass
            time.sleep(0.5)
        raise RuntimeError('API unavailable')
    for _ in range(60):
        if not sp.run(['docker','exec','-e','MYSQL_PWD',cid,'mysql','-uroot','fixture','-e','SELECT 1'],
                      env=env, stdout=sp.DEVNULL,stderr=sp.DEVNULL).returncode:
            break
        time.sleep(1)
    else:
        raise RuntimeError('Database unavailable')
    start()
    def student():
        data = dict(username='sync'+secrets.token_hex(5),password='Testing123!')
        call('/api/auth/register',data)
        return call('/api/auth/login',data)
    a,b = student(),student()
    teacher = call('/api/auth/login',dict(username='teacher',password='teacher123'))['token']
    q = call('/api/teacher/questions',dict(stem='Value?',questionType='FillBlank',isPublished=True,
             visibility='PublicPractice',definition=dict(acceptedAnswers=['42'])),teacher)['id']
    args = dict(TEST_PORT=port,TEST_USER=str(a['userId']),TEST_OTHER=str(b['userId']),
                TEST_TOKEN=a['token'],TEST_SUBMISSION=str(uuid.uuid4()),TEST_QUESTION=str(q))
    def pack(expiry):
        item = dict(id=1,stem="Sample",optionA="A",optionB="B",optionC="C",optionD="D",correctOption=1)
        raw = json.dumps(dict(userId=a['userId'],classId=1,expiresAtUnix=expiry,items=[item])).encode()
        return json.dumps(dict(schemaVersion=3,packId="class-1",version="A"*64,sizeBytes=len(raw),
                               contentHash=hashlib.sha256(raw).hexdigest().upper(),payload=base64.b64encode(raw).decode()))
    now = int(time.time())
    args.update(TEST_EXPIRY=str(now+604800),TEST_PACK=pack(now+3600),
                TEST_RENEW=pack(now+604800),TEST_EXPIRED=pack(now-1))
    api.terminate()
    api.wait()
    for phase in ['offline','online']:
        if phase=='online':
            start()
        log = project.parent/(phase+'-practice.log')
        result = sp.run([unity,'-batchmode','-nographics','-projectPath',str(project),
                         '-executeMethod','ExamClientDemo.VerifyPracticeRestart','-logFile',str(log)],
                        env=dict(os.environ,**args,TEST_PHASE=phase),timeout=420)
        if result.returncode or 'PracticeRestart PASS' not in log.read_text(errors='replace'):
            raise RuntimeError('Check '+str(log))
        print(phase,'PASS')
    for account, expected in [(a,1),(b,0)]:
        items = call('/api/practice-history',token=account['token'])['items']
        if len(items)!=expected or (expected and (items[0]['questionId']!=q or not items[0]['isCorrect'])):
            raise RuntimeError('Unexpected history')
    print('history PASS')
finally:
    if api and api.poll() is None:
        api.terminate()
        api.wait()
    command('docker','stop',cid)
