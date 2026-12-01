"""GTK binding for one process-local Studio Controls core session."""

import json
import os
import shutil
import subprocess
import threading
import time
from concurrent.futures import Future, TimeoutError
from itertools import count
from pathlib import Path
from uuid import uuid4



RUNTIME_HELP = (
    "Studio Controls requires Microsoft .NET Runtime 10. "
    "Install it from https://dotnet.microsoft.com/en-us/download/dotnet/10.0."
)


def host_command():
    root = Path(__file__).resolve().parent.parent
    assembly = root / "CoreHost/StudioControls.Host.dll"
    if not assembly.is_file():
        assembly = root / "artifacts/core-host/StudioControls.Host.dll"
    if not assembly.is_file():
        raise BridgeError("Build the shared model with python3 scripts/build_core_host.py.")
    dotnet = shutil.which("dotnet")
    if not dotnet:
        raise BridgeError(RUNTIME_HELP)
    return [dotnet, str(assembly)]


class BridgeError(ValueError):
    """A rejected command, with a snapshot for rendering its outcome."""


class OBSConnectionError(BridgeError):
    def __init__(self, message, request_sent=False):
        super().__init__(message)
        self.request_sent = request_sent


class WorkflowTransitionRecoveryError(BridgeError):
    pass


class Bridge:
    """Multiplex requests so a blocked OBS action cannot delay a local Stop intent."""

    def __init__(self, synthetic=False):
        self.synthetic = synthetic
        self._ids = count(1)
        self._lock = threading.Lock()
        self._pending = {}
        self._process = None
        self._closed = False
        self.presentation = {}

    def _start(self):
        process_options = {"umask": 0o077} if os.name == "posix" else {}
        self._process = subprocess.Popen(
            host_command() + (["--synthetic"] if self.synthetic else []), stdin=subprocess.PIPE, stdout=subprocess.PIPE,
            encoding="utf-8", bufsize=1, **process_options,
        )
        threading.Thread(target=self._read, args=(self._process,), daemon=True).start()

    def _read(self, process):
        try:
            for line in process.stdout:
                reply = json.loads(line)
                with self._lock:
                    view = reply.get("presentation")
                    if view and view["revision"] > self.presentation.get("revision", 0):
                        self.presentation = view
                    future = self._pending.pop(reply["id"], None)
                if future is None:
                    continue
                if "error" in reply:
                    kind = reply["error"]
                    if kind == "ObsConnectionException":
                        error = OBSConnectionError(reply["message"], reply["requestSent"])
                    elif kind == "WorkflowTransitionRecoveryException":
                        error = WorkflowTransitionRecoveryError(reply["message"])
                    else:
                        error = BridgeError(reply["message"])
                    error.missing_scene = reply.get("missingScene")
                    error.step_index = reply.get("stepIndex")
                    error.live_snapshot = reply.get("liveSnapshot")
                    future.set_exception(error)
                else:
                    future.set_result(reply["value"])
        finally:
            with self._lock:
                pending, self._pending = self._pending, {}
                self._closed = True
                self.presentation = {}
            for future in pending.values():
                future.set_exception(OBSConnectionError(
                    "The Studio Controls model stopped. Check OBS before restarting. " + RUNTIME_HELP,
                    request_sent=True,
                ))

    def call(self, command, args, cancel=None):
        with self._lock:
            if self._closed:
                raise OBSConnectionError("The Studio Controls model is closed.")
            cold = self._process is None
            if cold:
                self._start()
            request_id = next(self._ids)
            message = json.dumps(dict(id=request_id, command=command, args=args), allow_nan=False)
            future = self._pending[request_id] = Future()
            try:
                self._process.stdin.write(message + "\n")
                self._process.stdin.flush()
            except OSError as error:
                self._pending.pop(request_id)
                raise OBSConnectionError("The model pipe closed.", True) from error
        local = command.startswith("player") or command in {"snapshot", "commands", "cueBegin", "cueCancel"}
        deadline = time.monotonic() + (.25 if local and not cold else 50)
        cancellation_sent = False
        while True:
            try:
                return future.result(timeout=.05 if cancel is not None else max(0, deadline - time.monotonic()))
            except TimeoutError:
                expired = time.monotonic() >= deadline
                if not cancellation_sent and (expired or (cancel is not None and cancel.is_set())):
                    with self._lock:
                        if request_id in self._pending and not self._closed:
                            self._process.stdin.write(json.dumps(dict(id=request_id, command="cancel", args={})) + "\n")
                            self._process.stdin.flush()
                    cancellation_sent = True
                if expired:
                    raise OBSConnectionError("The model did not confirm the command. Check OBS.", True)

    def close(self):
        with self._lock:
            self._closed = True
            process = self._process
            if process is None:
                return
            process.stdin.close()
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait()
        process.stdout.close()


class RecordCountdown:
    """The core owns the countdown ticket and checks the final recording destination."""
    def __init__(self, obs, scene):
        self.obs = obs
        self.scene = scene
        self.id = str(uuid4())
        self.cancelled = False

    def begin(self):
        return not self.cancelled and self.obs.live("cueBegin", id=self.id)

    def cancel(self):
        if self.cancelled:
            return False
        self.cancelled = True
        self.obs.live("cueCancel", id=self.id)
        return True


class OBS:
    def __init__(self, config_path=None, assets_root=None, *, synthetic=False):
        self.config_path = Path(config_path or Path.home() / ".config/obs-studio/plugin_config/obs-websocket/config.json")
        self.title_config = Path.home() / ".config/umbertogiacobbi/lab-titles.json"
        self._assets_root = assets_root
        self._bridge = Bridge(synthetic)
        self._connected = False

    @property
    def assets_root(self):
        if self._assets_root is None:
            from studio_paths import working_assets
            self._assets_root = working_assets()
        return self._assets_root

    def select_card_project(self, root, settings):
        self._assets_root, self.title_config = root, settings

    @property
    def cached_snapshot(self):
        return self._bridge.presentation.get("snapshot")

    def cached_commands(self, connecting=False, commandBusy=False, takeoverPending=False, countdownPending=False):
        table = self._bridge.presentation.get("commands")
        if not table:
            return {}
        mask = int(connecting) | int(commandBusy) << 1 | int(takeoverPending) << 2 | int(countdownPending) << 3
        return table[mask]

    def live(self, command, **args):
        return self._bridge.call(command, args)

    def close(self):
        self._bridge.close()

    def _obs(self, command, *, cancel=None, **args):
        try:
            return self._bridge.call(command, args, cancel)
        except OBSConnectionError:
            self._connected = False
            raise

    @staticmethod
    def _status(result):
        status = result["status"]
        return dict(
            status, currentProgramSceneName=status["sceneName"], outputActive=status["isRecording"],
            outputPaused=status["isPaused"], outputTimecode=status["timecode"],
            statusFresh=status["isFresh"], liveSnapshot=result["liveSnapshot"],
        )

    def status(self):
        if not self._connected:
            config = json.loads(self.config_path.read_text())
            self._obs("connect", port=config["server_port"], password=config.get("server_password", ""))
            self._connected = True
        return self._status(self._obs("status"))

    def scene(self, name):
        return self._status(self._obs("scene", name=name))

    def record(self, start):
        return self._status(self._obs("start" if start else "stop"))

    def pause(self, paused):
        return self._status(self._obs("pause", paused=paused))

    def take_pause(self, paused, scene, cancel):
        return self._status(self._obs("takePause", paused=paused, scene=scene, cancel=cancel))

    def privacy(self, enabled):
        return self._status(self._obs("privacy", enabled=enabled))

    def mute_audio(self, name, muted):
        return self._status(self._obs("mute", name=name, muted=muted))

    def blur(self, enabled):
        return self._status(self._obs("blur", enabled=enabled))

    def blur_intensity(self, value):
        return self._status(self._obs("blurIntensity", intensity=int(value)))

    def vignette(self, key, enabled, strength):
        return self._status(self._obs("vignette", key=key, enabled=enabled, strength=strength))

    def frame_screen(self, scene, item_id, zoom, x, y):
        return self._obs("frame", scene=scene, itemId=item_id, zoom=zoom, x=x, y=y)

    def apply_titles(self, values, prepared=False):
        if not prepared:
            from lab_titles import prepare_cards
            values = prepare_cards(values, root=self.assets_root, config_path=self.title_config)
        return self._status(self._obs("applyProject", project=values, assets=str(self.assets_root)))

    def make_record_cue(self, scene):
        return RecordCountdown(self, scene)

    def recording_target(self, cue):
        if cue.cancelled:
            raise BridgeError("Recording countdown cancelled.")
        return self._obs("cueTarget", id=cue.id, scene=cue.scene)

    def record_after_countdown(self, cue, _target):
        if cue.cancelled:
            raise BridgeError("Recording countdown cancelled.")
        return self._status(self._obs("cueStart", id=cue.id))

    def workflow_preflight(self, required, transitions=()):
        result = self._obs("preflight", scenes=list(required), transitions=list(transitions))
        return self, result["session"], result["sceneName"], result["isRecording"]

    def workflow_switch(self, session, expected, scene, cancel, recording, transition="default"):
        if cancel.is_set():
            return None
        result = self._obs("workflowSwitch", session=session[1], expected=expected, scene=scene,
                           transition=transition, cancel=cancel)
        return result["sceneName"], result["isRecording"]


class StudioPlayback:
    """GTK renders this projection. Timing, sequencing and tickets belong to WorkflowPlayer."""
    def __init__(self, obs):
        self.obs = obs
        self.steps = []
        self._read(obs.live("playerTick"))

    def _read(self, value):
        self.mode = "timer" if value["mode"] == "free" else value["mode"]
        self.state, self.reason = value["state"], value["reason"]
        self.index = value["index"]
        self.ticket = value["ticket"]
        self.remaining, self.total_remaining = value["remainingSeconds"], value["totalRemainingSeconds"]
        self.five_minute_offset = value.get("fiveMinuteOffsetSeconds")
        self.microphone_level = value.get("microphoneLevel")
        self.pending = (value["ticket"], value["current"]["scene"]) if self.state == "switching" else None

    def _command(self, name, **args):
        self._read(self.obs.live(name, **args))

    def start(self, steps, live=False):
        workflow = dict(id=str(uuid4()), name="Playback", targetSeconds=None, steps=steps)
        self._command("playerStart", workflow=workflow, live=live)
        self.steps = list(steps)

    def start_timer(self, seconds):
        self._command("playerFree", seconds=seconds)
        self.steps = []

    def is_pending(self, token):
        return self.pending is not None and token == self.pending[0]

    def confirm(self, token, scene):
        if self.is_pending(token) and scene == self.pending[1]:
            self._command("playerConfirm", ticket=token)
        elif self.is_pending(token):
            self.fail(token, "The active OBS scene changed. Playback stopped.")

    def fail(self, token, reason):
        self._command("playerFail", ticket=token, reason=reason)

    def observe(self, scene):
        self._command("playerObserve", scene=scene)

    def tick(self): self._command("playerTick")
    def next(self): self._command("playerNext")
    def pause(self): self._command("playerPause")
    def resume(self): self._command("playerResume")

    def stop(self, reason=""):
        self._command("playerStop", reason=reason)
        self.steps = []
