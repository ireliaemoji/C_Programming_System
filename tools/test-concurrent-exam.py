"""Eight synthetic students submit together against an isolated loopback fixture."""
import json
import secrets
import sys
from concurrent.futures import ThreadPoolExecutor
from threading import Barrier
from urllib.request import ProxyHandler, Request, build_opener

port = int(sys.argv[1])
base = f"http://127.0.0.1:{port}/api/"


def call(path, token=None, body=None):
    req = Request(base + path, headers={"Content-Type": "application/json"})
    if token:
        req.add_header("Authorization", "Bearer " + token)
    if body is not None:
        req.data = json.dumps(body).encode()
    with build_opener(ProxyHandler({})).open(req, timeout=15) as response:
        data = response.read()
        return json.loads(data) if data else None


teacher = call("auth/login", body=dict(username="teacher", password="teacher123"))["token"]
students = []
expected = {}
for i in range(8):
    name = "parallel" + secrets.token_hex(5)
    credentials = dict(username=name, password="Fixture" + secrets.token_hex(8) + "1!")
    call("auth/register", body=credentials)
    students.append(call("auth/login", body=credentials))
    expected[name] = 7 if i % 2 == 0 else 0

qid = call("teacher/questions", teacher, dict(
    stem="Parallel fixture", optionA="A", optionB="B", optionC="C", optionD="D",
    correctOption=1, points=7, isPublished=True, visibility="TeacherPrivate"))["id"]
exam = call("teacher/exams", teacher, dict(
    title="Concurrent submission", questionIds=[qid], durationMinutes=0,
    studentIds=[s["userId"] for s in students]))["id"]
ready = Barrier(len(students), timeout=30)


def submit(student):
    token = student["token"]
    attempt = call(f"exams/{exam}/start", token, {})["id"]
    path = f"exam-attempts/{attempt}/"
    choice = 1 if expected[student["username"]] else 2
    call(path + "answers", token, dict(questionId=qid, revision=1, selectedOption=choice))
    ready.wait()
    call(path + "submit", token, {})
    return attempt


with ThreadPoolExecutor(len(students)) as pool:
    attempts = list(pool.map(submit, students))
if len(set(attempts)) != len(students):
    raise RuntimeError("Shared attempt detected")
path = f"teacher/exams/{exam}/"
call(path + "close", teacher, {})
call(path + "publish-grades", teacher, {})
report = call(path + "grade-report", teacher)
rows = report["rows"]
if len(rows) != len(students) or {r["studentUsername"]: r["score"] for r in rows} != expected:
    raise RuntimeError("Teacher report mismatch")
for student, attempt in zip(students, attempts):
    grades = call("grades", student["token"])
    if (len(grades) != 1 or grades[0]["attemptId"] != attempt
            or grades[0]["totalScore"] != expected[student["username"]]):
        raise RuntimeError("Student grade mismatch")
print("PASS eight concurrent submissions, teacher report and individual grades")
