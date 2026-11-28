"""Exercise the GTK wire adapter with its real shared model and no OBS, desktop or camera."""

import json
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path
import tempfile
import unittest

from studio_bridge import BridgeError, OBS, StudioPlayback
from workflows import StudioLibrary, new_step


class StudioBridgeTests(unittest.TestCase):
    def setUp(self):
        self.obs = OBS(synthetic=True)
        self.addCleanup(self.obs.close)

    def test_request_stop_once_and_preserve_unknown_outcome(self):
        state = dict(sceneName="Intro", isRecording=True, isFresh=True, connectionAvailable=True)
        self.obs.live("observeTestStatus", status=state)
        with ThreadPoolExecutor(2) as workers:
            replies = list(workers.map(lambda _: self.obs.live("requestStop"), range(2)))
        self.assertCountEqual(replies, [True, False])
        uncertain = self.obs.live("failTestStop", uncertain=True)
        self.assertEqual(uncertain["stopPhase"], "uncertain")
        self.assertFalse(uncertain["canStop"])
        self.assertFalse(self.obs.live("requestStop"))
        self.obs.live("observeTestStatus", status=state)
        self.assertTrue(self.obs.live("requestStop"))
        confirmed = self.obs.live("confirmTestStop", status={
            "isRecording": False, "isFresh": True, "outputPath": "synthetic.mkv",
        })
        self.assertEqual(confirmed["stopPhase"], "confirmed")
        self.assertEqual(confirmed["savedPath"], "synthetic.mkv")

    def test_native_projection_uses_shared_clock_and_ignores_old_tickets(self):
        player = StudioPlayback(self.obs)
        steps = [new_step("Intro", 15), new_step("Thank you", 30, transition="fade")]
        player.start(steps, live=True)
        ticket, scene = player.pending
        player.confirm(ticket, scene)
        self.assertEqual((player.index, player.state), (0, "running"))
        player.next()
        second = player.pending
        player.confirm(ticket, scene)
        self.assertEqual(second, player.pending)
        player.confirm(*second)
        player.pause()
        player.observe("Different scene")
        self.assertEqual(player.state, "stopped")
        self.assertIsNone(player.pending)

    def test_shared_library_refuses_stale_writer_and_recovers_editor_draft(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = Path(tmp) / "library.json"
            library = StudioLibrary(path, "Demo", bridge=self.obs)
            library.save()
            second = OBS(synthetic=True)
            self.addCleanup(second.close)
            stale = StudioLibrary(path, "Ignored", bridge=second)
            previous = json.loads(path.read_text())
            library.project["workflows"][0]["steps"] = [new_step("Detail", 30, "Show the knob")]
            copy = library.create_workflow("Alternate", library.project["workflows"][0])
            self.assertNotEqual(copy["steps"][0]["id"], library.project["workflows"][0]["steps"][0]["id"])
            with self.assertRaisesRegex(BridgeError, "changed on disk"):
                stale.create_project("Stale")
            self.assertEqual(stale.data, previous)
            expected = json.loads(path.read_text())
            library.project["workflows"][0]["steps"].append(new_step("Missing"))
            with self.assertRaises(BridgeError):
                library.save()
            self.assertEqual(json.loads(path.read_text()), expected)
            self.assertEqual(library.data, expected)

    def test_fake_session_has_no_access_to_obs(self):
        with self.assertRaisesRegex(BridgeError, "does not contact OBS"):
            self.obs.live("connect", port=4455, password="")
