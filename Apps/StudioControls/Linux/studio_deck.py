"""Exchange small, ticketed messages with the user's D200H controller."""
import json
import os
from pathlib import Path
import time
import uuid

from lab_titles import atomic_bytes


def bridge_root():
    for name in ("XDG_RUNTIME_DIR", "XDG_CACHE_HOME"):
        value = os.environ.get(name)
        if value and Path(value).is_absolute():
            return Path(value) / "vibekit/studio-deck"
    return Path.home() / ".cache/vibekit/studio-deck"


class StudioDeck:
    def __init__(self, panel):
        self.panel = panel
        self.root = bridge_root()
        self.settings = panel.workflow_directory / "studio-deck.json"
        self.instance = str(uuid.uuid4())
        self.run = 0
        self.identity = None
        self.previous = None
        self.written = 0.0
        self.enabled = False
        try:
            self.enabled = json.loads(self.settings.read_text(encoding="utf-8")).get("enabled") is True
        except (OSError, ValueError, AttributeError):
            pass

    def set_enabled(self, enabled):
        try:
            atomic_bytes(self.settings, json.dumps({"enabled": enabled}).encode())
            self.enabled = enabled
            if not enabled:
                self.clear()
        except OSError:
            self.panel.result_note.set_label(self.panel.localizer.text("Could not save deck settings."))
            self.panel.live_desk.deck_option.set_active(self.enabled)

    def clear(self):
        if self.previous is not None:
            try:
                path = self.root / "state.json"
                if json.loads(path.read_bytes()).get("instance") == self.instance:
                    path.unlink(missing_ok=True)
            except (OSError, ValueError, AttributeError):
                pass
            self.previous = None
            self.instance = str(uuid.uuid4())

    @staticmethod
    def fresh(path, seconds):
        try:
            return 0 <= time.time() - path.stat().st_mtime <= seconds
        except OSError:
            return False

    def snapshot(self):
        p = self.panel
        flow = p.workflow
        player = flow.player if flow else None
        active = bool(flow and flow.active and player.state in ("running", "paused", "switching"))
        online = (p.obs_connected and p.observed.get("isFresh", False)
                  and time.monotonic() - getattr(p, "deck_obs_seen", 0) <= 5
                  and (not active or player.mode == "live"))
        recording = bool(online and p.recording)
        privacy = bool(online and p.privacy_active)
        if not active and not recording and not privacy:
            return None
        identity = (active, recording, id(player.steps) if active else 0)
        if self.identity != identity:
            self.identity = identity
            self.run += 1
        up_next = ""
        if active and 0 <= player.index + 1 < len(player.steps):
            up_next = flow.scene_title(player.steps[player.index + 1]["scene"])
        level = None
        if recording and not p.paused:
            level = (getattr(player, "microphone_level", None) if active else None) or p.observed.get("microphoneLevel")
        return dict(version=1, instance=self.instance, run=self.run, ticket=player.ticket if player else 0,
                    seconds=player.remaining if active else 0, next=up_next, italian=p.localizer.language == "it",
                    paused=bool(active and player.state == "paused"),
                    running=bool(active and player.state == "running" and player.mode != "timer" and player.remaining > 0),
                    recording=recording, recordingPaused=bool(recording and p.paused),
                    micMuted=p.audio_mutes.get("Mic/Aux") if online and p.commands.get("audioAvailable", {}).get("Mic/Aux") else None,
                    privacyAvailable=bool(online and p.can_toggle_privacy), privacyActive=privacy,
                    takePauseAvailable=bool(recording and p.can_pause_recording),
                    retakeAvailable=bool(online and p.can_mark_retake), retakeCount=p.observed.get("retakeCount", 0) if recording else 0,
                    micLevel=level,
                    goalDeltaSeconds=getattr(player, "five_minute_offset", None) if active else None)

    def tick(self):
        if self.panel.closing:
            self.clear()
            return False
        present = self.fresh(self.root / "dock-v1", 3)
        self.panel.live_desk.deck_option.set_visible(present or self.enabled)
        snapshot = self.snapshot() if self.enabled and present else None
        if snapshot is None:
            self.clear()
            self.identity = None
            return True
        try:
            if self.previous != snapshot or time.monotonic() - self.written >= 1:
                atomic_bytes(self.root / "state.json", json.dumps(snapshot).encode())
                self.written = time.monotonic()
                self.previous = snapshot
            for file in sorted(self.root.glob("action-*.json"))[:32]:
                packet = None
                try:
                    if self.fresh(file, 2) and not file.is_symlink() and file.stat().st_size <= 1024:
                        packet = json.loads(file.read_bytes())
                except (OSError, ValueError):
                    pass
                file.unlink(missing_ok=True)
                current = self.snapshot()
                if (isinstance(packet, dict) and current
                        and type(packet.get("run")) is int and type(packet.get("ticket")) is int
                        and all(packet.get(k) == current[k] for k in ("instance", "run", "ticket"))):
                    self.handle(packet.get("action"), current)
        except OSError:
            self.clear()
        return True

    def handle(self, action, s):
        p, flow = self.panel, self.panel.workflow
        if action in ("add10", "add20") and s["running"]:
            flow.player._command("playerExtend", seconds=10 if action == "add10" else 20)
            flow.display()
        elif action == "next" and s["running"]:
            flow.next_step()
        elif (action == "pause" and not s["recording"] and flow and flow.active and flow.can_toggle_take_pause
              and (flow.player.mode != "live" or not p.recording)):
            flow.toggle_pause()
        elif action in ("pauseTake", "resumeTake") and s["takePauseAvailable"] and s["recordingPaused"] == (action == "resumeTake"):
            p.manual_pause()
        elif action == "retake" and s["retakeAvailable"]:
            p.mark_retake()
        elif action in ("privacy", "enterPrivacy", "exitPrivacy") and s["privacyAvailable"] and s["privacyActive"] == (action == "exitPrivacy"):
            p.toggle_privacy()
        elif action == "mic" and s["micMuted"] is not None and p.commands.get("audioAvailable", {}).get("Mic/Aux"):
            p.perform(p.obs.mute_audio, "Mic/Aux", not s["micMuted"])
        elif action == "stop" and s["recording"] and p.commands.get("canStop"):
            p.request_stop()
