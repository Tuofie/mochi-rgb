"""Check the desktop service and start only this installation's Windows task."""
from dataclasses import asdict, dataclass
from http.client import HTTPException
import json
import os
import re
import socket
import subprocess
import sys
import time
from urllib.error import HTTPError, URLError
from urllib.request import HTTPRedirectHandler, ProxyHandler, build_opener
import xml.etree.ElementTree as ET


ROOT = os.path.dirname(os.path.abspath(__file__))
PORT = 47900
SCHEDULER = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "schtasks.exe")
TASK = r"\MochiRGB"
TASK_NS = {"task": "http://schemas.microsoft.com/windows/2004/02/mit/task"}


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, *_args):
        return None


def _path_key(path):
    return os.path.normcase(os.path.normpath(path))


@dataclass(frozen=True)
class Status:
    state: str
    message: str = ""


def health(root=ROOT, port=PORT, timeout=3):
    direct = build_opener(ProxyHandler({}), NoRedirect())
    try:
        with direct.open(f"http://127.0.0.1:{port}/api/health", timeout=timeout) as reply:
            if reply.status != 200 or reply.headers.get_content_type() != "application/json":
                raise ValueError("unexpected content type")
            raw = reply.read(4097)
            if len(raw) > 4096:
                raise ValueError("unexpected response size")
            report = json.loads(raw)
    except HTTPError as error:
        with error:
            return Status("invalid", f"The local service returned HTTP {error.code}. Run Check Mochi RGB Startup for details.")
    except (URLError, OSError) as error:
        reason = getattr(error, "reason", error)
        if isinstance(reason, ConnectionRefusedError):
            return Status("refused", "Nothing is listening on the Mochi RGB service port.")
        if isinstance(reason, (TimeoutError, socket.timeout)):
            return Status("timeout", "The local connection timed out. Run Check Mochi RGB Startup for details.")
        return Status("network", "Windows could not connect to the local service. Run Check Mochi RGB Startup for details.")
    except (HTTPException, ValueError, TypeError):
        return Status("invalid", "The local service sent an unexpected response. Run Check Mochi RGB Startup for details.")
    if not isinstance(report, dict) or report.get("ok") is not True or not isinstance(report.get("version"), str):
        return Status("invalid", "The local service sent an unexpected response. Run Check Mochi RGB Startup for details.")
    reported_root = report.get("root")
    if not isinstance(reported_root, str) or _path_key(reported_root) != _path_key(os.path.realpath(root)):
        return Status("other", "Another copy of Mochi RGB may be running. Close it normally, then open Mochi RGB from Start.")
    if type(report.get("pid")) is not int or report["pid"] <= 0 or not isinstance(report.get("stopping"), bool):
        return Status("invalid", "The local service identity could not be verified. Run Check Mochi RGB Startup for details.")
    if report["stopping"]:
        return Status("stopping", "Mochi RGB is still releasing its devices.")
    return Status("ready")


def _own_task(xml, root):
    try:
        task = ET.fromstring(xml)
    except ET.ParseError:
        # schtasks can emit Windows code-page bytes with an XML declaration of UTF-16.
        try:
            task = ET.fromstring(xml.decode("mbcs"))
        except (ET.ParseError, UnicodeError):
            return False
    actions = task.find("task:Actions", TASK_NS)
    if actions is None or len(actions) != 1 or actions[0].tag != f"{{{TASK_NS['task']}}}Exec":
        return False
    action = actions[0]
    command = action.findtext("task:Command", "", TASK_NS).strip().strip('"')
    args = action.findtext("task:Arguments", "", TASK_NS).strip()
    accepted = re.fullmatch(r'(?:-I -B )?"([^"]+)"', args, re.IGNORECASE)
    if os.path.basename(command).lower() not in ("python.exe", "pythonw.exe") or not accepted:
        return False
    script = _path_key(accepted[1])
    if script != _path_key(os.path.join(root, "service.py")):
        return False
    bundled = os.path.join(root, "runtime", "pythonw.exe")
    return not os.path.isfile(bundled) or _path_key(command) == _path_key(bundled)


def start_task(root):
    try:
        query = subprocess.run([SCHEDULER, "/Query", "/TN", TASK, "/XML"], capture_output=True,
                               timeout=4, creationflags=0x08000000)
        if query.returncode != 0:
            return Status("task", "The Mochi RGB startup task is unavailable. Run Mochi RGB Setup from this Windows account.")
        if not _own_task(query.stdout, root):
            return Status("other", "The Mochi RGB startup task belongs to a different copy. Open the installed copy from Start.")
        started = subprocess.run([SCHEDULER, "/Run", "/TN", TASK], capture_output=True,
                                 timeout=4, creationflags=0x08000000)
    except subprocess.TimeoutExpired:
        return Status("task", "Windows Task Scheduler timed out. Run Check Mochi RGB Startup for details.")
    except OSError:
        return Status("task", "Windows Task Scheduler could not be reached. Run Check Mochi RGB Startup for details.")
    if started.returncode != 0:
        return Status("task", "Windows did not start the Mochi RGB task. Run Check Mochi RGB Startup for details.")
    return Status("starting", "Waiting for the Mochi RGB background service to respond.")


def ensure_running(root=ROOT, port=PORT, wait=30):
    root = os.path.realpath(root)
    deadline = time.monotonic() + wait
    requested = False
    while True:
        status = health(root, port)
        if status.state in ("ready", "other", "invalid", "network"):
            return status
        if status.state == "refused" and not requested:
            started = start_task(root)
            if started.state != "starting":
                return started
            requested = True
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            if requested and status.state == "refused":
                return Status("task", "The startup task ran, and the Mochi RGB listener did not open. Run Check Mochi RGB Startup.")
            return status
        time.sleep(min(0.35, remaining))


if __name__ == "__main__":
    result = ensure_running()
    print(json.dumps(asdict(result)), flush=True)
    sys.exit(0 if result.state == "ready" else 1)
