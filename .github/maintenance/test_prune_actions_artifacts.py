"""Exercise artifact retention with an in-memory Actions API."""

import io
import os
import unittest
from contextlib import redirect_stdout
from datetime import datetime, timedelta, timezone
from unittest.mock import patch
from urllib.error import HTTPError
from urllib.parse import parse_qs, urlsplit

import prune_actions_artifacts as policy


REPO = policy.OWNER + "/VibeKit"
ROOT = "/repos/" + REPO
NOW = datetime.now(timezone.utc)


def error(code):
    return HTTPError("", code, "", {}, None)


def run(rid, **fields):
    return {"id": rid, "status": "completed", "conclusion": "failure", "event": "push", "head_branch": "main",
            "path": ".github/workflows/build.yml", "updated_at": NOW.isoformat(), **fields}


def artifact(aid, rid):
    return {"id": aid, "workflow_run": {"id": rid}, "name": "MSIX-release-bundle",
            "size_in_bytes": aid * 10, "expired": False}


class FakeAPI:
    def __init__(self, artifacts, runs):
        self.artifacts = {a["id"]: a for a in artifacts}
        self.runs = {r["id"]: r for r in runs}
        self.active = {}
        self.deleted = []
        self.ghosts = {}
        self.retry = False
        self.on_guard = lambda: None

    def all(self, path, key):
        assert (path, key) == (ROOT + "/actions/artifacts", "artifacts")
        return list({**self.ghosts, **self.artifacts}.values())

    def pages(self, path, key):
        assert (path, key) == (ROOT + "/actions/runs", "workflow_runs")
        yield list(self.runs.values())

    def get(self, path):
        if path == ROOT:
            return {"full_name": REPO, "owner": {"login": policy.OWNER}, "archived": False}
        if path.startswith(ROOT + "/actions/runs?"):
            state = parse_qs(urlsplit(path).query)["status"][0]
            rows = self.active.get(state, [])
            return {"workflow_runs": [{"id": i} for i in rows[:2]], "total_count": len(rows)}
        if path.startswith(ROOT + "/actions/runs/"):
            table = self.runs
        elif path.startswith(ROOT + "/actions/artifacts/"):
            table = self.artifacts
        else:
            raise AssertionError("Unexpected endpoint " + path)
        item = table.get(int(path.rsplit("/", 1)[1]))
        if item is None:
            raise error(404)
        return item

    def request(self, path, method, before_delete):
        assert method == "DELETE" and path.startswith(ROOT + "/actions/artifacts/")
        aid = int(path.rsplit("/", 1)[1])
        before_delete(0)
        self.on_guard()
        if self.retry:
            before_delete(1)
        self.deleted.append(aid)
        del self.artifacts[aid]


class RetentionTests(unittest.TestCase):
    def setUp(self):
        self.addCleanup(patch.stopall)
        patch.object(policy.time, "sleep").start()
        output = redirect_stdout(io.StringIO())
        output.__enter__()
        self.addCleanup(output.__exit__, None, None, None)

    def test_preserves_release_store_and_two_distinct_successful_runs_per_artifact(self):
        artifacts = [dict(artifact(i, i), name="windows-x64") for i in range(1, 9)]
        artifacts += [dict(artifact(9, 7), name="windows-x64"),
                      dict(artifact(10, 2), name="windows-arm64")]
        api = FakeAPI(artifacts, [
            run(1, event="release"),
            run(2, conclusion="success"),
            run(3, head_branch="nostalgia/v1.0.14-beta"),
            run(4, event="workflow_dispatch", path=".github/workflows/helpme-store-msix.yml"),
            run(5, conclusion="success"),
            run(6),
            run(7, conclusion="success"),
            run(8, conclusion="success"),
        ])
        api.active["in_progress"] = [777]
        policy.audit(api, REPO, True, False, own_id=777)
        self.assertEqual(api.deleted, [2, 5, 6])
        self.assertEqual(set(api.artifacts), {1, 3, 4, 7, 8, 9, 10})

    def test_all_active_states_and_cleanup_identity(self):
        for state in policy.ACTIVE_STATES:
            with self.subTest(state=state):
                api = FakeAPI([artifact(1, 1)], [run(1)])
                api.active[state] = [777, 888]
                policy.audit(api, REPO, True, False, own_id=777)
                self.assertEqual(api.deleted, [])

    def test_active_inventory_rereads_after_a_status_transition(self):
        api = FakeAPI([artifact(1, 1)], [run(1)])
        original = api.get
        pages = iter([{"total_count": 1, "workflow_runs": []},
                      {"total_count": 0, "workflow_runs": []}])

        def get(path):
            if "status=in_progress" in path:
                return next(pages, {"total_count": 0, "workflow_runs": []})
            return original(path)

        with patch.object(api, "get", get):
            policy.audit(api, REPO, True, False)
        self.assertEqual(api.deleted, [1])
        policy.time.sleep.assert_called_with(1)

    def test_persistent_mismatch_fails_closed_and_known_activity_defers_immediately(self):
        api = FakeAPI([artifact(1, 1)], [run(1)])
        original = api.get
        for rows in ([], [{"id": 777}], [{"id": 888}]):
            page = {"total_count": 2, "workflow_runs": rows}

            def get(path):
                return page if "status=in_progress" in path else original(path)

            policy.time.sleep.reset_mock()
            with self.subTest(rows=rows), patch.object(api, "get", get):
                if rows == [{"id": 888}]:
                    policy.audit(api, REPO, True, False, own_id=777)
                    policy.time.sleep.assert_not_called()
                else:
                    with self.assertRaisesRegex(RuntimeError, "remained inconsistent"):
                        policy.audit(api, REPO, True, False, own_id=777)
                    self.assertEqual(policy.time.sleep.call_count, 2)
            self.assertEqual(api.deleted, [])

    def test_new_consumer_between_batches(self):
        api = FakeAPI([artifact(i, 1) for i in range(1, 22)], [run(1)])

        def consumer_starts():
            if len(api.deleted) == 19:
                api.active["waiting"] = [502]

        api.on_guard = consumer_starts
        policy.audit(api, REPO, True, False)
        self.assertEqual(api.deleted, list(range(1, 21)))

    def test_rate_limit_retry_rechecks_consumer_and_producer(self):
        for change in ("consumer", "producer"):
            with self.subTest(change=change):
                api = FakeAPI([artifact(1, 1)], [run(1)])
                api.retry = True

                def restart():
                    if change == "consumer":
                        api.active["pending"] = [505]
                    else:
                        api.runs[1]["status"] = "in_progress"

                api.on_guard = restart
                policy.audit(api, REPO, True, False)
                self.assertEqual(api.deleted, [])

    def test_manual_handoff_boundary_and_normal_events(self):
        repo = policy.OWNER + "/HelpMe"
        path = ".github/workflows/store-msix.yml"
        for hours, expected in ((23, "manual-pickup-24h"), (24, None), (72, None)):
            r = run(7, event="workflow_dispatch", path=path,
                    updated_at=(NOW - timedelta(hours=hours)).isoformat())
            self.assertEqual(policy.keep_reason(repo, r, 7, NOW), expected)
        self.assertIsNone(policy.keep_reason(repo, run(7, event="push", path=path), 7, NOW))
        self.assertIsNone(policy.keep_reason(repo, run(7, event="workflow_dispatch"), 7, NOW))
        self.assertEqual(policy.keep_reason(repo, run(7, event="workflow_dispatch", path=path,
                                                     updated_at=None), 7, NOW), "unknown-handoff-time")

    def test_unidentified_or_active_producer_is_protected(self):
        api = FakeAPI([artifact(1, 1), artifact(2, 2), artifact(3, 3)],
                      [run(1, status="queued"), run(2, conclusion=None)])
        policy.audit(api, REPO, True, False)
        self.assertEqual(api.deleted, [])

    def test_stale_list_and_genuine_survivor(self):
        a = artifact(1, 1)
        api = FakeAPI([a], [run(1)])
        api.ghosts[1] = a
        policy.audit(api, REPO, True, False)
        self.assertEqual(api.deleted, [1])
        api.artifacts[1] = a
        with self.assertRaisesRegex(RuntimeError, "still present"):
            policy.verify_absence(api, ROOT, {1})

    def test_cli_defaults_and_original_event_of_reusable_workflow(self):
        env = {"GITHUB_ACTIONS": "true", "GITHUB_RUN_ID": "42", "GITHUB_REPOSITORY": REPO}
        cases = (([], "schedule", "true", False),
                 (["--workflow"], "schedule", "false", True),
                 (["--workflow"], "workflow_dispatch", "false", False),
                 (["--workflow"], "workflow_dispatch", "true", True),
                 (["--workflow"], "pull_request", "true", False),
                 (["--apply"], "workflow_dispatch", "false", True))
        for flags, event, requested, expected in cases:
            api = FakeAPI([artifact(1, 1)], [run(1)])
            with self.subTest(flags=flags, event=event, requested=requested), patch.dict(
                    os.environ, {**env, "GITHUB_EVENT_NAME": event, "REQUESTED_APPLY": requested}, clear=True
            ), patch.object(policy, "credential", return_value=api), patch(
                    "sys.argv", ["prune", "--repo", REPO, *flags]):
                self.assertEqual(policy.main(), 0)
                self.assertEqual(bool(api.deleted), expected)


if __name__ == "__main__":
    unittest.main()
