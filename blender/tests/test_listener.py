# SPDX-License-Identifier: GPL-3.0-or-later
"""The listener over real HTTP on 127.0.0.1, with the main-thread side (jobs.process_one) run by the test."""

import http.client
import json
import os
import shutil
import tempfile
import unittest

import bpy

import synthetic
from deadlock_tools_blender import jobs, listener
from deadlock_tools_blender.listener import Listener


class ListenerTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.temp = tempfile.mkdtemp(prefix="dt-listener-")
        cls.manifest = synthetic.write_package(os.path.join(cls.temp, "Testy_1"))

    @classmethod
    def tearDownClass(cls):
        shutil.rmtree(cls.temp, ignore_errors=True)

    def setUp(self):
        synthetic.reset()
        self.connection = os.path.join(self.temp, "data", "blender.json")
        self.listener = Listener(self.connection, {"addon_version": "test", "blender_version": bpy.app.version_string})
        self.listener.start()

    def tearDown(self):
        self.listener.stop()

    def call(self, method, path, body=None, token=True, headers=None, raw=None):
        conn = http.client.HTTPConnection(listener.HOST, self.listener.port, timeout=10)
        h = {"Content-Type": "application/json"}
        if token:
            h["Authorization"] = f"Bearer {self.listener.token if token is True else token}"
        h.update(headers or {})
        data = raw if raw is not None else (json.dumps(body).encode() if body is not None else None)
        try:
            conn.request(method, path, body=data, headers=h)
            response = conn.getresponse()
            text = response.read()
            return response.status, json.loads(text) if text else {}
        finally:
            conn.close()

    def test_the_connection_file_names_the_port_and_token(self):
        with open(self.connection, encoding="utf-8") as f:
            data = json.load(f)
        self.assertEqual(data["port"], self.listener.port)
        self.assertEqual(data["token"], self.listener.token)
        self.assertEqual(data["protocol"], 1)
        self.assertEqual(data["pid"], os.getpid())
        self.assertGreaterEqual(len(data["token"]), 40)

    def test_requests_without_the_right_token_are_refused(self):
        self.assertEqual(self.call("GET", "/v1/status", token=False)[0], 401)
        self.assertEqual(self.call("GET", "/v1/status", token="guess")[0], 401)
        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest}, token=False)
        self.assertEqual(status, 401)
        self.assertEqual(self.listener.queued(), 0)

    def test_web_pages_and_other_hosts_are_refused(self):
        self.assertEqual(self.call("GET", "/v1/status", headers={"Origin": "https://example.com"})[0], 403)
        self.assertEqual(self.call("GET", "/v1/status", headers={"Host": f"evil.example:{self.listener.port}"})[0], 403)
        self.assertEqual(self.call("GET", "/v1/status", headers={"Host": f"localhost:{self.listener.port}"})[0], 200)

    def test_status(self):
        status, body = self.call("GET", "/v1/status")
        self.assertEqual(status, 200)
        self.assertEqual((body["protocol"], body["addon_version"], body["queued"]), (1, "test", 0))

    def test_only_a_valid_manifest_json_is_accepted(self):
        folder = os.path.dirname(self.manifest)
        broken = os.path.join(self.temp, "newer")
        os.makedirs(broken, exist_ok=True)
        synthetic.write_manifest(broken, dict(synthetic.manifest(), schema=2))
        cases = {
            os.path.join(folder, "testy.gltf"): "Only a manifest.json",
            "Testy_1/manifest.json": "must be absolute",
            os.path.join(self.temp, "missing", "manifest.json"): "No such file",
            os.path.join(broken, "manifest.json"): "update the add-on",
        }
        for path, expected in cases.items():
            with self.subTest(path=path):
                status, body = self.call("POST", "/v1/import", {"manifest": path, "wait": 0})
                self.assertEqual(status, 400)
                self.assertIn(expected, body["error"])
        self.assertEqual(self.call("POST", "/v1/import", {"manifest": self.manifest, "frame_rate": "fast"})[0], 400)
        self.assertEqual(self.call("POST", "/v1/import", raw=b"x" * (listener.MAX_BODY_BYTES + 1))[0], 413)
        self.assertEqual(self.call("POST", "/v1/import", {"manifest": self.manifest}, headers={"Content-Type": "text/plain"})[0], 415)
        self.assertEqual(self.call("POST", "/v1/import", raw=b"{nope")[0], 400)
        self.assertEqual(self.call("GET", "/v1/anything")[0], 404)
        self.assertEqual(self.call("DELETE", "/v1/import")[0], 405)
        self.assertEqual(self.listener.queued(), 0)

    def test_an_import_is_queued_then_run_on_the_main_thread(self):
        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})
        self.assertEqual(status, 202)
        self.assertEqual(body["status"], "queued")
        self.assertEqual(len(bpy.data.objects), 0, "the listener thread never imports by itself")

        job = jobs.process_one(self.listener)
        self.assertIsNotNone(job)
        status, body = self.call("GET", f"/v1/jobs/{body['job']}")
        self.assertEqual(status, 200)
        self.assertEqual(body["status"], "imported")
        self.assertEqual((body["collection"], body["actions"], body["start_action"]), ("Testy", 4, "Testy | weapon_stand_idle"))
        self.assertIsNone(jobs.process_one(self.listener))
        self.assertEqual(self.call("GET", "/v1/jobs/999")[0], 404)

    def test_the_import_options_reach_the_importer(self):
        for wrong in ({"bones": "sideways"}, {"at_cursor": "yes"}, {"fit_timeline": 1}):
            self.assertEqual(self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0, **wrong})[0], 400, wrong)
        self.assertEqual(self.listener.queued(), 0)

        bpy.context.scene.cursor.location = (0, 4, 0)
        self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0, "bones": "connected", "at_cursor": True,
                                         "fit_timeline": False})
        job = jobs.process_one(self.listener)
        self.assertEqual(job.state["status"], "imported", job.state)
        rig = bpy.data.objects[job.state["rig"]]
        self.assertAlmostEqual(rig.matrix_world.translation.y, 4, places=4)
        self.assertFalse(rig.deadlock_tools.fit_timeline)

    def test_a_frame_rate_question_comes_back_to_the_app(self):
        empty = bpy.data.objects.new("animated", None)
        bpy.context.scene.collection.objects.link(empty)
        empty.keyframe_insert("location", frame=1)
        bpy.context.scene.render.fps = 24
        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})
        jobs.process_one(self.listener)
        body = self.call("GET", f"/v1/jobs/{body['job']}")[1]
        self.assertEqual(body["status"], "needs_answer")
        self.assertEqual((body["scene_fps"], body["clip_fps"]), (24, 30))
        self.assertEqual(bpy.context.scene.deadlock_tools.pending_manifest, self.manifest, "the panel shows the question")

        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "frame_rate": "keep", "wait": 0})
        jobs.process_one(self.listener)
        self.assertEqual(self.call("GET", f"/v1/jobs/{body['job']}")[1]["status"], "imported")
        self.assertEqual(bpy.context.scene.render.fps, 24)

    def test_a_full_queue_says_busy(self):
        for _ in range(listener.MAX_QUEUE):
            self.assertEqual(self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})[0], 202)
        status, body = self.call("POST", "/v1/import", {"manifest": self.manifest, "wait": 0})
        self.assertEqual(status, 503)
        self.assertIn("busy", body["error"])

    def test_stopping_removes_only_our_own_connection_file(self):
        self.listener.stop()
        self.assertFalse(os.path.exists(self.connection))

        self.listener.start()
        with open(self.connection, "w", encoding="utf-8") as f:
            json.dump({"port": 1, "token": "another blender"}, f)
        self.listener.stop()
        self.assertTrue(os.path.exists(self.connection), "a file another Blender wrote stays")


if __name__ == "__main__":
    unittest.main()
