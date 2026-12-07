/* VBWR B
 *
 * Project: UlanziDeck
 * Repository: https://github.com/umbertotechnopreneur/ulanzi-dock-vibeware
 * Creator: Umberto Giacobbi | https://umbertogiacobbi.biz
 *
 * VibeWare: Human intent, AI execution, and plenty of tokens
 * Manifesto: https://umbertogiacobbi.biz/vibeware/manifesto
 *
 * Modified with AI: OpenAI Codex; comments and readability; 2026-10-27
 * Human guidance: Umberto Giacobbi; AGENTS.md; readability/documentation request
 * Evidence: docs/CODE-REVIEW.md and current working-tree changes
 *
 * Copyright (c) 2026 Umberto Giacobbi
 * SPDX-License-Identifier: MIT
 * License: MIT - see LICENSE
 * Required by the MIT License: retain the copyright and permission notice in all copies or substantial portions of the Software.
 *
 * VBWR E */

//! Render terminal help, branding and the interactive welcome text.
//! Width and color helpers adapt output to the attached console. This module displays
//! information only; command execution, setup persistence and device access live elsewhere.

use anyhow::{Context, Result};
use flate2::read::GzDecoder;
use image::imageops::FilterType;
use std::env;
use std::fs::{self, File, OpenOptions};
use std::io::{self, IsTerminal, Read, Write};
use std::path::{Path, PathBuf};
use std::process::{self, Command, Stdio};

const LOGO: &[u8] = include_bytes!("../assets/brand/vibeware-logo.png");
const NAME: &str = "ULANZI DECK";
const LOGO_COLUMNS: usize = 20;
const LENNA_SIDE: usize = 78;
const LENNA_RGB_BYTES: usize = LENNA_SIDE * LENNA_SIDE * 3;
const LENNA_ARCHIVE_BYTES: usize = 17298;
const LENNA_SOURCE: &str = "https://raw.githubusercontent.com/umbertotechnopreneur/HelpMe/529948d120bebe5ef8b0810fbce7242f275ac4a4/assets/lenna.rgb.gz";

/// Honor redirected output and terminal color preferences before emitting ANSI codes.
fn color_enabled() -> bool {
    io::stdout().is_terminal()
        && std::env::var_os("NO_COLOR").is_none()
        && std::env::var("TERM").map_or(true, |term| term != "dumb")
}

/// Resolve the shared VibeKit cache path for this user.
fn lenna_cache_path() -> Result<PathBuf> {
    let local_data = if cfg!(windows) {
        env::var_os("LOCALAPPDATA").map(PathBuf::from)
    } else {
        env::var_os("XDG_DATA_HOME")
            .map(PathBuf::from)
            .filter(|path| path.is_absolute())
            .or_else(|| env::home_dir().map(|path| path.join(".local/share")))
    };
    Ok(local_data
        .context("No local data directory. Set VIBEKIT_LENNA_FILE.")?
        .join("VibeKit/lenna.rgb"))
}

/// Read exactly one bounded RGB portrait from disk.
fn read_lenna(path: &Path) -> Result<Vec<u8>> {
    let mut pixels = Vec::with_capacity(LENNA_RGB_BYTES + 1);
    File::open(path)
        .with_context(|| format!("Could not read the local Lenna image from '{}'.", path.display()))?
        .take((LENNA_RGB_BYTES + 1) as u64)
        .read_to_end(&mut pixels)?;
    anyhow::ensure!(
        pixels.len() == LENNA_RGB_BYTES,
        "The local Lenna image must be 78 × 78 raw RGB pixels."
    );
    Ok(pixels)
}

/// Retrieve the pinned HelpMe image with the platform curl and decode the bounded gzip stream.
fn download_lenna() -> Result<Vec<u8>> {
    let curl = if cfg!(windows) {
        env::var_os("SystemRoot")
            .map(PathBuf::from)
            .context("Windows system directory is unavailable.")?
            .join("System32/curl.exe")
    } else {
        PathBuf::from("/usr/bin/curl")
    };
    let mut download = Command::new(curl)
        .args(["--disable", "--fail", "--silent", "--proto", "=https", "--max-time", "12"])
        .args(["--max-filesize", &LENNA_ARCHIVE_BYTES.to_string(), LENNA_SOURCE])
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null())
        .spawn()
        .context("The first --lenna use requires curl and internet access.")?;
    let mut compressed = Vec::with_capacity(LENNA_ARCHIVE_BYTES + 1);
    let read = download.stdout.take().expect("the download has piped stdout")
        .take((LENNA_ARCHIVE_BYTES + 1) as u64)
        .read_to_end(&mut compressed);
    if read.is_err() || compressed.len() > LENNA_ARCHIVE_BYTES {
        let _ = download.kill();
    }
    let status = download.wait()?;
    read?;
    anyhow::ensure!(status.success() && compressed.len() == LENNA_ARCHIVE_BYTES,
        "Could not download Lenna from GitHub. Check your internet connection and try --lenna again.");

    let mut pixels = Vec::with_capacity(LENNA_RGB_BYTES + 1);
    GzDecoder::new(compressed.as_slice())
        .take((LENNA_RGB_BYTES + 1) as u64)
        .read_to_end(&mut pixels)?;
    anyhow::ensure!(pixels.len() == LENNA_RGB_BYTES, "The decoded Lenna image has the wrong size.");
    Ok(pixels)
}

/// Save a complete cache entry atomically. A read-only home still permits display this time.
fn save_lenna_cache(path: &Path, pixels: &[u8]) -> io::Result<()> {
    let parent = path.parent().expect("the Lenna cache includes a parent directory");
    fs::create_dir_all(parent)?;
    let temporary = path.with_extension(format!("{}.tmp", process::id()));
    let mut file = OpenOptions::new().create_new(true).write(true).open(&temporary)?;
    let written = file.write_all(pixels);
    drop(file);
    let saved = written.and_then(|()| fs::rename(&temporary, path));
    if saved.is_err() {
        let _ = fs::remove_file(&temporary);
    }
    saved
}

/// Print the calibration portrait with truecolor cells or ASCII luminance.
pub fn print_lenna() -> Result<()> {
    const COLUMNS: usize = 39;
    const ROWS: usize = 20;
    const SHADES: &[u8] = b" .:-=+*#%@";

    let pixels = if let Some(path) = env::var_os("VIBEKIT_LENNA_FILE").filter(|path| !path.is_empty()) {
        read_lenna(Path::new(&path))?
    } else {
        let path = lenna_cache_path()?;
        match read_lenna(&path) {
            Ok(pixels) => pixels,
            Err(_) => {
                let pixels = download_lenna()?;
                let _ = save_lenna_cache(&path, &pixels);
                pixels
            }
        }
    };

    let color = color_enabled();
    let mut output = io::BufWriter::new(io::stdout().lock());
    writeln!(output, "Lenna")?;
    for y in 0..ROWS {
        let source_y = (2 * y + 1) * LENNA_SIDE / (2 * ROWS);
        for x in 0..COLUMNS {
            let source_x = (2 * x + 1) * LENNA_SIDE / (2 * COLUMNS);
            let offset = (source_y * LENNA_SIDE + source_x) * 3;
            let red = usize::from(pixels[offset]);
            let green = usize::from(pixels[offset + 1]);
            let blue = usize::from(pixels[offset + 2]);
            if color {
                write!(output, "\x1b[48;2;{red};{green};{blue}m ")?;
            } else {
                let shade = (red * 299 + green * 587 + blue * 114) * (SHADES.len() - 1) / 255_000;
                output.write_all(&[SHADES[shade]])?;
            }
        }
        if color {
            output.write_all(b"\x1b[0m")?;
        }
        writeln!(output)?;
    }
    output.flush()?;
    Ok(())
}

/// Return seven bitmap rows for a supported banner `letter`; unknown letters are blank.
fn glyph(letter: char) -> [&'static str; 7] {
    match letter {
        'U' => [
            "#   #", "#   #", "#   #", "#   #", "#   #", "#   #", " ### ",
        ],
        'L' => [
            "#    ", "#    ", "#    ", "#    ", "#    ", "#    ", "#####",
        ],
        'A' => [
            " ### ", "#   #", "#   #", "#####", "#   #", "#   #", "#   #",
        ],
        'N' => [
            "#   #", "##  #", "# # #", "#  ##", "#   #", "#   #", "#   #",
        ],
        'Z' => [
            "#####", "    #", "   # ", "  #  ", " #   ", "#    ", "#####",
        ],
        'I' => [
            "#####", "  #  ", "  #  ", "  #  ", "  #  ", "  #  ", "#####",
        ],
        'D' => [
            "#### ", "#   #", "#   #", "#   #", "#   #", "#   #", "#### ",
        ],
        'E' => [
            "#####", "#    ", "#    ", "#### ", "#    ", "#    ", "#####",
        ],
        'O' => [
            " ### ", "#   #", "#   #", "#   #", "#   #", "#   #", " ### ",
        ],
        'C' => [
            " ####", "#    ", "#    ", "#    ", "#    ", "#    ", " ####",
        ],
        'K' => [
            "#   #", "#  # ", "# #  ", "##   ", "# #  ", "#  # ", "#   #",
        ],
        _ => ["     "; 7],
    }
}

/// Assemble banner pixels into lines and retain their visible widths for alignment.
fn banner_rows() -> Vec<(String, usize)> {
    if !color_enabled() {
        let name = "UlanziDeck";
        return vec![(name.to_owned(), name.chars().count())];
    }
    let banner_width = NAME.chars().count() * 6 - 1;
    if crate::console::columns().is_some_and(|columns| columns <= banner_width) {
        return vec![
            (format!("\x1b[1;38;2;80;153;213m{NAME}\x1b[0m"), NAME.len()),
            ("VibeWare".to_owned(), 8),
        ];
    }
    let palette = [
        (80, 153, 213),
        (80, 153, 213),
        (91, 184, 219),
        (91, 184, 219),
        (173, 210, 226),
        (232, 215, 181),
        (232, 215, 181),
    ];
    let mut rows = Vec::new();
    for (row, (red, green, blue)) in palette.into_iter().enumerate() {
        let line = NAME
            .chars()
            .map(|letter| glyph(letter)[row])
            .collect::<Vec<_>>()
            .join(" ");
        rows.push((
            format!(
                "\x1b[1;38;2;{red};{green};{blue}m{}\x1b[0m",
                line.replace('#', "█")
            ),
            banner_width,
        ));
    }
    let tagline = "Participates in VibeWare  ·  Human intent, AI execution, and plenty of tokens";
    rows.push((
        format!("\x1b[38;2;135;171;199m{tagline}\x1b[0m"),
        tagline.chars().count(),
    ));
    rows
}

/// Print the generated banner without changing the current command or settings.
fn print_banner() {
    println!();
    for (line, _) in banner_rows() {
        println!("{line}");
    }
}

/// Composite one logo pixel against the terminal background before ANSI conversion.
fn blended(pixel: image::Rgba<u8>) -> (u8, u8, u8) {
    let alpha = u16::from(pixel[3]);
    let blend = |channel: u8, background: u8| {
        ((u16::from(channel) * alpha + u16::from(background) * (255 - alpha)) / 255) as u8
    };
    (
        blend(pixel[0], 13),
        blend(pixel[1], 25),
        blend(pixel[2], 40),
    )
}

/// Decode and scale the embedded logo for terminal rows; omit it on decoding failure.
fn logo_rows() -> Option<Vec<String>> {
    if !color_enabled() {
        return None;
    }
    let image = image::load_from_memory(LOGO).ok()?;
    let width = image.width();
    let height = image.height();
    let symbol = image.crop_imm(
        width * 23 / 100,
        height * 15 / 100,
        width * 54 / 100,
        height * 54 / 100,
    );
    let pixels = symbol.resize_exact(20, 20, FilterType::Triangle).to_rgba8();
    let mut rows = Vec::new();
    for y in (0..20).step_by(2) {
        let mut line = String::new();
        for x in 0..20 {
            let (r1, g1, b1) = blended(*pixels.get_pixel(x, y));
            let (r2, g2, b2) = blended(*pixels.get_pixel(x, y + 1));
            line.push_str(&format!(
                "\x1b[38;2;{r1};{g1};{b1}m\x1b[48;2;{r2};{g2};{b2}m▀"
            ));
        }
        line.push_str("\x1b[0m");
        rows.push(line);
    }
    Some(rows)
}

/// Print author, project and license identity using the available terminal width.
fn print_identity() {
    let banner = banner_rows();
    let logo = logo_rows();
    let columns = crate::console::columns().unwrap_or(80);
    let banner_width = banner.iter().map(|(_, width)| *width).max().unwrap_or(0);
    println!();
    if let Some(logo) = logo.filter(|_| columns > LOGO_COLUMNS) {
        // Leave one column unused to avoid a terminal's automatic line wrap.
        let logo_left = columns - LOGO_COLUMNS - 1;
        if columns >= banner_width + LOGO_COLUMNS + 5 {
            for row in 0..banner.len().max(logo.len()) {
                let (left, width) = banner
                    .get(row)
                    .map(|(text, width)| (text.as_str(), *width))
                    .unwrap_or(("", 0));
                let right = logo.get(row).map(String::as_str).unwrap_or("");
                println!("{left}{}{right}", " ".repeat(logo_left - width));
            }
        } else {
            for (line, _) in banner {
                println!("{line}");
            }
            for line in logo {
                println!("{}{line}", " ".repeat(logo_left));
            }
        }
    } else {
        for (line, _) in banner {
            println!("{line}");
        }
    }
}

// help: Clap-generated usage text printed after the project's own identity.
/// Display clap-generated `help` under the project identity; do not execute commands.
pub fn print_help(help: &str) {
    print_banner();
    println!("\nControl your Ulanzi D200H from the terminal.\n");
    print!("{help}");
    println!("\nExamples:");
    println!("  ulanzi-dock-vibeware init");
    println!("  ulanzi-dock-vibeware --about");
    println!("  ulanzi-dock-vibeware run --status-display");
    println!("  ulanzi-dock-vibeware brightness 50");
    println!("  ulanzi-dock-vibeware brightness 100 --config settings.json");
    println!("  ulanzi-dock-vibeware run --oobe");
    println!("  ulanzi-dock-vibeware run --focus-poll-seconds 1");
    println!("  ulanzi-dock-vibeware run --no-auto-page");
    println!("  ulanzi-dock-vibeware startup --enable");
    println!("  ulanzi-dock-vibeware startup --disable");
    println!("\nParticipates in the VibeWare initiative.");
    println!("Manifesto https://umbertogiacobbi.biz/vibeware/manifesto");
}

/// Print the package version embedded at compile time.
pub fn print_version() {
    print_identity();
    println!("\nVersion {}", env!("CARGO_PKG_VERSION"));
    println!("Creator  Umberto Giacobbi");
    println!("License  MIT");
    println!("Manifesto https://umbertogiacobbi.biz/vibeware/manifesto");
}

/// Display the public project description and links without opening a browser.
pub fn print_about() {
    print_identity();
    println!("\nA resident CLI controller for the Ulanzi D200H.");
    println!(
        "It displays themed button art and handles actions from the dock's own button events."
    );
    println!("\nCreator      Umberto Giacobbi");
    println!("Version      {}", env!("CARGO_PKG_VERSION"));
    println!("License      MIT");
    println!("Initiative   Participates in VibeWare; created by Umberto Giacobbi");
    println!("Source       https://github.com/umbertotechnopreneur/ulanzi-dock-vibeware");
    println!("Manifesto    https://umbertogiacobbi.biz/vibeware/manifesto");
}

/// Print the welcome introduction; `show_branding` avoids duplicate banners.
pub fn print_setup_intro(show_branding: bool) {
    if show_branding {
        print_identity();
    }
    println!();
    setup_text(
        &format!("{} Welcome to UlanziDeck", setup_icon("✨", "*")),
        Tone::Accent,
    );
    setup_text(
        "Your shortcuts, one key away. Give your Ulanzi D200H ten pages of themed controls.",
        Tone::Primary,
    );
    setup_text("Two short steps, then you can get started.", Tone::Muted);
    println!();
    setup_text("A side project by Umberto Giacobbi. Provided as-is, without guarantees of compatibility or behavior.", Tone::Warning);
    println!();
    setup_link(
        "🔗",
        "Source & guide",
        "https://github.com/umbertotechnopreneur/ulanzi-dock-vibeware",
    );
    setup_link(
        "💙",
        "VibeWare manifesto",
        "https://umbertogiacobbi.biz/vibeware/manifesto",
    );
    setup_link(
        "❤️",
        "Made with love by Umberto",
        "https://umbertogiacobbi.biz",
    );
}

// Semantic colors and emoji-led sections follow PromptMeUp's first-run view,
// using the VibeWare palette and copy rather than its product-specific screens.
#[derive(Clone, Copy)]
/// Semantic terminal emphasis, separated from the exact ANSI palette.
pub(crate) enum Tone {
    Accent,
    Primary,
    Muted,
    Info,
    Success,
    Warning,
}

/// Wrap `text` in the ANSI colors for `tone`, or leave it plain when unsupported.
pub(crate) fn styled(text: &str, tone: Tone) -> String {
    if !color_enabled() {
        return text.to_owned();
    }
    let (r, g, b, bold) = match tone {
        Tone::Accent => (80, 153, 213, true),
        Tone::Primary => (232, 238, 243, false),
        Tone::Muted => (135, 155, 173, false),
        Tone::Info => (91, 184, 219, false),
        Tone::Success => (113, 214, 144, true),
        Tone::Warning => (232, 181, 96, false),
    };
    format!(
        "\x1b[{};38;2;{r};{g};{b}m{text}\x1b[0m",
        if bold { 1 } else { 22 }
    )
}

/// Choose `emoji` for interactive capable terminals, otherwise return `fallback`.
pub(crate) fn setup_icon<'a>(emoji: &'a str, fallback: &'a str) -> &'a str {
    if io::stdout().is_terminal() && std::env::var("TERM").map_or(true, |term| term != "dumb") {
        emoji
    } else {
        fallback
    }
}

/// Approximate console cells for one Unicode scalar; this is not full grapheme layout.
fn character_width(character: char) -> usize {
    match character as u32 {
        0xfe0e | 0xfe0f | 0x200d => 0,
        0x2600..=0x27ff
        | 0x1f000..=0x1faff
        | 0x2e80..=0xa4cf
        | 0xac00..=0xd7a3
        | 0xf900..=0xfaff
        | 0xff01..=0xff60 => 2,
        _ => 1,
    }
}

/// Sum the local character-width approximation for wrapping unstyled `text`.
fn text_width(text: &str) -> usize {
    text.chars().map(character_width).sum()
}

/// Keep the longest prefix of `text` that fits the requested console-cell `width`.
pub(crate) fn clipped(text: &str, width: usize) -> String {
    let mut used = 0;
    text.chars()
        .take_while(|&character| {
            used += character_width(character);
            used <= width
        })
        .collect()
}

/// Wrap unstyled `text` to the current viewport and print it using `tone`.
pub(crate) fn setup_text(text: &str, tone: Tone) {
    let width = crate::console::columns()
        .unwrap_or(80)
        .saturating_sub(3)
        .clamp(1, 104);
    let mut line = String::new();
    for word in text.split_whitespace() {
        if !line.is_empty() && text_width(&line) + 1 + text_width(word) > width {
            println!("  {}", styled(&line, tone));
            line.clear();
        }
        if !line.is_empty() {
            line.push(' ');
        }
        for character in word.chars() {
            if !line.is_empty() && text_width(&line) + character_width(character) > width {
                println!("  {}", styled(&line, tone));
                line.clear();
            }
            line.push(character);
        }
    }
    println!("  {}", styled(&line, tone));
}

/// Print a section heading (`emoji`, `title`) followed by its explanatory `hint`.
pub(crate) fn setup_section(emoji: &str, title: &str, hint: &str) {
    println!();
    setup_text(&format!("{} {title}", setup_icon(emoji, ">")), Tone::Accent);
    let width = crate::console::columns()
        .unwrap_or(80)
        .saturating_sub(3)
        .min(88);
    println!(
        "  {}",
        styled(
            &if color_enabled() {
                "─".repeat(width)
            } else {
                "-".repeat(width)
            },
            Tone::Accent
        )
    );
    setup_text(hint, Tone::Muted);
    println!();
}

/// Print a clickable terminal link when supported, plus visible `url` text.
/// `emoji` and `label` describe the link; this function never launches it.
fn setup_link(emoji: &str, label: &str, url: &str) {
    let label = format!("{} {label}", setup_icon(emoji, ">"));
    if color_enabled()
        && text_width(&label) < crate::console::columns().unwrap_or(80).saturating_sub(2)
    {
        println!(
            "  \x1b]8;;{url}\x1b\\\x1b[4m{}\x1b]8;;\x1b\\",
            styled(&label, Tone::Info)
        );
    } else {
        setup_text(&label, Tone::Info);
    }
    setup_text(url, Tone::Muted);
}

/// Print one menu `label`, using `tone` and a highlight when `selected` is true.
pub(crate) fn setup_choice(label: &str, tone: Tone, selected: bool) {
    let width = crate::console::columns().unwrap_or(80).saturating_sub(5);
    let label = clipped(label, width);
    let row = format!("  {} {label}", if selected { ">" } else { " " });
    if selected && color_enabled() {
        print!("\x1b[48;2;22;43;63m");
        // styled() restores the background at the end of this row.
        println!("{}", styled(&row, tone));
    } else {
        println!("{}", styled(&row, tone));
    }
}
