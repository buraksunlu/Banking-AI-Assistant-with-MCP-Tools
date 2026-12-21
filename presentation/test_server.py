"""Tests for the presentation's remote (DEMO-04 PR2) and its setup panel (DEMO-05 PR2). No simulator and no services: the command
that opens a link, the one that runs scripts/stage.sh and the one that reads the status are fakes."""

import io
import json
import tempfile
import threading
import time
import unittest
import urllib.error
import urllib.request
from http.server import ThreadingHTTPServer
from pathlib import Path
from unittest import mock

import server

ROOT = Path(__file__).parent


class LinkTests(unittest.TestCase):
    def test_a_question_is_percent_encoded_with_its_turkish_letters(self):
        self.assertEqual(server.link_for({"ask": "  Bu ay ne kadar harcadım? "}),
                         "compass://ask?q=Bu%20ay%20ne%20kadar%20harcad%C4%B1m%3F")

    def test_an_ampersand_cannot_add_a_second_parameter(self):
        self.assertEqual(server.link_for({"ask": "A&q=B"}), "compass://ask?q=A%26q%3DB")

    def test_a_tab_is_one_of_four(self):
        for name in ("home", "analysis", "assistant", "profile"):
            self.assertEqual(server.link_for({"tab": name}), f"compass://tab/{name}")

    def test_anything_else_is_refused(self):
        refused = [{}, {"ask": ""}, {"ask": "   "}, {"ask": 5}, {"tab": "settings"}, {"tab": "../home"},
                   {"ask": "a", "tab": "home"}, {"transfer": "deniz"}, {"ask": "a" * 501}, []]
        for command in refused:
            with self.subTest(command=command):
                self.assertIsNone(server.link_for(command))

    def test_the_limit_counts_characters_like_the_api(self):
        self.assertIsNotNone(server.link_for({"ask": "ı" * 500}))


class ControlTests(unittest.TestCase):
    """Which panel commands become a scripts/stage.sh call (DEMO-05 K8-A): a fixed verb and a fixed name, nothing else."""

    def test_a_known_command_is_the_script_with_two_fixed_words(self):
        self.assertEqual(server.control_args({"start": "db"}), ["scripts/stage.sh", "start", "db"])
        self.assertEqual(server.control_args({"stop": "all"}), ["scripts/stage.sh", "stop", "all"])
        self.assertEqual(server.control_args({"install": "app"}), ["scripts/stage.sh", "install", "app"])

    def test_every_part_can_be_started(self):
        for name in ("db", "model", "services", "simulator", "app", "all"):
            with self.subTest(name=name):
                self.assertEqual(server.control_args({"start": name}), ["scripts/stage.sh", "start", name])

    def test_anything_else_runs_nothing(self):
        refused = [{"start": "db; rm -rf ~"}, {"start": "db", "x": 1}, {"restart": "db"}, {"start": 5}, {"start": "DB"},
                   {"stop": "db"}, {"stop": "simulator"}, {"install": "db"}, {"start": "../db"}, {}, [], "start db", None]
        for command in refused:
            with self.subTest(command=command):
                self.assertIsNone(server.control_args(command))


class StageTests(unittest.TestCase):
    """The runner with a stand-in stage.sh: one command at a time, the last line of how it ended, a broken status refused."""

    SCRIPT = """#!/bin/sh
case "$1" in
  status) if [ -n "$STATUS" ]; then printf '%s' "$STATUS"; else printf '{"db":"on"}'; fi ;;
  start) echo "starting $2"; sleep 0.3; echo "$2 up" ;;
  stop) echo "stopping"; echo "could not stop $2"; exit 1 ;;
esac
"""

    def setUp(self):
        self.folder = tempfile.TemporaryDirectory()
        repo = Path(self.folder.name)
        (repo / "scripts").mkdir()
        script = repo / "scripts" / "stage.sh"
        script.write_text(self.SCRIPT)
        script.chmod(0o755)
        self.stage = server.Stage(repo)

    def tearDown(self):
        self.folder.cleanup()

    def wait_until_idle(self):
        for _ in range(50):
            if self.stage.status()["busy"] is None:
                return
            time.sleep(0.05)
        raise AssertionError("the command never ended")

    def test_a_second_command_waits_for_the_first(self):
        self.assertTrue(self.stage.start(["scripts/stage.sh", "start", "db"]))
        self.assertFalse(self.stage.start(["scripts/stage.sh", "stop", "all"]))
        self.assertEqual(self.stage.status()["busy"], "start db")
        self.wait_until_idle()
        self.assertEqual(self.stage.status()["last"], {"command": "start db", "ok": True, "line": "db up"})

    def test_a_failure_keeps_its_last_line(self):
        self.stage.start(["scripts/stage.sh", "stop", "all"])
        self.wait_until_idle()
        self.assertEqual(self.stage.status()["last"], {"command": "stop all", "ok": False, "line": "could not stop all"})

    def test_arguments_never_reach_a_shell(self):
        repo = Path(self.folder.name)
        self.stage.start(["scripts/stage.sh", "start", "$(touch pwned)"])
        self.wait_until_idle()
        self.assertFalse((repo / "pwned").exists())
        self.assertEqual(self.stage.status()["last"]["line"], "$(touch pwned) up")

    def test_the_parts_are_what_the_script_printed(self):
        self.assertEqual(self.stage.status(), {"parts": {"db": "on"}, "busy": None, "last": None})

    def test_a_status_that_is_not_json_is_an_error(self):
        import os
        os.environ["STATUS"] = "Traceback: not json"
        try:
            with self.assertRaises(server.StageError):
                self.stage.status()
        finally:
            del os.environ["STATUS"]


class EventTests(unittest.TestCase):
    """Which phone events reach the page (DEMO-05 PR4, K2-B): a known type with exactly its fields, rewritten from the checked
    values; the question, the answer and any amount have no field to travel in."""

    ANSWERED = {"type": "answered", "reply": "answer", "ms": 2140, "cards": 1, "tools": ["get_spending_summary"]}

    def test_every_type_with_its_fields_is_passed_on(self):
        accepted = [{"type": "sent"}, self.ANSWERED,
                    {"type": "answered", "reply": "clarification", "ms": 0, "cards": 0, "tools": []},
                    {"type": "answered", "reply": "outOfScope", "ms": 120000, "cards": 0, "tools": ["a", "b", "c"]},
                    {"type": "failed", "ms": 30500, "code": "assistant_timeout"}, {"type": "stopped", "ms": 1200},
                    {"type": "tab", "tab": "analysis"}]
        for event in accepted:
            with self.subTest(event=event):
                self.assertEqual(server.event_for(event), event)

    def test_the_fields_come_out_in_one_order(self):
        shuffled = {"tools": ["get_spending_summary"], "cards": 1, "ms": 2140, "reply": "answer", "type": "answered"}
        self.assertEqual(list(server.event_for(shuffled)), ["type", "reply", "ms", "cards", "tools"])

    def test_anything_else_is_refused(self):
        refused = [
            {**self.ANSWERED, "text": "Bu ay 8.241,40 TL harcadınız."},
            {**self.ANSWERED, "ms": "2140"}, {**self.ANSWERED, "ms": True}, {**self.ANSWERED, "ms": -1},
            {**self.ANSWERED, "ms": 120001}, {**self.ANSWERED, "ms": 2.5}, {**self.ANSWERED, "cards": 21},
            {**self.ANSWERED, "reply": "Answer"}, {**self.ANSWERED, "tools": ["get_spending_summary; rm"]},
            {**self.ANSWERED, "tools": ["a", "b", "c", "d"]}, {**self.ANSWERED, "tools": "get_spending_summary"},
            {**self.ANSWERED, "tools": ["a" * 41]},
            {"type": "answered", "reply": "answer", "ms": 1, "cards": 0},
            {"type": "failed", "ms": 1, "code": "Zaman aşımı"}, {"type": "failed", "ms": 1},
            {"type": "sent", "ms": 1}, {"type": "tab", "tab": "settings"}, {"type": "tab", "tab": "Home"},
            {"type": "hack"}, {"type": None}, {}, [], "sent", None]
        for event in refused:
            with self.subTest(event=event):
                self.assertIsNone(server.event_for(event))


class EventsHubTests(unittest.TestCase):
    """The page's listeners: every event reaches each of them, and a reload never locks the page out."""

    def test_an_event_reaches_every_listener(self):
        hub = server.Events()
        first, second = hub.listen(), hub.listen()
        hub.publish({"type": "sent"})
        self.assertEqual((first.get_nowait(), second.get_nowait()), ({"type": "sent"}, {"type": "sent"}))

    def test_past_the_limit_the_oldest_listener_is_closed(self):
        # A reloaded page leaves its old stream open until the next write fails; the new page must not wait for that.
        hub = server.Events(limit=2)
        oldest, middle = hub.listen(), hub.listen()
        newest = hub.listen()
        self.assertIs(oldest.get_nowait(), server.Events.CLOSED)
        hub.publish({"type": "sent"})
        self.assertEqual((middle.get_nowait(), newest.get_nowait()), ({"type": "sent"}, {"type": "sent"}))
        self.assertTrue(oldest.empty())

    def test_a_listener_that_left_gets_nothing(self):
        hub = server.Events()
        gone = hub.listen()
        hub.leave(gone)
        hub.publish({"type": "sent"})
        self.assertTrue(gone.empty())


class RemoteTests(unittest.TestCase):
    def setUp(self):
        self.opened: list[str] = []
        self.simulator_down = False

        def open_url(url: str) -> None:
            if self.simulator_down:
                raise server.SimulatorError(self.simulator_down if isinstance(self.simulator_down, str) else "no booted simulator")
            self.opened.append(url)

        self.controls: list[list[str]] = []
        self.busy = False
        self.status_body: dict = {"parts": {"db": "on"}, "busy": None, "last": None}
        self.status_fails = False

        def control(args: list[str]) -> bool:
            if self.busy:
                return False
            self.controls.append(args)
            return True

        def status() -> dict:
            if self.status_fails:
                raise server.StageError("Traceback: secret-output")
            return self.status_body

        self.events = server.Events()
        handler = server.make_handler(open_url, ROOT, control=control, status=status, events=self.events,
                                      keepalive=0.2)
        self.httpd = ThreadingHTTPServer(("127.0.0.1", 0), handler)
        self.base = f"http://127.0.0.1:{self.httpd.server_address[1]}"
        server.ALLOWED_ORIGINS.add(self.base)
        threading.Thread(target=self.httpd.serve_forever, daemon=True).start()

    def tearDown(self):
        self.httpd.shutdown()
        self.httpd.server_close()
        server.ALLOWED_ORIGINS.discard(self.base)

    def post(self, body, origin: str | None = "same", path: str = "/api/remote") -> tuple[int, dict]:
        data = body if isinstance(body, bytes) else json.dumps(body).encode()
        request = urllib.request.Request(f"{self.base}{path}", data=data, method="POST",
                                         headers={"Content-Type": "application/json"})
        if origin is not None:
            request.add_header("Origin", self.base if origin == "same" else origin)
        try:
            with urllib.request.urlopen(request) as response:
                return response.status, json.loads(response.read())
        except urllib.error.HTTPError as error:
            return error.code, json.loads(error.read())

    def get(self, path: str) -> tuple[int, str]:
        try:
            with urllib.request.urlopen(f"{self.base}{path}") as response:
                return response.status, response.read().decode()
        except urllib.error.HTTPError as error:
            return error.code, ""

    def test_a_question_from_the_slides_opens_its_link(self):
        status, body = self.post({"ask": "Bu ay ne kadar harcadım?"})
        self.assertEqual((status, body), (200, {"ok": True}))
        self.assertEqual(self.opened, ["compass://ask?q=Bu%20ay%20ne%20kadar%20harcad%C4%B1m%3F"])

    def test_another_site_cannot_drive_the_simulator(self):
        for origin in (None, "https://example.com", "http://localhost:1"):
            with self.subTest(origin=origin):
                status, _ = self.post({"ask": "Merhaba"}, origin=origin)
                self.assertEqual(status, 403)
        self.assertEqual(self.opened, [])

    def test_an_unknown_or_broken_command_opens_nothing(self):
        self.assertEqual(self.post({"tab": "settings"})[0], 400)
        self.assertEqual(self.post(b"{not json")[0], 400)
        self.assertEqual(self.opened, [])

    def test_no_simulator_is_a_clear_error(self):
        self.simulator_down = True
        status, body = self.post({"tab": "home"})
        self.assertEqual(status, 502)
        self.assertIn("simülatör", body["error"].lower())

    def test_an_app_that_does_not_know_the_link_is_told_apart(self):
        # Found on 27 November: an app built before DEMO-04 has no compass:// scheme, and simctl says only "error 115".
        self.simulator_down = "Simulator device failed to open compass://tab/home. (LSApplicationWorkspaceErrorDomain error 115.)"
        status, body = self.post({"tab": "home"})
        self.assertEqual(status, 502)
        self.assertIn("Derle ve kur", body["error"])

    def test_a_panel_button_runs_the_script(self):
        status, body = self.post({"start": "db"}, path="/api/control")
        self.assertEqual((status, body), (202, {"ok": True}))
        self.assertEqual(self.controls, [["scripts/stage.sh", "start", "db"]])

    def test_another_site_cannot_start_anything(self):
        for origin in (None, "https://example.com"):
            with self.subTest(origin=origin):
                self.assertEqual(self.post({"start": "all"}, origin=origin, path="/api/control")[0], 403)
        self.assertEqual(self.controls, [])

    def test_an_unknown_command_runs_nothing(self):
        self.assertEqual(self.post({"start": "db; rm -rf ~"}, path="/api/control")[0], 400)
        self.assertEqual(self.post(b"{not json", path="/api/control")[0], 400)
        self.assertEqual(self.controls, [])

    def test_one_command_at_a_time(self):
        self.busy = True
        status, body = self.post({"stop": "all"}, path="/api/control")
        self.assertEqual(status, 409)
        self.assertIn("sürüyor", body["error"])

    def test_the_status_comes_as_the_script_said(self):
        status, page = self.get("/api/status")
        self.assertEqual(status, 200)
        self.assertEqual(json.loads(page), self.status_body)

    def test_a_broken_status_does_not_show_the_scripts_output(self):
        self.status_fails = True
        try:
            urllib.request.urlopen(f"{self.base}/api/status")
            raise AssertionError("expected an error")
        except urllib.error.HTTPError as error:
            self.assertEqual(error.code, 502)
            self.assertNotIn("secret-output", error.read().decode())

    # ---- the phone's events (DEMO-05 PR4) ----

    def post_event(self, body, origin: str | None = None) -> int:
        """The phone's request carries no Origin (K3-A); the page's would."""
        data = body if isinstance(body, bytes) else json.dumps(body).encode()
        request = urllib.request.Request(f"{self.base}/api/event", data=data, method="POST",
                                         headers={"Content-Type": "application/json"})
        if origin is not None:
            request.add_header("Origin", self.base if origin == "same" else origin)
        try:
            with urllib.request.urlopen(request) as response:
                return response.status
        except urllib.error.HTTPError as error:
            return error.code

    def listen(self):
        stream = urllib.request.urlopen(f"{self.base}/api/events", timeout=5)
        self.addCleanup(stream.close)
        for _ in range(50):
            if self.events.listeners():
                break
            time.sleep(0.02)
        return stream

    @staticmethod
    def next_data(stream) -> str:
        """The next `data:` line, past the keep-alive comments."""
        while True:
            line = stream.readline().decode()
            if line.startswith("data: "):
                assert stream.readline() == b"\n"
                return line[len("data: "):].rstrip("\n")
            assert line in (": keep\n", "\n"), line

    def test_a_phone_event_reaches_the_page(self):
        stream = self.listen()
        self.assertEqual(stream.headers["Content-Type"], "text/event-stream")
        self.assertEqual(self.post_event({"type": "sent"}), 204)
        self.assertEqual(self.next_data(stream), '{"type": "sent"}')
        self.assertEqual(self.post_event(EventTests.ANSWERED), 204)
        self.assertEqual(json.loads(self.next_data(stream)), EventTests.ANSWERED)

    def test_the_page_itself_may_post_an_event_but_another_site_may_not(self):
        self.assertEqual(self.post_event({"type": "sent"}, origin="same"), 204)
        for origin in ("http://evil.example", "http://localhost:1"):
            with self.subTest(origin=origin):
                self.assertEqual(self.post_event({"type": "sent"}, origin=origin), 403)

    def test_a_refused_event_reaches_nobody(self):
        stream = self.listen()
        self.assertEqual(self.post_event({**EventTests.ANSWERED, "text": "Bu ay 8.241,40 TL"}), 400)
        self.assertEqual(self.post_event(b"{not json"), 400)
        self.assertEqual(self.post_event({"type": "tab", "tab": "x" * 600}), 400)
        self.assertEqual(self.post_event({"type": "tab", "tab": "home"}), 204)
        # The first data line is the one good event: nothing of the refused ones was passed on.
        self.assertEqual(self.next_data(stream), '{"type": "tab", "tab": "home"}')

    def test_an_event_leaves_nothing_of_itself_in_the_log(self):
        log = io.StringIO()
        with mock.patch.object(server.sys, "stderr", log):
            self.post_event(EventTests.ANSWERED)
            self.post_event({**EventTests.ANSWERED, "text": "Bu ay 8.241,40 TL"})
        self.assertIn("POST /api/event", log.getvalue())
        for leaked in ("get_spending_summary", "2140", "8.241,40"):
            self.assertNotIn(leaked, log.getvalue())

    def test_the_stream_is_kept_alive_while_the_phone_is_quiet(self):
        stream = self.listen()
        self.assertEqual(stream.readline(), b": keep\n")

    def test_only_the_slides_are_served(self):
        status, page = self.get("/")
        self.assertEqual(status, 200)
        self.assertIn("<title>", page)
        for path in ("/server.py", "/../todo.md", "/%2e%2e/todo.md", "/index.html/x", "/index-en.html", "/en/x"):
            with self.subTest(path=path):
                self.assertEqual(self.get(path)[0], 404)

    def test_the_english_slides_are_served_at_en(self):
        status, page = self.get("/en")
        self.assertEqual(status, 200)
        self.assertIn('<html lang="en">', page)
        self.assertIn('<html lang="tr">', self.get("/")[1])


if __name__ == "__main__":
    unittest.main()
