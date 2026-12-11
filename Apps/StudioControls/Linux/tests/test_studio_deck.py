"""Exercise the Studio Controls side of the deck exchange with a synthetic panel."""

import json
import os
import tempfile
import time
import unittest
from pathlib import Path
from types import SimpleNamespace
from unittest.mock import Mock, patch

from studio_deck import StudioDeck, bridge_root


class StudioDeckTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        runtime = Path(temporary.name)
        environment = patch.dict(os.environ, {"XDG_RUNTIME_DIR": str(runtime)})
        environment.start()
        self.addCleanup(environment.stop)
        self.player = SimpleNamespace(state="running", mode="live", steps=[{"scene": "Intro"}, {"scene": "Demo"}],
                                      index=0, ticket=14, remaining=24, five_minute_offset=20, microphone_level="clip")
        self.panel = SimpleNamespace(
            workflow_directory=runtime, closing=False, obs_connected=True, recording=True, paused=False,
            deck_obs_seen=time.monotonic(), observed={"isFresh": True, "retakeCount": 0},
            audio_mutes={"Mic/Aux": False}, commands={"canStop": True, "audioAvailable": {"Mic/Aux": True}},
            can_toggle_privacy=True, privacy_active=False, can_pause_recording=True, can_mark_retake=True,
            workflow=SimpleNamespace(player=self.player, active=True, scene_title=lambda scene: scene,
                                     can_toggle_take_pause=True, toggle_pause=Mock()),
            localizer=SimpleNamespace(language="it"),
            live_desk=SimpleNamespace(deck_option=SimpleNamespace(set_visible=Mock())),
            manual_pause=Mock(), toggle_privacy=Mock(), mark_retake=Mock(),
        )
        self.deck = StudioDeck(self.panel)
        self.deck.root.mkdir(parents=True)
        (self.deck.root / "dock-v1").write_text("D200H\n", encoding="ascii")
        self.deck.set_enabled(True)
        self.state_path = self.deck.root / "state.json"

    def state(self):
        self.deck.tick()
        return json.loads(self.state_path.read_bytes())

    def submit(self, action, state=None, *, age=0, **overrides):
        s = state or self.state()
        packet = dict(instance=s["instance"], ticket=s["ticket"], run=s["run"], action=action)
        packet.update(overrides)
        file = self.deck.root / "action-synthetic.json"
        file.write_text(json.dumps(packet), encoding="utf-8")
        if age:
            timestamp = time.time() - age
            os.utime(file, (timestamp, timestamp))
        self.deck.tick()
        self.assertFalse(file.exists())

    def test_active_take_reports_marker_forecast_and_fresh_microphone(self):
        self.panel.mark_retake.side_effect = lambda: self.panel.observed.update(retakeCount=1)
        state = self.state()
        self.assertEqual((state["next"], state["seconds"], state["micLevel"], state["goalDeltaSeconds"]),
                         ("Demo", 24, "clip", 20))
        self.submit("retake", state)
        self.assertEqual(self.state()["retakeCount"], 1)
        self.panel.mark_retake.assert_called_once()
        self.panel.deck_obs_seen -= 8
        stale = self.state()
        self.assertFalse(stale["takePauseAvailable"] or stale["retakeAvailable"] or stale["privacyAvailable"])
        self.assertIsNone(stale["micLevel"])
        self.assertIsNone(stale["micMuted"])
        self.submit("pause", stale)
        self.panel.workflow.toggle_pause.assert_not_called()

    def test_explicit_pause_and_return_privacy_are_directional(self):
        s = self.state()
        self.submit("resumeTake", s)
        self.submit("pause", s)  # A timer-only command cannot move the recorder.
        self.panel.manual_pause.assert_not_called()
        self.submit("pauseTake", s)
        self.panel.manual_pause.assert_called_once()
        self.panel.paused = True
        self.submit("pauseTake", s)
        self.submit("resumeTake")
        self.assertEqual(self.panel.manual_pause.call_count, 2)
        self.assertIsNone(self.state()["micLevel"])
        self.submit("exitPrivacy")
        self.panel.toggle_privacy.assert_not_called()
        self.submit("enterPrivacy")
        self.panel.privacy_active = True
        self.panel.workflow.active = False
        self.panel.recording = False
        self.assertTrue(self.state()["privacyActive"])
        self.submit("enterPrivacy")
        self.submit("exitPrivacy")
        self.assertEqual(self.panel.toggle_privacy.call_count, 2)

    def test_old_run_step_instance_or_expired_message_cannot_mark_the_take(self):
        s = self.state()
        self.submit("retake", s, run=s["run"] - 1)
        self.submit("retake", s, run=True)
        self.submit("retake", s, instance="other")
        self.submit("retake", s, age=5)
        self.player.ticket += 1
        self.submit("retake", s)
        self.panel.mark_retake.assert_not_called()
        self.submit("retake")
        self.deck.tick()
        self.panel.mark_retake.assert_called_once()

    def test_rehearsal_is_timer_only_and_uses_absolute_xdg_root(self):
        self.player.mode = "rehearsal"
        s = self.state()
        self.assertTrue(s["running"])
        self.assertFalse(s["recording"] or s["retakeAvailable"])
        self.assertIsNone(s["micLevel"])
        self.submit("pause", s)
        self.panel.workflow.toggle_pause.assert_called_once()
        with patch.dict(os.environ, {"XDG_RUNTIME_DIR": "relative", "XDG_CACHE_HOME": str(self.deck.root.parent)}):
            self.assertEqual(bridge_root(), self.deck.root.parent / "vibekit/studio-deck")
