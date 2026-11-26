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
    held: Option<(usize, u64)>,
    sequence: u64,
}

impl StudioDisplay {
    pub fn new() -> Self {
        let directory = if cfg!(target_os = "windows") {
            std::env::var_os("LOCALAPPDATA").map(|folder| PathBuf::from(folder).join("VibeKit").join("StudioDeck"))
        } else { None };
        Self {
            directory: directory.filter(|path| fs::create_dir_all(path).is_ok()),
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
        if event.pressed {
            if self.held.is_none() { self.held = Some((event.index, state.ticket)); }
            return Ok(false);
        }
        if self.held != Some((event.index, state.ticket)) {
            return Ok(false);
        }
        self.held = None;
        if matches!(event.index, NEXT_KEY | CLOCK_KEY) {
            self.suppressed_run = Some((state.instance.clone(), state.run));
            self.snapshot = None;
            controller.held_key = Some(event.index);
            let changed = controller.handle_button(dock, event)?;
            if !changed { controller.show_page(dock)?; }
            return Ok(changed);
        }
        if controller.options.no_actions { return Ok(false); }
        let action = match event.index {
            0 if state.running => "add10",
            1 if state.running => "add20",
            2 if state.running || state.paused => "pause",
            3 if state.running => "next",
            10 if state.mic_muted.is_some() => "mic",
            11 if state.privacy_available => "privacy",
            12 if state.recording => "stop",
            _ => return Ok(false),
        };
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

fn labels(state: &Snapshot) -> [(&'static str, bool); 8] {
    [
        ("+10 s", state.running),
        ("+20 s", state.running),
        (match (state.italian, state.paused) {
            (true, true) => "RIPRENDI", (true, false) => "PAUSA",
            (false, true) => "RESUME", (false, false) => "PAUSE",
        }, state.running || state.paused),
        (if state.italian { "SCENA >" } else { "SCENE >" }, state.running),
        (if state.italian { "PAGINA >" } else { "PAGE >" }, true),
        (if state.mic_muted == Some(true) { "MIC OFF" } else { "MIC" }, state.mic_muted.is_some()),
        ("PRIVACY", state.privacy_available),
        ("STOP REC", state.recording),
    ]
}

fn render(next: &Snapshot, previous: Option<&Snapshot>) -> Result<Vec<(usize, Vec<u8>)>> {
    let mut frames = Vec::new();
    let previous_labels = previous.map(labels);
    for (slot, (index, (text, enabled))) in [0, 1, 2, 3, 4, 10, 11, 12].into_iter().zip(labels(next)).enumerate() {
        if previous_labels.is_none_or(|old| old[slot] != (text, enabled)) {
            frames.push((index, art::studio_key(text, enabled, index)?));
        }
    }
    let warning = next.seconds <= 5;
    let old_time = previous.map(time);
    for (column, symbol) in time(next).into_iter().enumerate() {
        if old_time.is_none_or(|old| old[column] != symbol)
            || previous.is_some_and(|old| (old.seconds <= 5) != warning) {
            frames.push((5 + column, art::studio_digit(symbol, warning)?));
        }
    }
    if previous.is_none_or(|old| old.next != next.next || old.recording != next.recording || old.recording_paused != next.recording_paused || old.italian != next.italian) {
        frames.push((CLOCK_KEY, art::studio_panel(&next.next, next.recording, next.recording_paused, next.italian)?));
    }
    Ok(frames)
}
