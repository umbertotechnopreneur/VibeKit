"""Subtitling after recording, using synthetic local workers only."""

import runpy
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

import subtitle_jobs as jobs


class SubtitleJobsTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.root = Path(temporary.name)
        self.media = self.root / "demo.mkv"
        self.original = self.root / "demo.en.srt"
        self.results = []
        self.job = jobs.SubtitleJob(self.root, lambda _: None, lambda _: None,
                                    lambda *result: self.results.append(result))

    def test_codex_default_installs_only_speech_and_exports_one_original(self):
        self.assertEqual((jobs.DEFAULTS["translation"], jobs.DEFAULTS["language"], jobs.DEFAULTS["targets"]), ("codex", "en", []))
        # A previous selection for Argos must stay inactive after switching back to Codex.
        prefs = dict(jobs.DEFAULTS, format="vtt", targets=["it", "de"])
        with patch.object(self.job, "_run", return_value={"ready": True}) as setup:
            self.job.run(True, str(self.media), prefs)
            setup.assert_called_once()
            self.assertIn("install", setup.call_args.args[0])
            self.assertIn(str(jobs.SPEECH), setup.call_args.args[0])
        with patch.object(self.job, "_run", return_value={"path": str(self.original)}) as extraction:
            self.job.run(False, str(self.media), prefs)
            extraction.assert_called_once()
            command = extraction.call_args.args[0]
            self.assertEqual(command[command.index("--format") + 1], "srt")
        self.assertEqual(self.results, [("Original", "en", str(self.original))])

    def test_one_transcription_multiple_argos_languages_retain_every_timecode(self):
        cues = "1\n00:00:01,123 --> 00:00:02,345\nFirst cue\n\n2\n00:00:07,010 --> 00:00:09,980\nLast cue\n\n"
        translated_targets = []
        extraction_calls = []
        translate_srt = runpy.run_path(str(jobs.ARGOS))["translate"]

        def fake_run(command, _error):
            if "extract" in command:
                extraction_calls.append(command)
                self.original.write_text(cues, encoding="utf-8")
                return {"path": str(self.original)}
            self.assertIn("linux-translate", command)
            source, target, source_file, output = command[-4:]
            self.assertEqual(source_file, str(self.original))
            self.assertEqual(source, "en")
            translated_targets.append(target)
            with patch.dict(translate_srt.__globals__, translate_texts=lambda _models, _src, lang, texts:
                            [lang + " " + item for item in texts]):
                translate_srt(None, source, target, Path(source_file), Path(output))
            return {}

        with patch.object(self.job, "_run", side_effect=fake_run):
            self.job.run(False, str(self.media), dict(jobs.DEFAULTS, translation="argos", format="vtt", targets=["it", "de"]))
        self.assertEqual(len(extraction_calls), 1)
        self.assertIn("srt", extraction_calls[0])
        self.assertEqual(translated_targets, ["it", "de"])
        self.assertEqual([entry[:2] for entry in self.results], [("Original", "en"), ("Translation", "it"), ("Translation", "de")])
        self.assertEqual(self.original.read_text(encoding="utf-8"), cues)
        for _, code, path in self.results[1:]:
            translated = Path(path).read_text(encoding="utf-8")
            self.assertEqual(translated, cues.replace("First cue", code + " First cue").replace("Last cue", code + " Last cue"))

    def test_unknown_spoken_language_blocks_translation_before_any_worker(self):
        with patch.object(self.job, "_run") as worker, self.assertRaisesRegex(ValueError, "spoken language"):
            self.job.run(False, str(self.media), dict(jobs.DEFAULTS, translation="ollama", language="auto", targets=["it"]))
        worker.assert_not_called()
