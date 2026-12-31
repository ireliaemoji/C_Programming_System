"""Isolated mixed exam. Default requires Docker. --native-check is partial only."""
import argparse
import json
import math
import os
import secrets
import socket
import subprocess as sp
import tempfile
import time
from collections import Counter, defaultdict
from concurrent.futures import ThreadPoolExecutor
from contextlib import closing, contextmanager
from http.client import HTTPConnection
from pathlib import Path
from threading import Barrier, Lock
from urllib.error import HTTPError

DLL = Path(__file__).resolve().parents[1] / "server/CExam.Api/bin/Release/net10.0/CExam.Api.dll"


def check(condition, message):
    if not condition:
        raise RuntimeError(message)


def port():
    with socket.socket() as sock:
        sock.bind(("127.0.0.1", 0))
        return sock.getsockname()[1]


def ready(process, probe, label):
    for _ in range(120):
        if process and process.poll() is not None:
            raise RuntimeError(f"{label} exited with {process.returncode}")
        try:
            if probe():
                return
        except (sp.CalledProcessError, OSError):
            pass
        time.sleep(.5)
    raise RuntimeError(f"{label} startup timed out")


@contextmanager
def database(native, scratch, env):
    password = secrets.token_hex(24)
    env.update(MYSQL_PWD=password, MYSQL_ROOT_PASSWORD=password, MYSQL_DATABASE="cexam")
    if native:
        db = str(port())
        command = ["mysqld", "--no-defaults", f"--datadir={scratch / 'data'}"]
        sp.run(command + ["--initialize-insecure"], check=True, timeout=90)
        init = scratch / "init.sql"
        init.write_text(f"ALTER USER 'root'@'localhost' IDENTIFIED BY '{password}';\n"
                        "CREATE DATABASE cexam;\n", encoding="ascii")
        process = sp.Popen(command + ["--bind-address=127.0.0.1", "--mysqlx=OFF",
                                      "--port=" + db, f"--init-file={init}"])
        options = ["--no-defaults", "--protocol=tcp", "-h127.0.0.1", "-P" + db, "-uroot"]
        client = ["mysql"] + options
    else:
        cid = sp.check_output(["docker", "run", "--rm", "-d", "--tmpfs", "/var/lib/mysql:rw,size=1g",
                               "-e", "MYSQL_ROOT_PASSWORD", "-e", "MYSQL_ROOT_HOST=%", "-e", "MYSQL_DATABASE",
                               "-p", "127.0.0.1::3306", "mysql:8.4.9"], text=True, env=env).strip()
        process = None
        client = ["docker", "exec", "-e", "MYSQL_PWD", cid, "mysql", "--protocol=tcp", "-uroot"]

    def sql(statement):
        return sp.check_output(client + ["cexam", "-Nse", statement], text=True,
                               stderr=sp.DEVNULL, env=env, timeout=15).strip()

    try:
        if not native:
            db = sp.check_output(["docker", "port", cid, "3306"], text=True).strip().split(":")[-1]
        ready(process, lambda: sql("SELECT 1") == "1", "MySQL")
        env["ConnectionStrings__Default"] = f"Server=127.0.0.1;Port={db};Database=cexam;User=root;Password={password}"
        print("MySQL", sql("SELECT VERSION()"))
        yield sql, None if native else cid
    finally:
        if native:
            try:
                if process.poll() is None:
                    sp.run(["mysqladmin"] + options + ["shutdown"], env=env, timeout=30, check=True)
                    process.wait(timeout=15)
            finally:
                if process.poll() is None:
                    process.kill()
                    process.wait()
        else:
            sp.run(["docker", "rm", "-f", cid], check=True, stdout=sp.DEVNULL)


class Api:
    def __init__(self):
        self.port = port()
        self.url = f"http://127.0.0.1:{self.port}"
        self.samples = defaultdict(list)
        self.lock = Lock()

    def call(self, path, token=None, body=None, stage=None, expected=200):
        headers = {"Content-Type": "application/json"}
        if token:
            headers["Authorization"] = "Bearer " + token
        connection = HTTPConnection("127.0.0.1", self.port, timeout=30)
        start = time.monotonic()
        status = "transport"
        try:
            connection.request("GET" if body is None else "POST", path,
                               None if body is None else json.dumps(body).encode(), headers)
            with connection.getresponse() as response:
                data = response.read()
                status = response.code
                if status != expected:
                    raise HTTPError(path, status, f"expected {expected} on {path}", {}, None)
                return json.loads(data) if data else None
        except TimeoutError:
            status = "timeout"
            raise
        finally:
            connection.close()
            if stage:
                with self.lock:
                    self.samples[stage].append((status, (time.monotonic() - start) * 1000))

    def report(self):
        for stage, samples in self.samples.items():
            times = sorted(ms for _, ms in samples)
            print(stage, dict(Counter(code for code, _ in samples)),
                  "p95_ms=%.1f max_ms=%.1f" % (times[math.ceil(.95 * len(times)) - 1], times[-1]))


def wave(n, action):
    gate = Barrier(n, timeout=30)

    def worker(i):
        gate.wait()
        return action(i)

    with ThreadPoolExecutor(n) as pool:
        return list(pool.map(worker, range(n)))


def answers(i, revision):
    choice = 1 + (i % 2)
    blank = "42" if i % 4 < 2 else str(100 + i)
    expression = ["n*2", "n", "4"][i % 3]
    if revision == 1:
        choice, blank, expression = 3, "draft", "0"
    source = (f"/* student {i} */\n#include <stdio.h>\n"
              'int main(void){int n; if(scanf("%d",&n)!=1) return 1; '
              f'printf("%d\\n", {expression}); return 0;}}')
    return [dict(selectedOption=choice), dict(answerText=blank), dict(answerText=source)]


def scores(i):
    return [3 if i % 2 == 0 else 0, 5 if i % 4 < 2 else 0, [10, 0, 5][i % 3]]


def exam(api, sql, teacher, n, mode):
    print("Exam", mode, n)
    api.samples.clear()
    call = api.call
    names = [f"learner{i}" for i in range(n)]
    students = wave(n, lambda i: call("/api/auth/login", body=dict(
        username=names[i], password="student123"), stage="login"))
    check([s["username"] for s in students] == names, "Login identity mismatch")
    tokens = [s["token"] for s in students]

    def question(stem, points, **fields):
        return call("/api/teacher/questions", teacher, dict(stem=stem, points=points, isPublished=True,
                                                            visibility="TeacherPrivate", **fields))["id"]

    cases = [dict(input="2\n", expectedOutput="4\n"), dict(input="7\n", expectedOutput="14\n")]
    manual = mode == "manual"
    qids = [
        question("2 + 2", 3, optionA="4", optionB="5", optionC="6", optionD="7", correctOption=1),
        question("6 * 7", 5, questionType="FillBlank", definition=dict(acceptedAnswers=["42"])),
        question("Double the input integer", 10, questionType="Program",
                 definition=dict(scoringMode="Manual" if manual else "Automatic",
                                 testCases=[] if manual else cases))]
    eid = call("/api/teacher/exams", teacher, dict(title="Mixed " + mode, questionIds=qids,
               studentIds=[s["userId"] for s in students], durationMinutes=0))["id"]
    path = f"/api/teacher/exams/{eid}/"
    attempts = wave(n, lambda i: call(f"/api/exams/{eid}/start", tokens[i], {}, "start")["id"])
    check(len(set(attempts)) == n, "Shared attempt")

    def save(i):
        prefix = f"/api/exam-attempts/{attempts[i]}/"
        for revision in (1, 2):
            for qid, value in zip(qids, answers(i, revision)):
                call(prefix + "answers", tokens[i], dict(questionId=qid, revision=revision, **value), "save")
        rows = call(prefix + "questions", tokens[i], stage="readback")
        check(len(rows) == 3, "Missing questions")
        by_id = {row["id"]: row for row in rows}
        for qid, value in zip(qids, answers(i, 2)):
            row = by_id[qid]
            check(row["revision"] == 2 and value.items() <= row.items(), f"Draft mismatch {i}")

    wave(n, save)
    start = time.monotonic()
    wave(n, lambda i: call(f"/api/exam-attempts/{attempts[i]}/submit", tokens[i], {}, "submit"))
    pending = ("SELECT COUNT(*) FROM exam_answers a JOIN exam_attempts t ON a.attempt_id=t.id "
               f"WHERE t.exam_id={eid} AND t.status='Submitted' AND a.judge_status='Pending'")
    peak = int(sql(pending))
    call(path + "close", teacher, {})
    if mode == "automatic":
        remaining = peak
        last_report = start
        while remaining:
            check(time.monotonic() - start < 900, f"Judge timeout, {remaining} pending")
            time.sleep(1)
            remaining = int(sql(pending))
            if time.monotonic() - last_report >= 30:
                last_report = time.monotonic()
                print("judge elapsed_s", round(last_report - start, 1), "pending", remaining)
        print("observed_pending_peak", peak, "submit_to_drained_s", round(time.monotonic() - start, 2))
        print("Judge counts:", sql(
            "SELECT a.judge_status, COUNT(*) FROM exam_answers a JOIN exam_attempts t ON a.attempt_id=t.id "
            f"WHERE t.exam_id={eid} AND a.question_id={qids[2]} GROUP BY a.judge_status"))
    elif mode == "pending":
        check(peak == n, "Missing queued jobs")
        call(path + "publish-grades", teacher, {}, expected=409)
        print("Pending", peak, "early publication blocked (409)")

    def review(i, rows):
        check(len(rows) == 3, "Review row count")
        by_id = {row["questionId"]: row for row in rows}
        for qid, value, points in zip(qids, answers(i, 2), scores(i)):
            row = by_id[qid]
            check(value.items() <= row.items(), f"Submitted answer mismatch {i}")
            if qid == qids[2] and mode == "pending":
                check(row["judgeStatus"] == "Pending" and row["gradingPending"], "Not pending")
            else:
                check(row["points"] == points and not row["gradingPending"],
                      f"Score mismatch index={i} question={qid} type={row['questionType']} "
                      f"expected={points} actual={row['points']} pending={row['gradingPending']} "
                      f"judge={row.get('judgeStatus')} cases={row.get('testResults')}")
        program = by_id[qids[2]]
        if mode == "automatic":
            check(program["judgeStatus"] == ["Accepted", "WrongAnswer", "Partial"][i % 3]
                  and program["automaticPoints"] == scores(i)[2], f"Judge mismatch {i}: {program['judgeStatus']}")
        elif manual:
            check(program["manuallyGraded"], "Missing teacher grade")

    for i, attempt in enumerate(attempts):
        endpoint = f"/api/teacher/attempts/{attempt}/answers"
        if manual:
            call(f"{endpoint}/{qids[2]}/grade", teacher, dict(points=scores(i)[2]))
        review(i, call(endpoint, teacher))
    if mode == "pending":
        print("PASS queue only, no compilation or publication")
        return
    call(path + "publish-grades", teacher, {})
    report = call(path + "grade-report", teacher)
    expected = {name: sum(scores(i)) for i, name in enumerate(names)}
    check(report["publishedCount"] == len(report["rows"]) == n and
          {r["studentUsername"]: r["score"] for r in report["rows"]} == expected, "Report mismatch")
    for i, attempt in enumerate(attempts):
        grades = call("/api/grades", tokens[i])
        check(len(grades) == 1 and grades[0]["attemptId"] == attempt and
              grades[0]["totalScore"] == expected[names[i]], f"Student grade mismatch {i}")
        review(i, call(f"/api/grades/{attempt}/answers", tokens[i]))
    print("PASS", mode, "published", n, "score sum", sum(expected.values()))


@contextmanager
def running_api(api, env):
    process = sp.Popen(["dotnet", DLL], cwd=DLL.parent, env=env, stdout=sp.DEVNULL)
    try:
        ready(process, lambda: api.call("/health")["database"] == "ok", "API")
        yield process
    finally:
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=15)


@contextmanager
def stalled_judge(api, env):
    # A silent Docker endpoint for this child process only. No real engine is stopped.
    with socket.socket() as stalled:
        stalled.bind(("127.0.0.1", 0))
        stalled.listen(8)
        stalled.settimeout(12)
        fault = {k: v for k, v in env.items() if k.upper() not in
                 ("DOCKER_CONTEXT", "DOCKER_TLS_VERIFY", "DOCKER_CERT_PATH")}
        fault["DOCKER_HOST"] = f"tcp://127.0.0.1:{stalled.getsockname()[1]}"
        with running_api(api, fault) as process:
            yield process, stalled


def recovery(api, env, sql, cid):
    call = api.call
    with stalled_judge(api, env) as (process, stalled):
        teacher = call("/api/auth/login", body=dict(username="teacher", password="teacher123"))["token"]
        student = call("/api/auth/login", body=dict(username="student", password="student123"))
        token = student["token"]
        qid = call("/api/teacher/questions", teacher, dict(
            stem="Double input", points=10, isPublished=True, visibility="TeacherPrivate",
            questionType="Program", definition=dict(scoringMode="Automatic",
                testCases=[dict(input="7\n", expectedOutput="14\n")])))["id"]
        eid = call("/api/teacher/exams", teacher, dict(title="Recovery", questionIds=[qid],
                   studentIds=[student["userId"]], durationMinutes=0))["id"]
        path = f"/api/teacher/exams/{eid}/"
        aid = call(f"/api/exams/{eid}/start", token, {})["id"]
        attempt = f"/api/exam-attempts/{aid}/"
        review = f"/api/teacher/attempts/{aid}/answers"
        audit = f"{review}/{qid}/rejudges"
        source = answers(0, 2)[2]["answerText"]
        call(attempt + "answers", token, dict(questionId=qid, answerText=source, revision=1))
        call(attempt + "submit", token, {})
        call(path + "close", teacher, {})
        started = time.monotonic()
        with stalled.accept()[0]:
            call(path + "publish-grades", teacher, {}, expected=409)
            ready(process, lambda: call(review, teacher)[0]["judgeStatus"] != "Pending", "judge timeout")
        elapsed = time.monotonic() - started
        row = call(review, teacher)[0]
        check(elapsed >= 19 and row["judgeStatus"] == "SystemError" and row["gradingPending"]
              and row["automaticPoints"] is None, "Expected infrastructure timeout")
        call(path + "publish-grades", teacher, {}, expected=409)
        check(not call("/api/grades", token), "Unresolved grade exposed")
        print("PASS timeout_s", round(elapsed, 2), "SystemError, pending/error publication blocked")
    with running_api(api, env) as process:
        check(call("/health/judge")["status"] == "ready", "Docker not restored")
        started = time.monotonic()
        call(audit, teacher, dict(reason="Recovered Docker"), expected=202)
        ready(process, lambda: call(review, teacher)[0]["judgeStatus"] != "Pending", "rejudge")
        rows = call(audit, teacher)
        check(len(rows) == 1 and rows[0]["previousStatus"] == "SystemError"
              and rows[0]["nextStatus"] == "Accepted" and rows[0]["nextPoints"] == 10
              and rows[0]["completedAt"] and rows[0]["reason"] == "Recovered Docker", "Audit mismatch")
        call(path + "publish-grades", teacher, {})
        call(audit, teacher, dict(reason="Too late"), expected=409)
        grades = call("/api/grades", token)
        check(len(grades) == 1 and grades[0]["attemptId"] == aid and grades[0]["totalScore"] == 10
              and call(path + "grade-report", teacher)["rows"][0]["score"] == 10
              and call(review, teacher)[0]["answerText"] == source, "Restored grade mismatch")
        print("PASS rejudge_to_verified_s", round(time.monotonic() - started, 2), "audit=1 score=10")
    interruption(api, env, sql, cid, teacher, student, qid, source)


def interruption(api, env, sql, cid, teacher, student, qid, source):
    call = api.call
    token = student["token"]
    # Short DB timeouts are confined to this drill. Avoid testing a cached connection.
    local = dict(env)
    local["ConnectionStrings__Default"] += ";Pooling=false;Connection Timeout=2;Default Command Timeout=2"
    with running_api(api, local) as process:
        eid = call("/api/teacher/exams", teacher, dict(title="Interrupted", questionIds=[qid],
                   studentIds=[student["userId"]], durationMinutes=0))["id"]
        path = f"/api/teacher/exams/{eid}/"
        aid = call(f"/api/exams/{eid}/start", token, {})["id"]
        attempt = f"/api/exam-attempts/{aid}/"
        review = f"/api/teacher/attempts/{aid}/answers"
        draft = dict(questionId=qid, revision=1, answerText=answers(0, 1)[2]["answerText"])
        final = dict(questionId=qid, revision=2, answerText=source)
        call(attempt + "answers", token, draft)

        # Close a real HTTP connection halfway through the second request body.
        body = json.dumps(final).encode()
        with closing(HTTPConnection("127.0.0.1", api.port, timeout=5)) as conn:
            conn.putrequest("POST", attempt + "answers")
            conn.putheader("Authorization", "Bearer " + token)
            conn.putheader("Content-Type", "application/json")
            conn.putheader("Content-Length", str(len(body)))
            conn.endheaders(body[:len(body) // 2])
        row = call(attempt + "questions", token)[0]
        check(row["revision"] == 1 and draft["answerText"] == row["answerText"],
              "Partial upload overwrote confirmed draft")

        sp.run(["docker", "pause", cid], check=True, stdout=sp.DEVNULL, timeout=15)
        try:
            check(call("/health", expected=503)["database"] == "unavailable", "DB failure not visible")
        finally:
            sp.run(["docker", "unpause", cid], check=True, stdout=sp.DEVNULL, timeout=15)
        started = time.monotonic()
        ready(process, lambda: call("/health")["database"] == "ok", "database recovery")
        print("PASS database 503->200 recovery_s", round(time.monotonic() - started, 2))

    started = time.monotonic()
    with stalled_judge(api, env) as (process, stalled):
        row = call(attempt + "questions", token)[0]
        check(row["revision"] == 1 and row["answerText"] == draft["answerText"], "Draft lost on restart")
        print("PASS API restart_to_read_s", round(time.monotonic() - started, 2))
        call(attempt + "answers", token, final)
        call(attempt + "answers", token, final)
        call(attempt + "answers", token, draft, expected=409)
        call(path + "close", teacher, {})
        call(attempt + "answers", token, dict(draft, revision=3), expected=404)
        key = f"attempt_id={aid} AND question_id={qid}"
        lease = ("SELECT TIMESTAMPDIFF(SECOND,UTC_TIMESTAMP(6),judge_lease_until) FROM exam_answers "
                 f"WHERE {key} AND judge_status='Pending'")
        with stalled.accept()[0]:
            remaining = int(sql(lease))
            check(570 <= remaining <= 600, "Unexpected lease duration")
            process.kill()
            process.wait(timeout=10)
        print("PASS interrupted upload, retry, cutoff, worker killed with lease_s", remaining)

    with running_api(api, env) as process:
        time.sleep(3)
        check(0 < int(sql(lease)) < remaining, "Job reclaimed before lease expiry")
        call(path + "publish-grades", teacher, {}, expected=409)
        # Advance only the synthetic row to the expiry boundary, never the system clock.
        started = time.monotonic()
        sql(f"UPDATE exam_answers SET judge_lease_until=UTC_TIMESTAMP(6) WHERE {key}")
        ready(process, lambda: call(review, teacher)[0]["judgeStatus"] != "Pending", "lease recovery")
        row = call(review, teacher)[0]
        check(row["judgeStatus"] == "Accepted" and row["answerText"] == source
              and row["points"] == 10 and not row["gradingPending"], "Final answer mismatch")
        check(sql(f"SELECT COUNT(*) FROM exam_answers WHERE {key} AND revision=2 "
                  "AND judge_lease IS NULL AND judge_lease_until IS NULL") == "1", "Lease not cleared")
        call(path + "publish-grades", teacher, {})
        check([g["totalScore"] for g in call("/api/grades", token) if g["attemptId"] == aid] == [10]
              and call(path + "grade-report", teacher)["rows"][0]["score"] == 10, "Duplicate/lost score")
        print("PASS forced_expiry_to_verified_s", round(time.monotonic() - started, 2), "score=10")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--students", type=int, choices=[30, 60, 100])
    parser.add_argument("--parallelism", type=int, choices=range(1, 9), default=1,
                        help="Docker judge workers in the isolated load test (default 1)")
    modes = parser.add_mutually_exclusive_group()
    modes.add_argument("--native-check", action="store_true", help="Local MySQL, no C execution")
    modes.add_argument("--recovery", action="store_true", help="Isolated fault drills, no load test")
    args = parser.parse_args()
    if args.recovery and args.students is not None:
        parser.error("--recovery uses one synthetic student, omit --students")
    if (args.recovery or args.native_check) and args.parallelism != 1:
        parser.error("--parallelism applies only to automatic load tests")
    args.students = args.students or 30
    if args.native_check and args.students != 30:
        parser.error("--native-check runs two 30-student exams only")
    check(DLL.is_file(), "Build Release first")
    if not args.native_check:
        try:
            sp.run(["docker", "version", "--format", "{{.Server.Version}}"], check=True, timeout=12)
        except (OSError, sp.CalledProcessError, sp.TimeoutExpired):
            parser.exit(1, "Docker engine unavailable. Full mixed exam blocked.\n")
    env = {k: v for k, v in os.environ.items() if not k.lower().startswith(
        ("kestrel__", "accounts__", "deployment__", "aspnetcore_", "connectionstrings__",
         "schoolretention__", "judge__", "mysql_"))}
    api = Api()
    with tempfile.TemporaryDirectory() as scratch, database(args.native_check, Path(scratch), env) as (sql, cid):
        env.update(Deployment__Mode="Local", Accounts__LocalOutbox=scratch, ASPNETCORE_URLS=api.url,
                   Judge__Enabled=str(not args.native_check), Judge__Parallelism=str(args.parallelism))
        if args.recovery:
            recovery(api, env, sql, cid)
            print("PASS recovery drills")
            return
        with running_api(api, env):
            if not args.native_check:
                print("judge parallelism", args.parallelism)
                check(api.call("/health/judge")["status"] == "ready", "Judge unavailable")
            teacher = api.call("/api/auth/login", body=dict(username="teacher", password="teacher123"))["token"]
            print("migration", sql("SELECT MAX(version) FROM schema_migrations"))
            sql(";".join(f"INSERT INTO app_users(username,password_hash,role) "
                         f"SELECT 'learner{i}',password_hash,role FROM app_users WHERE username='student'"
                         for i in range(args.students)))
            for mode in (["pending", "manual"] if args.native_check else ["automatic"]):
                try:
                    exam(api, sql, teacher, args.students, mode)
                finally:
                    api.report()
    print("PARTIAL ONLY: Docker judge untested" if args.native_check else "PASS full mixed exam")


if __name__ == "__main__":
    main()
