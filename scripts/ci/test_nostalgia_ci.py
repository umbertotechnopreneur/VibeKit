"""Guard consolidated CI requirements and trusted, fresh release artifact reuse."""
from datetime import datetime, timedelta, timezone
import json
import unittest
from unittest.mock import Mock

from check_required import required_jobs, validate
from reuse_nostalgia import reusable_run
from select_projects import EFFECTS, select_paths


class ConsolidatedChecks(unittest.TestCase):
    def test_one_suite_job_replaces_the_five_individual_packagers(self):
        self.assertEqual(required_jobs(EFFECTS), {"nostalgia-suite"})
        self.assertEqual(required_jobs(["desktop-ripple", "helpme", "worktrail"]),
                         {"nostalgia-suite", "helpme", "worktrail", "worktrail-scripts"})

    def test_suite_failure_cannot_be_hidden_by_skipped_individual_jobs(self):
        results = {"changes": {"result": "success", "outputs": {"projects": '["desktop-ripple"]'}},
                   "nostalgia-suite": {"result": "success"}}
        validate(results)
        for outcome in ("failure", "cancelled", "skipped"):
            results["nostalgia-suite"]["result"] = outcome
            with self.assertRaisesRegex(ValueError, "nostalgia-suite"):
                validate(results)
        del results["nostalgia-suite"]
        with self.assertRaises(ValueError):
            validate(results)

    def test_ci_coordination_changes_do_not_compile_unrelated_apps(self):
        self.assertEqual(select_paths([".github/workflows/monorepo.yml", "scripts/ci/check_required.py",
                                       "scripts/ci/reuse_nostalgia.py", "scripts/ci/test_nostalgia_ci.py"]), [])
        self.assertEqual(select_paths([".github/workflows/monorepo.yml",
                                       "Widgets/Nostalgia/WaterRipple/Native/GpuMemoryPolicy.h"]), ["desktop-ripple"])


class ReleaseReuseChecks(unittest.TestCase):
    def setUp(self):
        self.now = datetime(2026, 12, 8, tzinfo=timezone.utc)
        self.artifacts = [{"name": name, "expired": False, "size_in_bytes": 100,
                           "created_at": (self.now - timedelta(hours=1)).isoformat()}
                          for name in ("nostalgia-windows", "nostalgia-debian")]

    def candidate(self, artifacts=None, conclusion="success", event="pull_request", verified=42):
        finder = Mock(return_value=verified)
        api = Mock(side_effect=[{"conclusion": conclusion, "event": event},
                                {"artifacts": self.artifacts if artifacts is None else artifacts}])
        result = reusable_run("owner/repo", "merge", "base", "tree", api, finder, self.now)
        finder.assert_called_once_with("owner/repo", "merge", "base", "tree", api)
        return result

    def test_reuse_needs_exact_successful_pr_verification(self):
        self.assertEqual(self.candidate(), 42)
        self.assertIsNone(self.candidate(verified=None))
        self.assertIsNone(self.candidate(conclusion="failure"))
        self.assertIsNone(self.candidate(event="push"))

    def test_both_artifacts_must_be_unique_nonempty_and_unexpired(self):
        self.assertIsNone(self.candidate(artifacts=self.artifacts[:1]))
        self.assertIsNone(self.candidate(artifacts=self.artifacts + self.artifacts[:1]))
        self.artifacts[0]["expired"] = True
        self.assertIsNone(self.candidate())
        self.artifacts[0]["expired"] = False
        self.artifacts[0]["size_in_bytes"] = 0
        self.assertIsNone(self.candidate())

    def test_old_or_future_builds_are_not_reused_for_a_fourteen_day_beta(self):
        for offset in (timedelta(days=2), timedelta(hours=-1)):
            self.artifacts[0]["created_at"] = (self.now - offset).isoformat()
            self.assertIsNone(self.candidate())
