"""The presentation's remote (DEMO-04 PR2): serves the slides and turns a click on a slide into a link the simulator opens.

A browser page cannot reach the simulator, so a click posts `{"ask": "..."}` or `{"tab": "..."}` here and this turns it into
`compass://ask?q=...` or `compass://tab/<name>` for `xcrun simctl openurl booted`. It listens on 127.0.0.1 only, accepts
requests from its own page only (another site open in the same browser cannot drive the simulator), runs no shell and knows
two commands; the app reads the same two (App/DemoLink.swift) and ignores everything else.

The setup panel (DEMO-05 PR2) posts `{"start": "db"}` and the like to `/api/control`; each known command becomes
`scripts/stage.sh <verb> <name>` with two fixed words (K8-A), one at a time, and `/api/status` reports what is running.

The other way (DEMO-05 PR4): the app, in a debug build only, posts what happened in the chat to `/api/event` (sent, answered,
failed, stopped, a tab shown) and the page follows `/api/events`. An event carries no question, answer or amount: only a type,
a duration, counts, tool names and an error code, each checked and written out again here.

    python3 presentation/server.py            # http://127.0.0.1:7300 (Turkish slides), http://127.0.0.1:7300/en (English)
"""

import json
import queue
import re
import subprocess
import sys
import threading
from collections.abc import Callable
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
from urllib.parse import quote

HOST = "127.0.0.1"
PORT = 7300
TABS = frozenset({"home", "analysis", "assistant", "profile"})
# The API's limit for one message, counted the same way (Unicode characters).
MAX_LENGTH = 500
ALLOWED_ORIGINS: set[str] = {f"http://{HOST}:{PORT}", f"http://localhost:{PORT}"}
MAX_BODY = 4096
REPO = Path(__file__).resolve().parent.parent
STAGE_SCRIPT = "scripts/stage.sh"
# What the panel may do (K10-C, K11-A): start every part, stop only the services and the model (the database stays up),
# build and install only the app.
CONTROLS: dict[str, frozenset[str]] = {
    "start": frozenset({"db", "model", "services", "simulator", "app", "all"}),
    "stop": frozenset({"services", "model", "all"}),
    "install": frozenset({"app"}),
}


# The phone's events (DEMO-05 PR4, K2-B): each type with exactly its fields, in the order they are written out again.
REPLIES = frozenset({"answer", "clarification", "outOfScope"})
NAME = re.compile(r"[a-z_]{1,40}")
MAX_EVENT = 512
# Longer than any wait the app allows (40 s); a bigger number is not a duration the phone measured.
MAX_MS = 120_000
MAX_CARDS = 20
MAX_TOOLS = 3


def _count(limit: int) -> Callable[[object], bool]:
    # JSON true is an int to Python; a duration of "true" is not one the phone measured.
    return lambda value: type(value) is int and 0 <= value <= limit


def _names(value: object) -> bool:
    return isinstance(value, list) and len(value) <= MAX_TOOLS and all(isinstance(n, str) and NAME.fullmatch(n) for n in value)


EVENT_FIELDS: dict[str, dict[str, Callable[[object], bool]]] = {
    "sent": {},
    "answered": {"reply": lambda v: v in REPLIES, "ms": _count(MAX_MS), "cards": _count(MAX_CARDS), "tools": _names},
    "failed": {"ms": _count(MAX_MS), "code": lambda v: isinstance(v, str) and NAME.fullmatch(v) is not None},
    "stopped": {"ms": _count(MAX_MS)},
    "tab": {"tab": lambda v: v in TABS},
}


def event_for(body: object) -> dict | None:
    """The event to pass on, rebuilt from the checked fields; None for an unknown type, a missing, extra or wrong field."""
    if not isinstance(body, dict) or not isinstance(body.get("type"), str) or body["type"] not in EVENT_FIELDS:
        return None
    fields = EVENT_FIELDS[body["type"]]
    if set(body) != {"type", *fields} or not all(check(body[name]) for name, check in fields.items()):
        return None
    return {"type": body["type"], **{name: body[name] for name in fields}}


class Events:
    """The page's open streams. Every event goes to each; past the limit the oldest stream is closed, because a reloaded page
    leaves its old one open until the next write fails, and the new page must not wait for that."""

    CLOSED = object()

    def __init__(self, limit: int = 4) -> None:
        self.limit = limit
        self.lock = threading.Lock()
        self.queues: list[queue.Queue] = []

    def listen(self) -> queue.Queue:
        stream: queue.Queue = queue.Queue(maxsize=50)
        with self.lock:
            self.queues.append(stream)
            while len(self.queues) > self.limit:
                self.queues.pop(0).put_nowait(self.CLOSED)
        return stream

    def leave(self, stream: queue.Queue) -> None:
        with self.lock:
            if stream in self.queues:
                self.queues.remove(stream)

    def listeners(self) -> int:
        with self.lock:
            return len(self.queues)

    def publish(self, event: dict) -> None:
        with self.lock:
            for stream in self.queues:
                try:
                    stream.put_nowait(event)
                except queue.Full:
                    pass  # a page that stopped reading misses events; the phone never waits for it


class SimulatorError(Exception):
    """The link could not be opened: no booted simulator, or Xcode's tools are missing."""


class StageError(Exception):
    """The status could not be read; the message is for the log, never for the page."""


def control_args(command: object) -> list[str] | None:
    """The stage.sh call for one panel command, or None for anything that is not exactly one known verb with one known name."""
    if not isinstance(command, dict) or len(command) != 1:
        return None
    ((verb, name),) = command.items()
    if verb not in CONTROLS or not isinstance(name, str) or name not in CONTROLS[verb]:
        return None
    return [STAGE_SCRIPT, verb, name]


class Stage:
    """Runs one stage.sh command at a time in the background and remembers how the last one ended.

    The command runs in its own session so the services it starts outlive this server (K11-A: quitting the stage leaves them
    running); its output goes to logs/stage.log, and only its last line is shown on the panel.
    """

    def __init__(self, repo: Path = REPO) -> None:
        self.repo = repo
        self.log = repo / "logs" / "stage.log"
        self.lock = threading.Lock()
        self.process: subprocess.Popen | None = None
        self.command: str | None = None
        self.last: dict | None = None

    def start(self, args: list[str]) -> bool:
        """Starts the command; False while another one is still running."""
        with self.lock:
            self._reap()
            if self.process is not None:
                return False
            self.log.parent.mkdir(exist_ok=True)
            with self.log.open("w") as output:
                self.process = subprocess.Popen(args, cwd=self.repo, stdout=output, stderr=subprocess.STDOUT,
                                                stdin=subprocess.DEVNULL, start_new_session=True)
            self.command = " ".join(args[1:])
            return True

    def status(self) -> dict:
        """The parts as `stage.sh status` sees them, the running command and how the last one ended."""
        try:
            result = subprocess.run([STAGE_SCRIPT, "status"], cwd=self.repo, capture_output=True, text=True, timeout=15)
            parts = json.loads(result.stdout)
        except (OSError, subprocess.TimeoutExpired, ValueError) as error:
            raise StageError(str(error)) from error
        if not isinstance(parts, dict):
            raise StageError("status is not an object")
        with self.lock:
            self._reap()
            return {"parts": parts, "busy": self.command if self.process else None, "last": self.last}

    def _reap(self) -> None:
        if self.process is None or self.process.poll() is None:
            return
        lines = [line for line in self.log.read_text(errors="replace").splitlines() if line.strip()] if self.log.exists() else []
        self.last = {"command": self.command, "ok": self.process.returncode == 0, "line": lines[-1][:200] if lines else ""}
        self.process = None
        self.command = None


def link_for(command: object) -> str | None:
    """The app link for one command from a slide, or None for anything that is not exactly one known command."""
    if not isinstance(command, dict) or len(command) != 1:
        return None
    if isinstance(command.get("ask"), str):
        question = command["ask"].strip()
        if not question or len(question) > MAX_LENGTH:
            return None
        # Nothing left unencoded, so "&" or "=" in a question cannot add a parameter to the link.
        return "compass://ask?q=" + quote(question, safe="")
    if command.get("tab") in TABS:
        return f"compass://tab/{command['tab']}"
    return None


def open_in_simulator(url: str) -> None:
    """Opens the link in the booted simulator; the arguments go to simctl as a list, never through a shell."""
    try:
        result = subprocess.run(["xcrun", "simctl", "openurl", "booted", url], capture_output=True, text=True, timeout=10)
    except (OSError, subprocess.TimeoutExpired) as error:
        raise SimulatorError(str(error)) from error
    if result.returncode != 0:
        raise SimulatorError(result.stderr.strip() or f"simctl exit {result.returncode}")


def make_handler(open_url: Callable[[str], None], root: Path, control: Callable[[list[str]], bool] | None = None,
                 status: Callable[[], dict] | None = None, events: Events | None = None,
                 keepalive: float = 15.0) -> type[BaseHTTPRequestHandler]:
    """The request handler: `GET /` is the slides (`GET /en` the English copy), `GET /api/status` the setup panel's lights, `GET /api/events` the phone's
    events as they come, `POST /api/remote` one command for the simulator, `POST /api/control` one for the stage and
    `POST /api/event` one event from the phone; every other path is a 404."""
    # The English copy sends the same Turkish questions; only what is shown on the slides is in English (DEMO-07).
    pages = {"/": root / "index.html", "/index.html": root / "index.html", "/en": root / "index-en.html"}
    events = events or Events()
    if control is None or status is None:
        stage = Stage()
        control = control or stage.start
        status = status or stage.status

    class Handler(BaseHTTPRequestHandler):
        def do_GET(self) -> None:
            if self.path == "/api/events":
                self.stream_events()
                return
            if self.path == "/api/status":
                try:
                    self.answer(200, status())
                except StageError as error:
                    self.log_message("status: %s", error)
                    self.answer(502, {"error": "Durum okunamadı."})
                return
            if self.path not in pages:
                self.answer(404, {"error": "Yok."})
                return
            body = pages[self.path].read_bytes()
            self.send_response(200)
            self.send_header("Content-Type", "text/html; charset=utf-8")
            self.send_header("Cache-Control", "no-store")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)

        def do_POST(self) -> None:
            if self.path == "/api/event":
                self.take_event()
                return
            if self.path not in ("/api/remote", "/api/control"):
                self.answer(404, {"error": "Yok."})
                return
            # A page on another site can post here too; only our own page names our origin.
            if self.headers.get("Origin") not in ALLOWED_ORIGINS:
                self.answer(403, {"error": "Yalnız sunum sayfası gönderebilir."})
                return
            length = int(self.headers.get("Content-Length") or 0)
            if length <= 0 or length > MAX_BODY:
                self.answer(400, {"error": "Komut okunamadı."})
                return
            try:
                command = json.loads(self.rfile.read(length))
            except ValueError:
                self.answer(400, {"error": "Komut okunamadı."})
                return
            if self.path == "/api/control":
                args = control_args(command)
                if args is None:
                    self.answer(400, {"error": "Bilinmeyen komut."})
                elif not control(args):
                    self.answer(409, {"error": "Önceki komut sürüyor."})
                else:
                    self.answer(202, {"ok": True})
                return
            url = link_for(command)
            if url is None:
                self.answer(400, {"error": "Bilinmeyen komut."})
                return
            try:
                open_url(url)
            except SimulatorError as error:
                self.log_message("simctl: %s", error)
                # No app on the simulator knows the link: not installed, or built before the compass:// scheme (DEMO-04).
                unknown = "LSApplicationWorkspaceErrorDomain" in str(error)
                self.answer(502, {"error": "Uygulama bu bağlantıyı tanımıyor: H → Derle ve kur." if unknown
                                  else "Simülatör açık değil ya da bağlantıyı açamadı."})
                return
            self.answer(200, {"ok": True})

        def take_event(self) -> None:
            # The phone's request has no Origin; a page that names one must be ours, so another site cannot post here.
            origin = self.headers.get("Origin")
            if origin is not None and origin not in ALLOWED_ORIGINS:
                self.answer(403, {"error": "Yalnız telefon ya da sunum sayfası gönderebilir."})
                return
            length = int(self.headers.get("Content-Length") or 0)
            if length <= 0 or length > MAX_EVENT:
                self.answer(400, {"error": "Olay okunamadı."})
                return
            try:
                event = event_for(json.loads(self.rfile.read(length)))
            except ValueError:
                event = None
            if event is None:
                self.answer(400, {"error": "Bilinmeyen olay."})
                return
            events.publish(event)
            self.send_response(204)
            self.end_headers()

        def stream_events(self) -> None:
            stream = events.listen()
            try:
                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.send_header("Cache-Control", "no-store")
                self.end_headers()
                while True:
                    try:
                        event = stream.get(timeout=keepalive)
                    except queue.Empty:
                        # A comment line: it keeps the connection open and finds out when the page has gone.
                        self.wfile.write(b": keep\n\n")
                    else:
                        if event is Events.CLOSED:
                            return
                        self.wfile.write(f"data: {json.dumps(event, ensure_ascii=False)}\n\n".encode())
                    self.wfile.flush()
            except (BrokenPipeError, ConnectionResetError):
                pass
            finally:
                events.leave(stream)

        def answer(self, status: int, body: dict) -> None:
            data = json.dumps(body, ensure_ascii=False).encode()
            self.send_response(status)
            self.send_header("Content-Type", "application/json; charset=utf-8")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, format: str, *args: object) -> None:
            # Questions are the customer's words; the log keeps the method and status only.
            if args and isinstance(args[0], str) and args[0].startswith(("GET", "POST")):
                args = (args[0].split(" ")[0] + " " + self.path.split("?")[0], *args[1:])
            sys.stderr.write("present: " + (format % args) + "\n")

    return Handler


def main() -> None:
    httpd = ThreadingHTTPServer((HOST, PORT), make_handler(open_in_simulator, Path(__file__).parent))
    print(f"present: http://{HOST}:{PORT}  (Ctrl-C stops)", flush=True)
    try:
        httpd.serve_forever()
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
