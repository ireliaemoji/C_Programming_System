"""Run after dotnet build server/CExam.Api. Only creates disposable loopback fixtures."""
import base64
import json
import os
import re
import secrets
import socket
import subprocess as sp
import tempfile
import time
from pathlib import Path
from urllib.error import HTTPError
from urllib.request import build_opener, ProxyHandler, Request

dll = Path("server/CExam.Api/bin/Debug/net10.0/CExam.Api.dll").resolve()
if not dll.is_file():
    raise RuntimeError("Build the API first")
env = {k:v for k,v in os.environ.items() if not k.lower().startswith(
    ("kestrel__", "accounts__", "deployment__", "aspnetcore_", "connectionstrings__", "schoolretention__"))}
password = secrets.token_hex(24)
env.update(MYSQL_ROOT_PASSWORD=password, MYSQL_PWD=password, MYSQL_DATABASE="cexam")
http = build_opener(ProxyHandler({}))
api = None


def sql(statement):
    return sp.check_output(["docker","exec","-e","MYSQL_PWD",cid,"mysql","--protocol=tcp","-uroot","cexam","-Nse",statement],
                           text=True,env=env,stderr=sp.DEVNULL).strip()


def call(path, token=None, body=None, expected=200, method=None):
    headers = {"Authorization": "Bearer "+token} if token else {}
    if body is not None:
        headers["Content-Type"] = "application/json"
    req = Request(url+path, json.dumps(body).encode() if body is not None else None, headers, method=method)
    try:
        response = http.open(req,timeout=12)
    except HTTPError as error:
        response = error
    with response:
        if path=="/health" and response.code==503:
            return {"database":"starting"}
        if response.code != expected:
            raise RuntimeError(f"{path} returned {response.code}, expected {expected}")
        if response.headers.get_content_type() == "application/json":
            return json.load(response)
        return response.headers.get("X-Grade-Export-File")


def wait_for(check, label):
    for _ in range(60):
        if api and api.poll() is not None:
            raise RuntimeError("API exited")
        try:
            if check():
                return
        except (OSError,sp.CalledProcessError):
            pass
        time.sleep(.5)
    raise RuntimeError("Timed out: "+label)


def start():
    global api
    api = sp.Popen(["dotnet",dll],cwd=dll.parent,env=env,stdout=sp.DEVNULL,stderr=sp.DEVNULL)
    wait_for(lambda: call("/health")["database"]=="ok","health")


def menu(option, school_name, user=None, confirm="YES", expected=0):
    fields = [option, school_name] + ([user] if user else []) + [confirm]
    result = sp.run(["dotnet",dll,"school-console"],env=env,cwd=dll.parent,
                    input="\n".join(fields)+"\n",text=True,encoding="utf8",errors="replace",
                    capture_output=True,timeout=30)
    if result.returncode != expected:
        raise RuntimeError(f"Unexpected menu status for option {option}")
    if option=="2":
        return re.search(r"(?m)^[A-F0-9]{32}$",result.stdout).group()


def login(username):
    return call("/api/auth/login",body=dict(username=username,password="teacher123"))["token"]


def exported_exam(student, group):
    exam = call("/api/teacher/exams",teacher,dict(title="Retention",questionIds=[1],
                 classIds=[group],durationMinutes=0))["id"]
    token = student["token"]
    attempt = call(f"/api/exams/{exam}/start",token,{})["id"]
    path = f"/api/exam-attempts/{attempt}"
    call(path+"/answers",token,dict(questionId=1,revision=1,selectedOption=2))
    call(path+"/submit",token,{})
    path = f"/api/teacher/exams/{exam}"
    call(path+"/close",teacher,{})
    if sql(f"SELECT school_id FROM exams WHERE id={exam}") != str(school):
        raise RuntimeError("Published exam has wrong school")
    call(path+"/publish-grades",teacher,{})
    csv = path+"/grade-report.csv"
    call(csv,teacher,dict(recipients=["outside"]),400)
    name = call(csv,teacher,dict(recipients=["peer","peer"]))
    if not name or not name.endswith(".csv"):
        raise RuntimeError("Missing file identifier")
    return exam,name


def check_scenes(sharing, grant):
    unity = os.getenv("CEXAM_TEST_UNITY")
    if not unity:
        return
    project = Path(os.environ["CEXAM_TEST_PROJECT"]).resolve()
    if not project.is_relative_to(Path(".local").resolve()):
        raise ValueError("Use a disposable project under .local")
    for folder in ["Assets/Scripts","Assets/Scenes","Packages","ProjectSettings"]:
        for src in (Path("client")/folder).rglob("*"):
            if src.is_file() and src.read_bytes() != (project/src.relative_to("client")).read_bytes():
                raise ValueError(f"Stale scene fixture: {src}")
    if (project/"Assets/SchoolSceneCheck.cs").read_bytes()!=Path("tools/SchoolSceneCheck.cs").read_bytes():
        raise ValueError("Stale scene check")
    with socket.socket() as closed:
        closed.bind(("127.0.0.1",0))
        offline = f"http://127.0.0.1:{closed.getsockname()[1]}"
        for scene in ["SampleScene","MobileScene"]:
            call(sharing,teacher,grant,204,"PUT")
            log = project.parent/(scene+".log")
            settings = dict(os.environ,TEST_URL=url,TEST_OFFLINE=offline,TEST_SCENE=scene,
                            TEST_SHARE=sharing,TEST_TEACHER=teacher,TEST_GRANT=json.dumps(grant),
                            TEST_REVOKE=json.dumps(dict(grant,offlineDownload=False)))
            result = sp.run([unity,"-batchmode","-nographics","-projectPath",str(project),
                             "-executeMethod","ExamClientDemo.RunSchoolScene","-logFile",str(log)],
                            env=settings,timeout=420)
            if result.returncode or "SchoolScene PASS "+scene not in log.read_text(errors="replace"):
                raise RuntimeError("Check "+str(log))
            print("PASS",scene,"login, offline answers, revocation, regrant and expiry")


def check_pack(group, member, other):
    path = "/api/practice-catalog/class-pack"
    question = call("/api/teacher/questions",teacher,dict(stem="Sample",optionA="A",optionB="B",
                    optionC="C",optionD="D",correctOption=1,isPublished=True,visibility="TeacherPrivate"))
    sharing = f"/api/teacher/questions/{question['id']}/sharing"
    grant = dict(scope="Class",classId=group,studentPractice=True,offlineDownload=True)
    call(sharing,teacher,grant,204,"PUT")
    call(path,other["token"],expected=404)
    previous = 0
    for _ in range(2):
        pack = call(path,member["token"])
        data = json.loads(base64.b64decode(pack["payload"]))
        expiry = data["expiresAtUnix"]
        if (data["userId"] != member["userId"] or data["classId"] != group or
                [q["id"] for q in data["items"]] != [question["id"]] or
                abs(expiry-time.time()-604800)>10 or expiry <= previous):
            raise RuntimeError("Wrong pack contents, identity or renewal")
        if not previous:
            time.sleep(1.1)
        previous = expiry
    call(sharing,teacher,dict(grant,offlineDownload=False),204,"PUT")
    call(path,member["token"],expected=404)
    check_scenes(sharing, grant)
    print("PASS class pack isolation, seven-day renewal and online revocation")


def check_hold(exam, filename):
    if sql(f"""SELECT COUNT(*) FROM exams e JOIN exam_attempts t ON t.exam_id=e.id
               JOIN exam_answers a ON a.attempt_id=t.id WHERE e.id={exam}
               AND e.answers_expired_at IS NULL AND e.results_expired_at IS NULL
               AND t.status='Submitted' AND EXISTS (SELECT 1 FROM exam_result_changes
               WHERE exam_id=e.id AND status='Pending')""") != "1":
        raise RuntimeError("Pending review lost exam data")
    notices(exam,filename,None)


def notices(exam, filename, action):
    for user in (teacher,peer,outsider):
        rows = [r for r in call("/api/grade-export-notices",user) if r["examId"]==exam]
        actual = [(r["fileName"],r["action"]) for r in rows]
        if actual != ([(filename,action)] if user!=outsider and action else []):
            raise RuntimeError(f"Wrong notice count, file or action for exam {exam}")


cid = sp.check_output(["docker","run","--rm","-d","--tmpfs","/var/lib/mysql:rw,size=1g",
    "-e","MYSQL_ROOT_PASSWORD","-e","MYSQL_ROOT_HOST=%","-e","MYSQL_DATABASE",
    "-p","127.0.0.1::3306","mysql:8.4.9"],env=env,text=True).strip()
try:
    db = sp.check_output(["docker","port",cid,"3306"],text=True).strip().split(":")[-1]
    with socket.socket() as sock:
        sock.bind(("127.0.0.1",0))
        url = f"http://127.0.0.1:{sock.getsockname()[1]}"
    with tempfile.TemporaryDirectory() as scratch:
        env.update(Deployment__Mode="Local",Accounts__LocalOutbox=scratch,ASPNETCORE_URLS=url,
                   ConnectionStrings__Default=f"Server=127.0.0.1;Port={db};Database=cexam;User=root;Password={password}")
        wait_for(lambda:sql("SELECT 1")=="1","mysql")
        start()
        teacher = login("teacher")
        menu("1","Cancelled",confirm="NO")
        if sql("SELECT COUNT(*) FROM schools WHERE name='Cancelled'")!="0":
            raise RuntimeError("Cancelled operation changed data")
        for name,scope in [("peer","Test School"),("outside","Other School")]:
            menu("1",scope)
            credentials = dict(username=name,password="teacher123")
            call("/api/auth/register",body=credentials)
            token = login(name)
            code = menu("2",scope,name)
            call("/api/teacher-school/redeem",token,dict(inviteCode=code))
        school = int(sql("SELECT id FROM schools WHERE name='Test School'"))
        peer,outsider = login("peer"),login("outside")
        preview = "/api/teacher/school-roster/preview"
        sample = dict(csv="studentNumber,studentName,administrativeClass\n01,Synthetic,Group A",mode="import")
        call(preview,peer,sample,403)
        menu("3","Other School","peer",expected=1)
        menu("3","Test School","peer")
        call(preview,peer,sample)
        menu("4","Test School","peer")
        call(preview,peer,sample,403)
        print("PASS cancellation, school activation, invitation, roster grant and revocation")
        creds = dict(username="removetest",password="Synthetic123!")
        call("/api/auth/register",body=creds)
        deleted = call("/api/auth/login",body=creds)
        call("/api/auth/register",body=dict(username="publisher",password="teacher123"))
        call("/api/teacher-school/redeem",login("publisher"),
             dict(inviteCode=menu("2","Test School","publisher")))
        teacher = login("publisher")
        for user,scope in [("peer",school),("outside",int(sql("SELECT id FROM schools WHERE name='Other School'")))]:
            sp.run(["dotnet",dll,"operations-admin","grant-reviewer",str(scope),user],
                   env=env,cwd=dll.parent,check=True,stdout=sp.DEVNULL,timeout=30)
        menu("3","Test School","publisher")
        sample["csv"] += "\n02,Example,Group B"
        sample["review"] = call(preview,teacher,sample)["review"]
        rows = call("/api/teacher/school-roster/commit",teacher,sample)["rows"]
        student = call("/api/auth/login",body=dict(username="student",password="student123"))
        groups = []
        for row,user,session in zip(rows,["removetest","student"],[deleted,student],strict=True):
            call("/api/student/school-identity/confirm",session["token"],
                 dict(studentNumber=row["studentNumber"],activationCode=row["activationCode"]))
            group = call("/api/teacher/classes",teacher,dict(name="Group "+user))["id"]
            if call(f"/api/teacher/classes/{group}/members",teacher,dict(usernames=[user]))["added"] != 1:
                raise RuntimeError("Class assignment failed")
            groups.append(group)
        check_pack(groups[1],student,deleted)
        first = exported_exam(deleted,groups[0])
        held = exported_exam(student,groups[1])
        second = exported_exam(student,groups[1])
        change = call(f"/api/teacher/exams/{held[0]}/void",teacher,dict(reason="Check",publicNote="Review"))
        review = f"/api/exam-result-reviews/{change['id']}"
        call(review,outsider,dict(approve=True),404)
        print("PASS school assignment, class publication and cross-school review refusal")
        notices(*first,None)
        notices(*second,None)
        call("/api/auth/deletion-request",deleted["token"],dict(password=creds["password"]),202)
        rid = sql("SELECT id FROM account_deletion_requests")
        sp.run(["dotnet",dll,"operations-admin","deletion-approve",rid,"--apply"],env=env,
               cwd=dll.parent,check=True,stdout=sp.DEVNULL,timeout=30)
        wait_for(lambda:sql("SELECT COUNT(*) FROM grade_export_notices")=="2","Remove notices")
        notices(*first,"Remove")
        notices(*second,None)
        print("PASS same school, deduplication, cross-school refusal and deletion isolation")
        api.terminate()
        api.wait()
        sql(f"UPDATE exams SET grades_published_at=UTC_TIMESTAMP()-INTERVAL 91 DAY WHERE id IN ({held[0]},{second[0]})")
        env["SchoolRetention__SchoolIds__0"] = str(school)
        start()
        wait_for(lambda:sql(f"SELECT answers_expired_at IS NOT NULL FROM exams WHERE id={second[0]}")=="1","answer expiry")
        if (sql(f"SELECT COUNT(*) FROM exam_attempts WHERE exam_id={second[0]}")!="1" or
                sql(f"SELECT COUNT(*) FROM exam_answers a JOIN exam_attempts t ON t.id=a.attempt_id WHERE t.exam_id={second[0]}")!="0"):
            raise RuntimeError("90-day retention boundary failed")
        notices(*second,None)
        check_hold(*held)
        print("PASS expired answers, retained attempt and no premature CSV expiry")
        api.terminate()
        api.wait()
        sql(f"UPDATE exams SET grades_published_at=UTC_TIMESTAMP()-INTERVAL 366 DAY WHERE id IN ({held[0]},{second[0]})")
        start()
        wait_for(lambda:sql(f"SELECT results_expired_at IS NOT NULL FROM exams WHERE id={second[0]}")=="1","expiry")
        notices(*first,"Remove")
        notices(*second,"Expire")
        if sql(f"SELECT COUNT(*) FROM exam_attempts WHERE exam_id={second[0]}")!="0":
            raise RuntimeError("Expired attempt retained")
        check_hold(*held)
        print("PASS expiry and recipient isolation")
        call(review,peer,dict(approve=False))
        for _ in range(2):
            api.terminate()
            api.wait()
            start()
            wait_for(lambda:sql(f"SELECT results_expired_at IS NOT NULL FROM exams WHERE id={held[0]}")=="1","released")
            notices(*held,"Expire")
            notices(*second,"Expire")
            if sql(f"SELECT COUNT(*) FROM exam_attempts WHERE exam_id={held[0]}")!="0":
                raise RuntimeError("Released attempt retained")
        print("PASS pending review at both deadlines, release and repeat cleanup")
finally:
    if api and api.poll() is None:
        api.terminate()
        api.wait()
    sp.run(["docker","stop",cid],check=True,stdout=sp.DEVNULL)
