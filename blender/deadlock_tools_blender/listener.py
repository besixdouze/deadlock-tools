# SPDX-License-Identifier: GPL-3.0-or-later
"""The listener the app sends packages to. Pure Python: this thread never touches bpy.

It binds 127.0.0.1 on a random port and writes the port and a random token to the connection file in the user's
app-data folder. Every request must carry the token. A request may only name a manifest.json; it is checked here,
then queued, and Blender's main thread takes it from the queue (jobs.py).

Protocol 1:
  GET  /v1/status          -> {"protocol", "addon_version", "blender_version", "queued"}
  POST /v1/import          {"manifest": "<absolute path>", "frame_rate": "ask"|"keep"|"switch", "wait": seconds,
                            "bones": "game"|"balanced"|"connected", "at_cursor": bool, "fit_timeline": bool}
                           all but the manifest are optional; the last three since add-on 0.1.1
                           -> 200 with the job result, or 202 {"status": "queued", "job": id} if not done in time
  GET  /v1/jobs/<id>       -> the job: {"status": "queued"|"running"|"imported"|"needs_answer"|"failed", ...}
"""

import hmac
import itertools
import json
import os
import queue
import secrets
import threading
from datetime import datetime, timezone
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

from . import package

PROTOCOL = 1
HOST = "127.0.0.1"
MAX_BODY_BYTES = 16 * 1024
MAX_QUEUE = 4
MAX_WAIT_SECONDS = 600
KEPT_JOBS = 32
FRAME_RATES = ("ask", "keep", "switch")
BONES = ("game", "balanced", "connected")


class Job:
    def __init__(self, job_id, pkg, frame_rate, options=None):
        """options: import_package's bones, at_cursor and fit_timeline."""
        self.id = job_id
        self.package = pkg
        self.frame_rate = frame_rate
        self.options = options or {}
        self.state = {"status": "queued", "job": job_id, "manifest": pkg.manifest_path}
        self.done = threading.Event()

    def start(self):
        self.state = {**self.state, "status": "running"}

    def finish(self, result):
        self.state = {"job": self.id, "manifest": self.package.manifest_path, **result}
        self.done.set()


class Listener:
    def __init__(self, connection_path, info):
        """info: plain values read on the main thread (addon_version, blender_version)."""
        self.connection_path = connection_path
        self.info = dict(info)
        self.token = secrets.token_urlsafe(32)
        self.server = None
        self.thread = None
        self._queue = queue.Queue(maxsize=MAX_QUEUE)
        self._jobs = {}
        self._lock = threading.Lock()
        self._ids = itertools.count(1)

    @property
    def port(self):
        return self.server.server_address[1] if self.server else None

    @property
    def running(self):
        return self.server is not None

    def start(self):
        if self.server is not None:
            return
        server = _Server((HOST, 0), _Handler)
        server.listener = self
        self.server = server
        self.thread = threading.Thread(target=server.serve_forever, name="deadlock-tools-listener", daemon=True)
        self.thread.start()
        self._write_connection_file()

    def stop(self):
        server, self.server = self.server, None
        if server is None:
            return
        server.shutdown()
        server.server_close()
        self._remove_connection_file()
        # Anyone still waiting for a job gets an answer.
        while True:
            try:
                job = self._queue.get_nowait()
            except queue.Empty:
                break
            job.finish({"status": "failed", "error": "The listener stopped before the import ran."})

    def take(self):
        """Main thread: the next queued job, or None."""
        try:
            job = self._queue.get_nowait()
        except queue.Empty:
            return None
        job.start()
        return job

    def queued(self):
        return self._queue.qsize()

    # -------------------------------------------------------------------- called from the server thread

    def submit(self, pkg, frame_rate, options=None):
        job = Job(next(self._ids), pkg, frame_rate, options)
        self._queue.put_nowait(job)  # raises queue.Full
        with self._lock:
            self._jobs[job.id] = job
            for old in sorted(self._jobs)[:-KEPT_JOBS]:
                del self._jobs[old]
        return job

    def job(self, job_id):
        with self._lock:
            return self._jobs.get(job_id)

    def _write_connection_file(self):
        data = {
            "protocol": PROTOCOL,
            "port": self.port,
            "token": self.token,
            "pid": os.getpid(),
            "addon_version": self.info.get("addon_version"),
            "blender_version": self.info.get("blender_version"),
            "started_utc": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
        }
        folder = os.path.dirname(self.connection_path)
        os.makedirs(folder, exist_ok=True)
        temp = f"{self.connection_path}.{os.getpid()}.tmp"
        with open(temp, "w", encoding="utf-8") as f:
            json.dump(data, f, indent=2)
        os.replace(temp, self.connection_path)

    def _remove_connection_file(self):
        """Remove the file only if it is still ours: a Blender started later may have replaced it."""
        try:
            with open(self.connection_path, encoding="utf-8") as f:
                data = json.load(f)
            if hmac.compare_digest(str(data.get("token", "")), self.token):
                os.remove(self.connection_path)
        except (OSError, ValueError):
            pass


class _Server(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = False


class _Handler(BaseHTTPRequestHandler):
    server_version = "DeadlockToolsBlender"
    sys_version = ""
    protocol_version = "HTTP/1.1"

    def log_message(self, format, *args):  # noqa: A002 - BaseHTTPRequestHandler's signature
        pass  # nothing on Blender's console for every request

    @property
    def listener(self):
        return self.server.listener

    def do_GET(self):
        if not self._allowed():
            return
        if self.path == "/v1/status":
            self._reply(200, {"protocol": PROTOCOL, **self.listener.info, "queued": self.listener.queued()})
        elif self.path.startswith("/v1/jobs/"):
            job = self._job_from_path()
            if job is not None:
                self._reply(200, job.state)
        else:
            self._reply(404, {"error": "Unknown address."})

    def do_POST(self):
        if not self._allowed():
            return
        if self.path != "/v1/import":
            self._reply(404, {"error": "Unknown address."})
            return
        request = self._read_json()
        if request is None:
            return
        frame_rate = request.get("frame_rate", "ask")
        if frame_rate not in FRAME_RATES:
            self._reply(400, {"error": f"frame_rate must be one of {', '.join(FRAME_RATES)}."})
            return
        options = {"bones": request.get("bones", "game"), "at_cursor": request.get("at_cursor", False),
                   "fit_timeline": request.get("fit_timeline", True)}
        if options["bones"] not in BONES:
            self._reply(400, {"error": f"bones must be one of {', '.join(BONES)}."})
            return
        if not isinstance(options["at_cursor"], bool) or not isinstance(options["fit_timeline"], bool):
            self._reply(400, {"error": "at_cursor and fit_timeline must be true or false."})
            return
        wait = request.get("wait", 60)
        if not isinstance(wait, (int, float)) or isinstance(wait, bool) or wait < 0:
            self._reply(400, {"error": "wait must be a number of seconds."})
            return
        try:
            pkg = package.load(request.get("manifest"))
        except package.ManifestError as e:
            self._reply(400, {"status": "failed", "error": str(e)})
            return
        try:
            job = self.listener.submit(pkg, frame_rate, options)
        except queue.Full:
            self._reply(503, {"error": "Blender is busy with other imports; try again in a moment."})
            return
        if job.done.wait(min(float(wait), MAX_WAIT_SECONDS)):
            self._reply(200, job.state)
        else:
            self._reply(202, job.state)

    def do_PUT(self):
        self._refuse_method()

    do_DELETE = do_PATCH = do_PUT

    # -------------------------------------------------------------------- checks

    def _allowed(self):
        """Loopback only, the right Host (no DNS rebinding), no browser pages (Origin), and the token."""
        if self.client_address[0] != HOST:
            self._reply(403, {"error": "Only this computer may connect."})
            return False
        port = self.listener.port
        if self.headers.get("Host") not in (f"{HOST}:{port}", f"localhost:{port}"):
            self._reply(403, {"error": "Wrong Host header."})
            return False
        if self.headers.get("Origin") is not None:
            self._reply(403, {"error": "Requests from web pages are refused."})
            return False
        given = self.headers.get("Authorization", "")
        expected = f"Bearer {self.listener.token}"
        if not hmac.compare_digest(given.encode("utf-8", "replace"), expected.encode("utf-8")):
            self._reply(401, {"error": "Missing or wrong token. Read it from the connection file."})
            return False
        return True

    def _read_json(self):
        if self.headers.get("Content-Type", "").split(";")[0].strip().lower() != "application/json":
            self._reply(415, {"error": "Send application/json."})
            return None
        try:
            length = int(self.headers.get("Content-Length", ""))
        except ValueError:
            self._reply(411, {"error": "Content-Length is required."})
            return None
        if length < 0 or length > MAX_BODY_BYTES:
            self._reply(413, {"error": f"The request body is limited to {MAX_BODY_BYTES} bytes."})
            return None
        try:
            body = json.loads(self.rfile.read(length).decode("utf-8"))
        except (UnicodeDecodeError, json.JSONDecodeError):
            self._reply(400, {"error": "The body is not JSON."})
            return None
        if not isinstance(body, dict):
            self._reply(400, {"error": "The body must be a JSON object."})
            return None
        return body

    def _job_from_path(self):
        try:
            job_id = int(self.path.rsplit("/", 1)[-1])
        except ValueError:
            job_id = None
        job = self.listener.job(job_id) if job_id is not None else None
        if job is None:
            self._reply(404, {"error": "No such job."})
        return job

    def _refuse_method(self):
        if self._allowed():
            self._reply(405, {"error": "Method not allowed."})

    def _reply(self, code, payload):
        body = json.dumps(payload).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.send_header("Cache-Control", "no-store")
        if code >= 400:
            # A refused or malformed request may have left a body unread; the client must not reuse the connection.
            self.send_header("Connection", "close")
        self.end_headers()
        self.wfile.write(body)

