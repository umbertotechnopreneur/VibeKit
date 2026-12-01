//! Local Studio Controls companion display. The controller remains the only HID writer.
use super::{Controller, CLOCK_KEY, NEXT_KEY};
use crate::{art, dock::{ButtonEvent, Dock}};
use anyhow::Result;
use serde::{Deserialize, Serialize};
use std::{
    fs,
    path::{Path, PathBuf},
    time::{Duration, Instant},
};

#[derive(Clone, Deserialize, PartialEq)]
#[serde(rename_all = "camelCase")]
struct Snapshot {
    version: u8,
    instance: String,
    run: u64,
    ticket: u64,
    seconds: u32,
    next: String,
    italian: bool,
    paused: bool,
    running: bool,
    recording: bool,
    recording_paused: bool,
    mic_muted: Option<bool>,
    privacy_available: bool,
    take_pause_available: Option<bool>,
    privacy_active: Option<bool>,
    #[serde(default)]
    retake_available: bool,
    #[serde(default)]
    retake_count: u32,
    mic_level: Option<MicLevel>,
    goal_delta_seconds: Option<i64>,
}

#[derive(Clone, Copy, Default, Deserialize, Eq, PartialEq)]
#[serde(rename_all = "lowercase")]
enum MicLevel {
    Ok,
    Low,
    Clip,
    Muted,
    #[default]
    #[serde(other)]
    Unknown,
}

#[derive(PartialEq)]
struct HeldKey {
    index: usize,
    ticket: u64,
    intent: Option<&'static str>,
}

#[derive(Serialize)]
struct Action<'a> {
    instance: &'a str,
    run: u64,
    ticket: u64,
    action: &'a str,
}

pub(super) struct StudioDisplay {
    directory: Option<PathBuf>,
    heartbeat: Option<Instant>,
    snapshot: Option<Snapshot>,
    suppressed_run: Option<(String, u64)>,
    held: Option<HeldKey>,
    sequence: u64,
}

impl StudioDisplay {
    pub fn new() -> Self {
        Self {
            directory: bridge_directory(),
            heartbeat: None, snapshot: None, suppressed_run: None, held: None, sequence: 0,
        }
    }

    pub fn active(&self) -> bool { self.snapshot.is_some() }

    pub fn refresh(&mut self, controller: &mut Controller, dock: &Dock) -> Result<()> {
        let Some(directory) = &self.directory else { return Ok(()); };
        if self.heartbeat.is_none_or(|last| last.elapsed() >= Duration::from_secs(1)) {
            let _ = fs::write(directory.join("dock-v1"), b"D200H\n");
            self.heartbeat = Some(Instant::now());
        }
        let next = read_state(&directory.join("state.json"));
        if next.is_none() { self.suppressed_run = None; }
        let next = next.filter(|next| !self.suppressed_run.as_ref()
            .is_some_and(|(instance, run)| instance == &next.instance && *run == next.run));
        if next == self.snapshot { return Ok(()); }
        if let Some(next) = next {
            let old = self.snapshot.as_ref();
            if old.is_none() {
                controller.held_key = None;
                controller.actions.cancel_pending();
            }
            if old.is_some_and(|old| old.instance != next.instance || old.run != next.run || old.ticket != next.ticket) {
                self.held = None;
            }
            let face = render(&next, old)?;
            dock.show_studio_keys(&face)?;
            self.snapshot = Some(next);
        } else {
            self.snapshot = None;
            self.held = None;
            controller.held_key = None;
            controller.show_page(dock)?;
        }
        Ok(())
    }

    pub fn button(&mut self, controller: &mut Controller, dock: &Dock, event: ButtonEvent) -> Result<bool> {
        let Some(state) = self.snapshot.as_ref() else { return controller.handle_button(dock, event); };
        let Some(press) = released_key(&mut self.held, &event, state) else { return Ok(false); };
        if matches!(event.index, NEXT_KEY | CLOCK_KEY) {
            self.suppressed_run = Some((state.instance.clone(), state.run));
            self.snapshot = None;
            controller.held_key = Some(event.index);
            let changed = controller.handle_button(dock, event)?;
            if !changed { controller.show_page(dock)?; }
            return Ok(changed);
        }
        if controller.options.no_actions { return Ok(false); }
        let Some(action) = press.intent else { return Ok(false); };
        let directory = self.directory.as_ref().expect("Studio Controls is active");
        self.sequence += 1;
        let stamp = chrono::Utc::now().timestamp_millis();
        let stem = format!("action-{stamp}-{:06}-{}", self.sequence, std::process::id());
        let pending = directory.join(format!("{stem}.tmp"));
        let ready = directory.join(format!("{stem}.json"));
        let data = serde_json::to_vec(&Action { instance: &state.instance, run: state.run, ticket: state.ticket, action })?;
        if fs::write(&pending, data).and_then(|()| fs::rename(&pending, &ready)).is_err() {
            let _ = fs::remove_file(pending);
        }
        Ok(false)
    }
}

fn released_key(held: &mut Option<HeldKey>, event: &ButtonEvent, state: &Snapshot) -> Option<HeldKey> {
    let current = HeldKey { index: event.index, ticket: state.ticket, intent: command(event.index, state) };
    if event.pressed {
        if held.is_none() { *held = Some(current); }
        return None;
    }
    if !held.as_ref().is_some_and(|key| key.index == event.index) { return None; }
    // Do not reverse a pause or privacy action if its meaning changed while the operator held the key.
    held.take().filter(|key| key == &current)
}

fn bridge_directory() -> Option<PathBuf> {
    #[cfg(target_os = "windows")]
    {
        let path = PathBuf::from(std::env::var_os("LOCALAPPDATA")?).join("VibeKit").join("StudioDeck");
        fs::create_dir_all(&path).ok()?;
        Some(path)
    }
    #[cfg(target_os = "linux")]
    {
        use std::os::unix::fs::{DirBuilderExt, PermissionsExt};
        let absolute = |key| std::env::var_os(key).map(PathBuf::from).filter(|p| p.is_absolute());
        let root = absolute("XDG_RUNTIME_DIR").or_else(|| absolute("XDG_CACHE_HOME"))
            .or_else(|| absolute("HOME").map(|p| p.join(".cache")))?;
        let path = root.join("vibekit").join("studio-deck");
        fs::DirBuilder::new().recursive(true).mode(0o700).create(&path).ok()?;
        let info = fs::symlink_metadata(&path).ok()?;
        if !info.is_dir() { return None; }
        if info.permissions().mode() & 0o077 != 0 {
            fs::set_permissions(&path, fs::Permissions::from_mode(0o700)).ok()?;
        }
        Some(path)
    }
    #[cfg(not(any(target_os = "windows", target_os = "linux")))]
    { None }
}

fn command(index: usize, state: &Snapshot) -> Option<&'static str> {
    match index {
        0 if state.running => Some("add10"),
        1 if state.running => Some("add20"),
        2 if state.take_pause_available == Some(true) =>
            Some(if state.recording_paused { "resumeTake" } else { "pauseTake" }),
        2 if (!state.recording || state.take_pause_available.is_none()) && (state.running || state.paused) => Some("pause"),
        3 if state.running => Some("next"),
        7 if state.retake_available => Some("retake"),
        10 if state.mic_muted.is_some() => Some("mic"),
        11 if state.privacy_available => Some(match state.privacy_active {
            Some(true) => "exitPrivacy",
            Some(false) => "enterPrivacy",
            None => "privacy",
        }),
        12 if state.recording => Some("stop"),
        _ => None,
    }
}

impl Drop for StudioDisplay {
    fn drop(&mut self) {
        if let Some(directory) = &self.directory {
            let _ = fs::remove_file(directory.join("dock-v1"));
        }
    }
}

fn read_state(path: &Path) -> Option<Snapshot> {
    let info = fs::metadata(path).ok()?;
    if info.len() > 4096 || info.modified().ok()?.elapsed().ok()? > Duration::from_secs(3) {
        return None;
    }
    let state: Snapshot = serde_json::from_slice(&fs::read(path).ok()?).ok()?;
    (state.version == 1).then_some(state)
}

fn time(state: &Snapshot) -> [u8; 5] {
    let seconds = state.seconds.min(99 * 60 + 59);
    let minutes = seconds / 60;
    let seconds = seconds % 60;
    [(minutes / 10) as u8, (minutes % 10) as u8, 10, (seconds / 10) as u8, (seconds % 10) as u8]
}

fn labels(state: &Snapshot) -> [(&'static str, bool, art::StudioKeyAccent); 8] {
    use art::StudioKeyAccent::{Alert, Normal, Warning};
    let take_paused = if state.take_pause_available.is_some() && state.recording {
        state.recording_paused
    } else { state.paused };
    let mic = if state.mic_muted == Some(true) { MicLevel::Muted } else { state.mic_level.unwrap_or_default() };
    let (mic_label, mic_accent) = match mic {
        MicLevel::Muted => ("MIC OFF", Warning),
        MicLevel::Low => (if state.italian { "MIC BASSO" } else { "MIC LOW" }, Warning),
        MicLevel::Clip => ("MIC CLIP", Alert),
        MicLevel::Unknown if state.take_pause_available.is_some() && state.recording && !state.recording_paused => ("MIC ?", Normal),
        _ => ("MIC", Normal),
    };
    let privacy = state.privacy_active == Some(true);
    [
        ("+10 s", state.running, Normal),
        ("+20 s", state.running, Normal),
        (match (state.italian, take_paused) {
            (true, true) => "RIPRENDI", (true, false) => "PAUSA",
            (false, true) => "RESUME", (false, false) => "PAUSE",
        }, command(2, state).is_some(), if take_paused { Warning } else { Normal }),
        (if state.italian { "SCENA >" } else { "SCENE >" }, state.running, Normal),
        (if state.italian { "PAGINA >" } else { "PAGE >" }, true, Normal),
        (mic_label, state.mic_muted.is_some(), mic_accent),
        (if privacy { if state.italian { "RIENTRA" } else { "RETURN" } } else { "PRIVACY" },
         state.privacy_available, if privacy { Warning } else { Normal }),
        ("STOP REC", state.recording, Alert),
    ]
}

fn marker_label(state: &Snapshot) -> Option<String> {
    if !state.retake_available && state.retake_count == 0 { return None; }
    let text = if state.italian { "DA RIFARE" } else { "RETAKE" };
    if state.retake_count > 0 {
        Some(format!("{text} #{}", state.retake_count))
    } else {
        Some(text.into())
    }
}

fn key_caption(index: usize, state: &Snapshot) -> Option<&'static str> {
    match index {
        2 if state.take_pause_available.is_some() && state.recording => Some("REC + TIMER"),
        2 => Some("TIMER"),
        11 if state.privacy_active.is_some() => Some("AUDIO + VIDEO"),
        _ => None,
    }
}

fn render(next: &Snapshot, previous: Option<&Snapshot>) -> Result<Vec<(usize, Vec<u8>)>> {
    let mut frames = Vec::new();
    let previous_labels = previous.map(labels);
    for (slot, (index, (text, enabled, accent))) in [0, 1, 2, 3, 4, 10, 11, 12].into_iter().zip(labels(next)).enumerate() {
        let caption = key_caption(index, next);
        if previous_labels.is_none_or(|old| old[slot] != (text, enabled, accent))
            || previous.is_some_and(|old| key_caption(index, old) != caption) {
            frames.push((index, art::studio_key(text, enabled, index, accent, caption)?));
        }
    }
    let warning = next.seconds <= 5;
    let old_time = previous.map(time);
    let marker = marker_label(next);
    let marker_changed = previous.is_none_or(|old| marker_label(old) != marker || old.retake_available != next.retake_available);
    for (column, symbol) in time(next).into_iter().enumerate() {
        if old_time.is_none_or(|old| old[column] != symbol)
            || column == 2 && marker_changed
            || previous.is_some_and(|old| (old.seconds <= 5) != warning) {
            frames.push((5 + column, art::studio_digit(symbol, warning, marker.as_deref(), next.retake_available)?));
        }
    }
    if previous.is_none_or(|old| old.next != next.next || old.recording != next.recording || old.recording_paused != next.recording_paused || old.italian != next.italian || old.goal_delta_seconds != next.goal_delta_seconds) {
        frames.push((CLOCK_KEY, art::studio_panel(&next.next, next.recording, next.recording_paused, next.italian, next.goal_delta_seconds)?));
    }
    Ok(frames)
}

#[cfg(test)]
mod tests {
    use super::*;

    const LIVE: &str = r#"{
            "version":1,"instance":"studio","run":1,"ticket":9,"seconds":24,
            "next":"Close","italian":true,"paused":false,"running":true,
            "recording":true,"recordingPaused":false,"micMuted":false,
            "privacyAvailable":true,"privacyActive":false,"takePauseAvailable":true,
            "retakeAvailable":true,"retakeCount":0,"micLevel":"ok","goalDeltaSeconds":0
        }"#;

    fn recording() -> Snapshot {
        serde_json::from_str(LIVE).unwrap()
    }

    #[test]
    fn live_buttons_send_explicit_intents_and_keep_page_keys() {
        let mut state = recording();
        assert_eq!(command(2, &state), Some("pauseTake"));
        assert_eq!(command(7, &state), Some("retake"));
        assert_eq!(command(11, &state), Some("enterPrivacy"));
        assert_eq!(command(NEXT_KEY, &state), None);
        assert_eq!(command(CLOCK_KEY, &state), None);
        state.recording_paused = true;
        state.privacy_active = Some(true);
        assert_eq!(command(2, &state), Some("resumeTake"));
        assert_eq!(command(11, &state), Some("exitPrivacy"));
        state.take_pause_available = Some(false);
        state.retake_available = false;
        assert_eq!(command(2, &state), None);
        assert_eq!(command(7, &state), None);
        state.recording = false;
        assert_eq!(command(2, &state), Some("pause"));
    }

    #[test]
    fn saved_mark_mic_warning_and_goal_only_change_their_own_displays() {
        let old = recording();
        let mut state = old.clone();
        state.retake_count = 1;
        state.mic_level = Some(MicLevel::Clip);
        state.goal_delta_seconds = Some(10);
        assert_eq!(marker_label(&state).as_deref(), Some("DA RIFARE #1"));
        let keys: Vec<_> = render(&state, Some(&old)).unwrap().into_iter().map(|(key, _)| key).collect();
        assert_eq!(keys, [10, 7, CLOCK_KEY]);
        state.mic_muted = Some(true);
        assert_eq!(labels(&state)[5].0, "MIC OFF");
    }

    #[test]
    fn rehearsal_and_older_studio_states_keep_the_countdown_and_timer_actions() {
        let mut packet: serde_json::Value = serde_json::from_str(LIVE).unwrap();
        let map = packet.as_object_mut().unwrap();
        map.insert("recording".into(), false.into());
        map.insert("micLevel".into(), serde_json::Value::Null);
        map.insert("takePauseAvailable".into(), false.into());
        map.insert("retakeAvailable".into(), false.into());
        let state: Snapshot = serde_json::from_value(packet.clone()).unwrap();
        assert!(state.mic_level.is_none());
        assert_eq!(time(&state), [0, 0, 10, 2, 4]);
        assert_eq!(command(2, &state), Some("pause"));
        assert_eq!(command(7, &state), None);
        for field in ["micLevel", "takePauseAvailable", "retakeAvailable", "retakeCount", "goalDeltaSeconds", "privacyActive"] {
            packet.as_object_mut().unwrap().remove(field);
        }
        let legacy: Snapshot = serde_json::from_value(packet).unwrap();
        assert_eq!(command(11, &legacy), Some("privacy"));
        assert_eq!(command(2, &legacy), Some("pause"));
        assert_eq!(marker_label(&legacy), None);
        assert_eq!(render(&legacy, None).unwrap().len(), 14);
    }

    #[test]
    fn releases_require_the_same_ticket_and_intent_and_cannot_replay() {
        let mut state = recording();
        let mut held = None;
        let down = ButtonEvent { index: 2, pressed: true };
        let up = ButtonEvent { index: 2, pressed: false };
        assert!(released_key(&mut held, &up, &state).is_none());
        assert!(released_key(&mut held, &down, &state).is_none());
        state.recording_paused = true;
        assert!(released_key(&mut held, &up, &state).is_none());
        assert!(released_key(&mut held, &down, &state).is_none());
        state.ticket += 1;
        assert!(released_key(&mut held, &up, &state).is_none());
        assert!(released_key(&mut held, &down, &state).is_none());
        let wrong = ButtonEvent { index: 3, pressed: false };
        assert!(released_key(&mut held, &wrong, &state).is_none());
        assert_eq!(released_key(&mut held, &up, &state).unwrap().intent, Some("resumeTake"));
        assert!(released_key(&mut held, &up, &state).is_none());
    }

    #[test]
    fn wide_panel_goal_and_privacy_return_render_independently() {
        let old = recording();
        let mut state = old.clone();
        state.privacy_active = Some(true);
        let (label, enabled, _) = labels(&state)[6];
        assert_eq!((label, enabled), ("RIENTRA", true));
        assert_eq!(key_caption(11, &state), Some("AUDIO + VIDEO"));
        let privacy = render(&state, Some(&old)).unwrap();
        assert_eq!(privacy.len(), 1);
        assert_eq!(privacy[0].0, 11);
        let paused = state.clone();
        state.goal_delta_seconds = Some(-10);
        let shifted = render(&state, Some(&paused)).unwrap();
        assert_eq!(shifted.len(), 1);
        assert_eq!(shifted[0].0, CLOCK_KEY);
        let color = image::load_from_memory(&shifted[0].1).unwrap();
        assert_eq!((color.width(), color.height()), (400, 200));
    }
}
