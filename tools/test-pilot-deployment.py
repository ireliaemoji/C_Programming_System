"""Local-only deployment smoke test. Requires a Release publish, Docker, OpenSSL and pwsh."""
import concurrent.futures
import json
import os
import secrets
import shutil
import socket
import ssl
import subprocess as sp
import tempfile
import time
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import Request, build_opener, HTTPSHandler, ProxyHandler

root = Path('.local/publish').resolve()
assert (root/'CExam.Api.dll').is_file()
env = {k:v for k,v in os.environ.items() if not k.lower().startswith(
    ('kestrel__','accounts__','deployment__','aspnetcore_', 'dotnet_environment','connectionstrings__'))}
password = secrets.token_hex(24)
env.update(MYSQL_ROOT_PASSWORD=secrets.token_hex(24), MYSQL_USER='pilot', MYSQL_PASSWORD=password,
           MYSQL_DATABASE='fixture', MYSQL_PWD=password, ASPNETCORE_ENVIRONMENT='Production')
cid = sp.check_output(['docker','run','--rm','-d','--tmpfs','/var/lib/mysql:rw,size=1g',
    '-e','MYSQL_ROOT_PASSWORD','-e','MYSQL_USER','-e','MYSQL_PASSWORD','-e','MYSQL_DATABASE',
    '-p','127.0.0.1::3306','mysql:8.4.9'],env=env,text=True).strip()


def sql(statement):
    return sp.check_output(['docker','exec','-e','MYSQL_PWD',cid,'mysql','-upilot','fixture','-Nse',statement],
                           env=env,text=True,stderr=sp.DEVNULL).strip()


def request(path, data=None):
    req = Request(url+path, json.dumps(data).encode() if data is not None else None,
                  {'Content-Type':'application/json'})
    try:
        with http.open(req,timeout=20) as response:
            return response.status
    except HTTPError as error:
        return error.code


def check(ok, **changes):
    result = sp.run(['pwsh','-NoProfile','-File','tools/start-pilot.ps1','-CheckOnly'],
                    env=dict(env,**changes),capture_output=True,timeout=45)
    if (result.returncode == 0) != ok:
        raise RuntimeError('Unexpected preflight result: '+str(list(changes)))


def start(binary=root):
    global api
    api = sp.Popen(['dotnet','CExam.Api.dll'],cwd=binary,env=env,stdout=sp.DEVNULL,stderr=sp.DEVNULL)
    for _ in range(80):
        if api.poll() is not None:
            raise RuntimeError('API exited')
        try:
            if request('/health') == 200:
                return
        except OSError:
            pass
        time.sleep(.5)
    raise RuntimeError('Health timeout')


def check_mail(folder):
    # Replace only the HTTP transport in a disposable build, never in the published API.
    source = folder/'source'
    shutil.copytree('server/CExam.Api',source,ignore=shutil.ignore_patterns('bin','obj','.local'))
    program = source/'Program.cs'
    code = program.read_text(encoding='utf8')
    line = 'builder.Services.AddHttpClient<AccountCodeDelivery>(client => client.Timeout = TimeSpan.FromSeconds(8));'
    if code.count(line) != 1:
        raise RuntimeError('Check mail transport registration')
    program.write_text(code.replace(line,line[:-1]+'.ConfigurePrimaryHttpMessageHandler(() => new TestMail());'),encoding='utf8')
    shutil.copyfile('tools/TestMail.cs',source/'TestMail.cs')
    binary = folder/'mail-api'
    sp.run(['dotnet','publish',source,'-o',binary,'-p:NuGetAudit=false'],check=True,timeout=120)
    start(binary)
    email = 'case@example.invalid'
    login = dict(username='mailcase',password='Testing123!')
    def post(route,body,status):
        actual = request('/api/auth/'+route,body)
        if actual != status:
            raise RuntimeError(f'{route}: {actual} expected {status}')
    def sent():
        return (binary/'attempts.txt').read_text().splitlines()
    def resend(purpose):
        sql("UPDATE account_email_codes SET sent_at=UTC_TIMESTAMP()-INTERVAL 61 SECOND")
        post('email-code',dict(email=email,purpose=purpose),202)
    post('register',dict(login,email=email),200)
    post('login',login,409)
    post('email-code',dict(email=email,purpose='verify'),202)
    if sent()!=['rejected']:
        raise RuntimeError('Cooldown failed')
    resend('verify')
    if sent()!=['rejected','timeout']:
        raise RuntimeError('Timeout not simulated')
    resend('verify')
    expired = dict(email=email,code=sent()[-1])
    sql("UPDATE account_email_codes SET expires_at=UTC_TIMESTAMP()-INTERVAL 1 SECOND")
    post('verify-email',expired,400)
    resend('verify')
    verify = dict(email=email,code=sent()[-1])
    post('verify-email',verify,200)
    post('verify-email',verify,400)
    post('login',login,200)
    post('email-code',dict(email=email,purpose='reset'),202)
    reset = dict(email=email,code=sent()[-1],newPassword='Changed123!')
    post('reset-password',reset,200)
    post('reset-password',reset,400)
    post('login',login,401)
    post('login',dict(login,password=reset['newPassword']),200)
    print('PASS simulated rejection, timeout, cooldown, resend, expiry, single use and recovery')
    api.terminate()
    api.wait()


api = None
try:
    with tempfile.TemporaryDirectory() as directory:
        folder = Path(directory)
        (folder/'test.cnf').write_text('[req]\ndistinguished_name=dn\n[dn]\n')
        for args in [
            ['req','-config','test.cnf','-x509','-newkey','rsa:2048','-nodes','-days','1','-subj','/CN=localhost',
             '-addext','subjectAltName=IP:127.0.0.1','-keyout','key.pem','-out','cert.pem'],
            ['pkcs12','-export','-inkey','key.pem','-in','cert.pem','-out','test.pfx','-passout','env:MYSQL_PASSWORD']]:
            sp.run(['openssl',*args],cwd=folder,env=env,check=True,capture_output=True)
        with socket.socket() as sock:
            sock.bind(('127.0.0.1',0))
            port = sock.getsockname()[1]
        db = sp.check_output(['docker','port',cid,'3306'],text=True).strip().split(':')[-1]
        url = f'https://127.0.0.1:{port}'
        http = build_opener(ProxyHandler({}),HTTPSHandler(context=ssl.create_default_context(cafile=str(folder/'cert.pem'))))
        env.update(Deployment__Mode='Pilot',Kestrel__Endpoints__Https__Url=url,
                   Kestrel__Endpoints__Https__Certificate__Path=str(folder/'test.pfx'),
                   Kestrel__Endpoints__Https__Certificate__Password=password,
                   Accounts__Resend__From='test@example.invalid', Accounts__Resend__ApiKey='offline-test',
                   ConnectionStrings__Default=f'Server=127.0.0.1;Port={db};Database=fixture;User=pilot;Password={password}')
        for _ in range(60):
            try:
                sql('SELECT 1')
                break
            except sp.CalledProcessError:
                time.sleep(1)
        check(True)
        if sql('SHOW TABLES'):
            raise RuntimeError('Preflight wrote schema')
        check(False,Accounts__LocalOutbox=directory)
        check(False,Accounts__Resend__ApiKey='')
        check(False,Kestrel__Endpoints__Https__Url=url.replace('https:', 'http:'))
        check(False,Kestrel__Endpoints__Https__Certificate__Password='wrong')
        start()
        if sql('SELECT COUNT(*) FROM app_users') != '0':
            raise RuntimeError('Pilot seeded accounts')
        print('PASS read-only preflight, invalid configuration rejection and trusted test HTTPS')
        api.terminate()
        api.wait()
        check_mail(folder)
        pilot = env.copy()
        for key in list(env):
            if key.startswith(('Kestrel__','Accounts__Resend__')):
                del env[key]
        url = url.replace('https:', 'http:')
        env.update(Deployment__Mode='Local',ASPNETCORE_URLS=url,Accounts__LocalOutbox=directory)
        start()
        # Synthetic accounts reuse only the isolated fixture's demo student hash.
        for i in range(100):
            sql(f"INSERT INTO app_users(username,password_hash,role) SELECT 'learner{i}',password_hash,role FROM app_users WHERE username='student'")
        def login(i):
            return request('/api/auth/login',dict(username=f'learner{i}',password='student123'))
        with concurrent.futures.ThreadPoolExecutor(16) as pool:
            results = list(pool.map(login,range(100)))
        if results.count(200) != 100:
            raise RuntimeError(str({v:results.count(v) for v in set(results)}))
        if [login(0) for _ in range(10)] != [200]*9+[429]:
            raise RuntimeError('Account limit')
        if [login(i) for i in range(1,12)] != [200]*10+[429]:
            raise RuntimeError('Shared IP limit')
        if request('/api/auth/register',dict(username='limitcheck',password='Fixture123!')) != 200:
            raise RuntimeError('Registration quota shared')
        print('PASS 100 local logins, repeated-account limit and separate registration quota')
        api.terminate()
        api.wait()
        env = pilot
        check(False)
        print('PASS demo database rejected')
finally:
    if api and api.poll() is None:
        api.terminate()
        api.wait()
    sp.run(['docker','stop',cid],check=True,stdout=sp.DEVNULL)
