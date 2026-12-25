"""Run with Python 3, a Release build and the path to nats-server."""
import json
import socket
import subprocess
import sys
import tempfile
import time
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
from urllib.error import HTTPError, URLError
from urllib.request import Request, urlopen
from uuid import uuid4

ROOT = Path(__file__).resolve().parents[2]
USER = uuid4().hex
BASE = "http://127.0.0.1:5090"


def call(path, amount=None, status=200, user=USER, post=False):
    data = json.dumps({"amount": amount}).encode() if amount is not None else None
    request = Request(f"{BASE}/{path}?user_id={user}", data,
                      {"Content-Type": "application/json"},
                      method="POST" if post or data else "GET")
    try:
        with urlopen(request, timeout=15) as response:
            assert response.status == status
            return json.load(response)
    except HTTPError as error:
        if error.code != status:
            raise


def wait_for(check):
    deadline = time.monotonic() + 30
    while time.monotonic() < deadline:
        try:
            if check():
                return
        except (URLError, ConnectionError):
            pass
        time.sleep(0.15)
    raise TimeoutError("Expected service response or order status")


def replay(order):
    payload = json.dumps({"OrderId": order["id"], "UserId": USER,
                          "Amount": order["amount"]}).encode()
    with socket.create_connection(("127.0.0.1", 4222), timeout=5) as connection:
        stream = connection.makefile("rb")
        assert stream.readline().startswith(b"INFO")
        header = f"PUB market.request {len(payload)}\r\n".encode()
        connection.sendall(b'CONNECT {"verbose":false}\r\n' + header + payload + b"\r\nPING\r\n")
        assert stream.readline() == b"PONG\r\n"


def verify(start_broker):
    wait_for(lambda: call("orders") == [])
    wait_for(lambda: call("accounts", status=404) is None)
    call("accounts", status=201, post=True)
    call("accounts", status=409, post=True)
    call("accounts/deposits", 0, 400)
    call("orders", -1, 400)
    call("accounts/deposits", 100)
    order = call("orders", 40, 202)
    path = "orders/" + order["id"]
    assert call(path)["status"] == "NEW"
    call(path, status=404, user="other")
    start_broker()
    wait_for(lambda: call(path)["status"] == "PAID")
    replay(order)
    rejected = call("orders", 70, 202)
    wait_for(lambda: call("orders/" + rejected["id"])["status"] == "CANCELLED")
    assert call("accounts")["balance"] == 60
    with ThreadPoolExecutor(12) as pool:
        deposits = [pool.submit(call, "accounts/deposits", 5) for _ in range(12)]
        orders = list(pool.map(lambda _: call("orders", 5, 202), range(12)))
        for deposit in deposits:
            deposit.result()
    wait_for(lambda: sum(o["status"] == "PAID" for o in call("orders")) == len(orders) + 1)
    assert call("accounts")["balance"] == 60
    print("OK: offline broker, duplicate delivery, cancellation, isolation and concurrent updates")


if __name__ == "__main__":
    processes = []
    with tempfile.TemporaryDirectory() as directory:
        with open(Path(directory) / "services.log", "w") as log:
            def start(args):
                processes.append(subprocess.Popen(args, cwd=directory, stdout=log, stderr=log))

            try:
                for name, port in [("Payments", 5091), ("Orders", 5092), ("Gateway", 5090)]:
                    project = "VyshMarket." + name
                    dll = ROOT / "src" / project / "bin/Release/net8.0" / (project + ".dll")
                    start(["dotnet", str(dll), "--urls", f"http://127.0.0.1:{port}"])
                verify(lambda: start([str(Path(sys.argv[1]).resolve()), "-js", "-sd", "jetstream"]))
            except Exception:
                log.flush()
                print((Path(directory) / "services.log").read_text(encoding="utf-8")[-3500:])
                raise
            finally:
                for process in processes:
                    process.terminate()
                    process.wait()
