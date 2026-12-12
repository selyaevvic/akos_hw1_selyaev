"""Verify the three published HTTP entry points with independent temporary data."""

import io
import json
import os
import socket
import subprocess
import tempfile
import time
import uuid
import zipfile
from concurrent.futures import ThreadPoolExecutor
from contextlib import ExitStack
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen


ROOT = Path(__file__).resolve().parents[2]
DOTNET = os.environ.get("VYSHBUILD_DOTNET", "dotnet")


def available_port(stack):
    reservation = stack.enter_context(socket.socket())
    reservation.bind(("127.0.0.1", 0))
    return reservation


def call(base, path, method="GET", body=None, headers=None, raw=False):
    request = Request(base + path, data=body, headers=headers or {}, method=method)
    try:
        response = urlopen(request, timeout=20)
    except HTTPError as error:
        response = error
    with response:
        payload = response.read()
        return response.status, payload if raw else json.loads(payload)


def zip_bytes(entries):
    archive_bytes = io.BytesIO()
    with zipfile.ZipFile(archive_bytes, "w", compression=zipfile.ZIP_DEFLATED) as archive:
        for name, body in entries.items():
            archive.writestr(name, body)
    return archive_bytes.getvalue()


def run(state):
    with ExitStack() as reservations:
        urls = {
            service: f"http://127.0.0.1:{available_port(reservations).getsockname()[1]}"
            for service in ("Store", "Analysis", "Gateway")
        }
    active = {}

    def start(service):
        project = ROOT / "src" / f"VyshBuild.{service}"
        binary = project / "bin/Release/net8.0" / f"VyshBuild.{service}.dll"
        environment = dict(
            os.environ,
            Services__Store=urls["Store"],
            Services__Analyze=urls["Analysis"],
            DataDirectory=str(state / service),
            ASPNETCORE_ENVIRONMENT="Production",
        )
        with (state / f"{service}.log").open("ab") as log:
            process = subprocess.Popen(
                [DOTNET, str(binary), "--urls", urls[service], "--contentRoot", str(project)],
                env=environment, stdout=log, stderr=log,
            )
        active[service] = process
        deadline = time.monotonic() + 10
        while process.poll() is None and time.monotonic() < deadline:
            try:
                if call(urls[service], "/health")[0] == 200:
                    return
            except URLError:
                time.sleep(0.1)
        raise RuntimeError(f"{service} failed to start")

    def stop(service):
        process = active.pop(service)
        if process.poll() is None:
            process.terminate()
            process.wait(timeout=10)

    def api(path, *args, **kwargs):
        return call(urls["Gateway"], path, *args, **kwargs)

    def upload(filename, file, assignment="HW-3"):
        boundary = uuid.uuid4().hex
        body = (
            f'--{boundary}\r\nContent-Disposition: form-data; name="student"\r\n\r\nСтудент\r\n'
            f'--{boundary}\r\nContent-Disposition: form-data; name="assignmentId"\r\n\r\n{assignment}\r\n'
            f'--{boundary}\r\nContent-Disposition: form-data; name="file"; filename="{filename}"\r\n'
            "Content-Type: application/octet-stream\r\n\r\n"
        ).encode() + file + f"\r\n--{boundary}--\r\n".encode()
        return api("/submissions", "POST", body, {"Content-Type": f"multipart/form-data; boundary={boundary}"})

    try:
        for service in urls:
            start(service)
        status, page = api("/", raw=True)
        assert status == 200 and "Отчёты по заданию".encode() in page
        assert api("/app.js", raw=True)[0] == 200
        assert api("/assignments/empty/reports")[1]["total"] == 0
        assert api("/submissions", "POST", b"{}", {"Content-Type": "application/json"})[0] == 415
        assert upload("invalid.cs", b"x", assignment="bad/id")[0] == 400
        assert upload("too-large.cs", b"x" * (10 * 1024 * 1024 + 1))[0] == 413
        assert upload("max-size.cs", b"x" * (10 * 1024 * 1024), assignment="limit")[0] == 201
        print("Static page, validation and upload size limits passed")

        source = b'Console.WriteLine("OK");'
        status, first = upload("Пример.cs", source)
        assert status == 201 and first["successful"], (status, first)
        assert first["submission"]["student"] == "Студент"
        assert first["submission"]["fileName"] == "Пример.cs", first
        sid = first["submission"]["id"]
        assert api(f"/submissions/{sid}")[1]["assignmentId"] == "hw-3"
        assert api(f"/submissions/{sid}/artifact", raw=True) == (200, source)
        assert api(f"/submissions/{sid}/report") == (200, first["report"])
        print("Submission, Unicode metadata, download and report passed")

        project = {"src/App.csproj": '<Project Sdk="Microsoft.NET.Sdk"/>', "src/Program.cs": "class Demo {}"}
        assert upload("valid.zip", zip_bytes(project))[1]["status"] == "passed"
        for name, data in [
            ("empty.cs", b""),
            ("invalid.cs", b"\xff"),
            ("invalid.zip", b"not a zip"),
            ("readme.zip", zip_bytes({"README.md": "no source"})),
            ("bad-xml.zip", zip_bytes({**project, "src/App.csproj": "<Project/> <extra/>"})),
            ("unsafe.zip", zip_bytes({**project, "../missing.cs": "class Demo {}"})),
        ]:
            status, failed = upload(name, data)
            assert status == 201 and failed["status"] == "failed", (name, status, failed)
        print("Structural ZIP checks and failed reports passed")

        stop("Analysis")
        status, failure = upload("recover.cs", source)
        assert status == 502 and failure["dependency"] == "Analyze" and failure["retryUrl"], (status, failure)
        assert api(failure["submissionUrl"])[0] == 200
        assert api("/assignments/hw-3/reports")[0] == 502
        start("Analysis")
        summary = api("/assignments/HW-3/reports")[1]
        assert (summary["total"], summary["passed"], summary["failed"], summary["pending"]) == (9, 2, 6, 1)
        with ThreadPoolExecutor(max_workers=10) as pool:
            retries = [pool.submit(api, failure["retryUrl"], "POST") for _ in range(10)]
            attempts = [retry.result() for retry in retries]
        assert all(result == attempts[0] for result in attempts), attempts
        assert attempts[0][0] == 200 and attempts[0][1]["successful"]
        assert api("/assignments/hw-3/reports")[1]["pending"] == 0
        print("Analyze outage, pending summary and ten concurrent retries passed")

        stop("Store")
        status, error = upload("outage.cs", source)
        assert status == 502 and error["dependency"] == "Store" and "retryUrl" not in error
        assert api("/assignments/hw-3/reports")[0] == 502
        assert api(f"/submissions/{sid}/report")[1] == first["report"]
        start("Store")
        assert api(f"/submissions/{sid}/artifact", raw=True) == (200, source)
        assert api(error["submissionUrl"])[0] == 404
        assert api("/assignments/hw-3/reports")[1]["total"] == 9
        print("Store outage and independent persistence after restart passed")
    except Exception:
        for log in state.glob("*.log"):
            print(f"--- {log.name} ---\n{log.read_text(encoding='utf-8', errors='replace')[-3500:]}")
        raise
    finally:
        for service in list(active):
            stop(service)


if __name__ == "__main__":
    with tempfile.TemporaryDirectory(prefix="vyshbuild-e2e-") as directory:
        run(Path(directory))
