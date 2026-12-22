# SPDX-License-Identifier: MIT
"""The listener over real HTTP on 127.0.0.1. The game-thread side is played by the test (listener.take)."""

import http.client
import json
import os
import shutil
import tempfile
import threading
import unittest

import fixture
from deadlock_tools_unreal import listener
from deadlock_tools_unreal.listener import Listener

INFO = {"plugin_version": "test", "engine_version": "5.8.4", "project": "Demo", "project_file": r"C:\Demo\Demo.uproject"}


class ListenerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.mkdtemp(prefix="dt-unreal-listener-")
        cls.manifest = fixture.write(os.path.join(cls.temp, "Testy_1"))

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.temp, ignore_errors=True)

    def setUp(self):
        self.connection = os.path.join(self.temp, "data", "unreal.json")
        self.listener = Listener(self.connection, INFO)
        self.listener.start()

    def tearDown(self):
        self.listener.stop()

    def call(self, method, path, body=None, token=True, headers=None):
        conn = http.client.HTTPConnection(listener.HOST, self.listener.port, timeout=10)
        h = {"Content-Type": "application/json"}
        if token:
            h["Authorization"] = f"Bearer {self.listener.token if token is True else token}"
        h.update(headers or {})
        try:
            conn.request(method, path, body=json.dumps(body).encode() if body is not None else None, headers=h)
            response = conn.getresponse()
            text = response.read()
            return response.status, json.loads(text) if text else {}
        finally:
            conn.close()

    def test_the_connection_file_names_the_port_the_token_and_the_project(self):
        with open(self.connection, encoding="utf-8") as f:
            data = json.load(f)
        self.assertEqual((data["protocol"], data["port"], data["token"]), (1, self.listener.port, self.listener.token))
        self.assertEqual((data["pid"], data["project"], data["engine_version"]), (os.getpid(), "Demo", "5.8.4"))
        self.assertEqual(data["project_file"], INFO["project_file"])

    def test_requests_without_the_right_token_are_refused(self):
        self.assertEqual(self.call("GET", "/v1/status", token=False)[0], 401)
        self.assertEqual(self.call("GET", "/v1/status", token="wrong")[0], 401)

    def test_web_pages_and_other_hosts_are_refused(self):
        self.assertEqual(self.call("GET", "/v1/status", headers={"Origin": "https://example.com"})[0], 403)
        self.assertEqual(self.call("GET", "/v1/status", headers={"Host": "example.com"})[0], 403)

    def test_status_names_the_project_and_says_when_an_import_runs(self):
        status, body = self.call("GET", "/v1/status")
        self.assertEqual(status, 200)
        self.assertEqual(body, {"protocol": 1, "plugin_version": "test", "engine_version": "5.8.4", "project": "Demo",
                                "queued": 0, "busy": False})
        self.listener.busy = True
        self.assertTrue(self.call("GET", "/v1/status")[1]["busy"])

    def test_only_a_valid_manifest_json_is_accepted(self):
        for manifest, reason in ((None, "No manifest path"), ("manifest.json", "must be absolute"),
                                 (os.path.join(self.temp, "Testy_1", "testy.gltf"), "Only a manifest.json"),
                                 (os.path.join(self.temp, "nowhere", "manifest.json"), "No such file")):
            status, body = self.call("POST", "/v1/import", {"manifest": manifest, "wait": 0})
            self.assertEqual((status, body["status"]), (400, "failed"), manifest)
            self.assertIn(reason, body["error"])
        self.assertEqual(self.listener.queued(), 0)

    def test_a_destination_outside_the_project_content_is_refused(self):
        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "destination": "/Engine/Heroes", "wait": 0})
        self.assertEqual(status, 400)
        self.assertIn("under /Game", body["error"])

    def test_an_import_is_queued_then_answered_when_the_game_thread_finishes_it(self):
        answer = {}

        def send():
            answer["reply"] = self.call("POST", "/v1/import", {"manifest": self.manifest, "destination": "/Game/Heroes", "wait": 10})

        thread = threading.Thread(target=send)
        thread.start()
        job = None
        for _ in range(200):
            job = self.listener.take()
            if job is not None:
                break
            threading.Event().wait(0.02)
        self.assertIsNotNone(job, "the request never reached the queue")
        self.assertEqual(job.options, {"destination": "/Game/Heroes"})
        self.assertEqual(job.package.hero_name, "Mo & Krill")
        self.assertEqual(self.call("GET", f"/v1/jobs/{job.id}")[1]["status"], "running")
        job.finish({"status": "imported", "hero": "Mo & Krill", "animations": 3})
        thread.join(10)
        status, body = answer["reply"]
        self.assertEqual((status, body["status"], body["animations"], body["job"]), (200, "imported", 3, job.id))

    def test_a_request_that_cannot_wait_gets_its_job_number(self):
        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})
        self.assertEqual((status, body["status"]), (202, "queued"))
        self.assertEqual(self.call("GET", f"/v1/jobs/{body['job']}")[1]["status"], "queued")
        self.assertEqual(self.call("GET", "/v1/jobs/999")[0], 404)

    def test_a_full_queue_says_busy(self):
        for _ in range(listener.MAX_QUEUE):
            self.assertEqual(self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})[0], 202)
        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})
        self.assertEqual(status, 503)
        self.assertIn("busy", body["error"])

    def test_stopping_answers_waiting_jobs_and_removes_only_our_own_connection_file(self):
        _, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})
        job = self.listener.job(body["job"])
        self.listener.stop()
        self.assertEqual(job.state["status"], "failed")
        self.assertFalse(os.path.exists(self.connection))

        other = Listener(self.connection, INFO)
        other.start()
        try:
            with open(self.connection, "w", encoding="utf-8") as f:
                json.dump({"token": "another editor's"}, f)
            other.stop()
            self.assertTrue(os.path.exists(self.connection), "a file another editor wrote must stay")
        finally:
            other.stop()
