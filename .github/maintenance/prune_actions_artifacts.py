"""Remove completed Actions artifacts according to repository retention rules."""

import argparse
import json
import os
import subprocess
import sys
import time
from collections import Counter, defaultdict
from datetime import datetime, timedelta, timezone
from urllib.error import HTTPError, URLError
from urllib.parse import urlencode
from urllib.request import HTTPRedirectHandler, Request, build_opener

OWNER = "umbertotechnopreneur"
REPOSITORIES = {
    "AgentInbox", "HelpMe", "MarkVibe", "VibeKit", "VoiceDucker", "iAViews",
    "taskman", "thermalright-vibeware", "ulanzi-dock-vibeware",
    "VibeKit-private-archive-20261117",
}
ALLOWED = {f"{OWNER}/{name}".lower(): f"{OWNER}/{name}" for name in REPOSITORIES}
# These workflows offer a manual pickup (Store package or release rehearsal).
MANUAL_HANDOFFS = {
    "agentinbox": {"release.yml"},
    "helpme": {"store-msix.yml", "release.yml"},
    "markvibe": {"package-windows.yml"},
    "vibekit": {"helpme-store-msix.yml", "helpme-release.yml",
                "markvibe-package-windows.yml", "worktrail-release.yml", "package-missing.yml"},
}
VIBEKIT = f"{OWNER}/VibeKit".lower()
ACTIVE_STATES = ("requested", "pending", "waiting", "queued", "in_progress")


def emit(event, **fields):
    print(json.dumps({"event": event, **fields}, ensure_ascii=True), flush=True)


def repo_argument(value):
    if value.lower() not in ALLOWED:
        raise argparse.ArgumentTypeError("Expected an authorized owner/repository")
    return ALLOWED[value.lower()]


def credential(repos):
    hosted = os.environ.get("GITHUB_ACTIONS") == "true"
    token = os.environ.get("GH_TOKEN") or os.environ.get("GITHUB_TOKEN")
    if hosted:
        current = os.environ.get("GITHUB_REPOSITORY", "").lower()
        if not token or len(repos) != 1 or repos[0].lower() != current:
            raise RuntimeError("A hosted job must use a token for its own authorized repository")
    elif not token:
        result = subprocess.run(
            ["git", "-c", "credential.interactive=false", "credential", "fill"],
            input=f"protocol=https\nhost=github.com\nusername={OWNER}\n\n",
            text=True, capture_output=True, timeout=30, check=False,
            env={**os.environ, "GIT_TERMINAL_PROMPT": "0", "GCM_INTERACTIVE": "never"},
        )
        if result.returncode:
            raise RuntimeError("Git could not obtain a GitHub credential")
        fields = dict(line.split("=", 1) for line in result.stdout.splitlines() if "=" in line)
        token = fields.get("password")
    if not token:
        raise RuntimeError("No GitHub credential available")
    api = GitHub(token)
    if not hosted and api.get("/user")["login"].lower() != OWNER:
        raise RuntimeError("The authenticated account does not match the repository owner")
    return api


class NoRedirect(HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None


class GitHub:
    def __init__(self, token):
        self.headers = {
            "Authorization": "Bearer " + token,
            "Accept": "application/vnd.github+json",
            "X-GitHub-Api-Version": "2022-11-28",
            "User-Agent": "vibekit-actions-artifact-retention",
        }
        self.opener = build_opener(NoRedirect())
        self.last_delete = 0.0

    def request(self, path, method="GET", before_delete=None):
        if not path.startswith("/") or path.startswith("//"):
            raise ValueError("Expected a relative API path")
        for attempt in range(6):
            if method == "DELETE":
                time.sleep(max(0, 1.05 - (time.monotonic() - self.last_delete)))
                before_delete(attempt)
                self.last_delete = time.monotonic()
            request = Request("https://api.github.com" + path, headers=self.headers, method=method)
            try:
                with self.opener.open(request, timeout=45) as response:
                    if method == "DELETE":
                        if response.status != 204:
                            raise RuntimeError(f"Unexpected delete status {response.status}")
                        return
                    return json.load(response)
            except HTTPError as error:
                message = error.read(4096).lower()
                retry_after = error.headers.get("Retry-After")
                primary = error.headers.get("X-RateLimit-Remaining") == "0"
                limited = error.code == 429 or (error.code == 403 and (
                    retry_after or primary or b"rate limit" in message or b"abuse" in message
                ))
                if attempt == 5 or not (limited or error.code in (500, 502, 503, 504)):
                    raise
                if retry_after and retry_after.isdigit():
                    delay = int(retry_after) + 1
                elif primary and error.headers.get("X-RateLimit-Reset", "").isdigit():
                    delay = max(1, int(error.headers["X-RateLimit-Reset"]) - int(time.time()) + 2)
                else:
                    delay = (60 if limited else 2) * 2**attempt
            except (URLError, TimeoutError, ConnectionError):
                if attempt == 5:
                    raise
                delay = 2**attempt
            emit("retry", method=method, attempt=attempt + 1, seconds=delay)
            time.sleep(delay)

    def get(self, path):
        return self.request(path)

    def pages(self, path, key=None):
        for number in range(1, sys.maxsize):
            query = urlencode({"per_page": 100, "page": number})
            page = self.get(path + "?" + query)
            rows = page[key] if key else page
            if not isinstance(rows, list):
                raise RuntimeError(f"Unexpected response at {path}")
            yield rows
            if len(rows) < 100:
                return

    def all(self, path, key=None):
        return [item for page in self.pages(path, key) for item in page]


def artifact_list(api, root):
    rows = api.all(root + "/actions/artifacts", "artifacts")
    return {a["id"]: a for a in rows if not a["expired"]}


def load_runs(api, root, artifacts):
    pending = {a["workflow_run"]["id"] for a in artifacts.values() if a.get("workflow_run")}
    runs = {}
    if pending:
        for page_number, rows in enumerate(api.pages(root + "/actions/runs", "workflow_runs"), 1):
            for run in rows:
                if run["id"] in pending:
                    runs[run["id"]] = run
                    pending.remove(run["id"])
            if not pending or page_number >= 10:
                break
            if rows and max(pending) > max(r["id"] for r in rows) and len(pending) < 5:
                break
    for run_id in sorted(pending):
        try:
            runs[run_id] = api.get(f"{root}/actions/runs/{run_id}")
        except HTTPError as error:
            if error.code != 404:
                raise
            emit("missing_run", repo=root.removeprefix("/repos/"), run_id=run_id)
    return runs


def keep_reason(repo, run, run_id, now):
    if not run or not run_id or run.get("id") != run_id:
        return "missing-producer"
    if run.get("status") != "completed":
        return "active-or-unknown-producer"
    if not run.get("conclusion") or not run.get("event"):
        return "incomplete-producer"
    path = (run.get("path") or "").split("@", 1)[0].lower()
    if repo.lower() == VIBEKIT:
        filename = path.removeprefix(".github/workflows/")
        if (run["event"] == "release" or str(run.get("head_branch", "")).startswith("refs/tags/")
                or (run["event"] == "push" and run.get("head_branch") not in {"main", "dev"})
                or filename.endswith("-release.yml")
                or filename in {"widget-releases.yml", "nostalgia-beta.yml", "markvibe-package-windows.yml"}
                or "store" in filename and ("msix" in filename or "release" in filename)):
            return "release-or-store"
    if run["event"] == "workflow_dispatch":
        if not path.startswith(".github/workflows/"):
            return "unknown-manual-workflow"
        if path.removeprefix(".github/workflows/") in MANUAL_HANDOFFS.get(repo.split("/")[1].lower(), ()):
            try:
                completed = datetime.fromisoformat(run["updated_at"].replace("Z", "+00:00"))
            except (KeyError, ValueError, AttributeError):
                return "unknown-handoff-time"
            if completed.tzinfo is None:
                return "unknown-handoff-time"
            if now < completed + timedelta(hours=24):
                return "manual-pickup-24h"
    return None


def recent_successes(artifacts, runs):
    """Preserve two distinct successful runs for each artifact name."""
    by_name = defaultdict(set)
    for artifact in artifacts.values():
        producer_id = (artifact.get("workflow_run") or {}).get("id")
        run = runs.get(producer_id)
        if run and run.get("status") == "completed" and run.get("conclusion") == "success":
            by_name[artifact["name"]].add(producer_id)
    return {name: set(sorted(ids, key=lambda rid: (runs[rid].get("created_at") or "", rid),
                             reverse=True)[:2])
            for name, ids in by_name.items()}


def other_active_run(api, root, own_id):
    # The status filters cover nonterminal Actions states. Two IDs suffice because
    # only the calling cleanup itself may be ignored, including for reusable calls.
    for state in ACTIVE_STATES:
        for delay in (0, 1, 3):
            if delay:
                time.sleep(delay)
            page = api.get(f"{root}/actions/runs?status={state}&per_page=2")
            runs = page["workflow_runs"]
            count = page["total_count"]
            if not isinstance(runs, list):
                raise RuntimeError("Invalid active workflow inventory")
            ids = [run.get("id") for run in runs]
            for run_id in ids:
                if type(run_id) is int and run_id > 0 and run_id != own_id:
                    return run_id
            if (type(count) is int and count >= 0 and len(ids) == min(2, count)
                    and all(type(i) is int and i > 0 for i in ids) and len(set(ids)) == len(ids)):
                break
            # Status changes can briefly put the aggregate count out of sync
            # with the page. Only a consistent snapshot proves the state idle.
        else:
            raise RuntimeError(f"Active workflow inventory remained inconsistent for {state}")
    return None


def producer(api, root, run_id):
    try:
        return api.get(f"{root}/actions/runs/{run_id}")
    except HTTPError as error:
        if error.code != 404:
            raise
        return None


class BusyRepository(Exception):
    pass


class ProtectedProducer(Exception):
    pass


def verify_absence(api, root, removed):
    # The list can lag behind a successful DELETE. Probe the remaining IDs
    # directly before reporting any failure; never delete a second time here.
    for delay in (0, 2, 5, 10, 20):
        if delay:
            time.sleep(delay)
        remaining = artifact_list(api, root)
        stale = remaining.keys() & removed
        if not stale:
            return remaining
        if delay == 20:
            for aid in sorted(stale):
                try:
                    api.get(f"{root}/actions/artifacts/{aid}")
                except HTTPError as error:
                    if error.code not in (404, 410):
                        raise
                    del remaining[aid]
                else:
                    raise RuntimeError(f"Artifact {aid} is still present after DELETE")
            return remaining


def audit(api, repo, apply, details, own_id=None):
    root = "/repos/" + repo
    meta = api.get(root)
    if meta["full_name"].lower() != repo.lower() or meta["owner"]["login"].lower() != OWNER:
        raise RuntimeError("Repository identity changed")
    artifacts = artifact_list(api, root)
    runs = load_runs(api, root, artifacts)
    busy = other_active_run(api, root, own_id) if artifacts else None
    latest = recent_successes(artifacts, runs) if repo.lower() == VIBEKIT else {}
    keep = {}
    candidates = []
    now = datetime.now(timezone.utc)
    for aid, artifact in sorted(artifacts.items()):
        rid = (artifact.get("workflow_run") or {}).get("id")
        reason = "repository-active" if busy else keep_reason(repo, runs.get(rid), rid, now)
        if not reason and rid in latest.get(artifact["name"], ()):
            reason = "latest-two-successes"
        if reason:
            keep[aid] = reason
        else:
            candidates.append(aid)
        if details:
            emit("artifact", repo=repo, id=aid, name=artifact["name"], run=rid,
                 bytes=artifact["size_in_bytes"], reason=reason or "completed")
    emit("summary", repo=repo, archived=meta["archived"], total=len(artifacts),
         total_bytes=sum(a["size_in_bytes"] for a in artifacts.values()), active_run=busy,
         retained=len(keep), reasons=dict(Counter(keep.values())), candidates=len(candidates),
         bytes_to_free=sum(artifacts[aid]["size_in_bytes"] for aid in candidates))
    if not apply or not candidates:
        return

    def require_idle():
        active = other_active_run(api, root, own_id)
        if active:
            raise BusyRepository(active)

    deleted, absent = set(), set()
    # Work only on the initial snapshot, and refresh the producer immediately
    # before each DELETE, even when a throttled or interrupted request retries.
    try:
        for offset in range(0, len(candidates), 20):
            require_idle()
            for aid in candidates[offset:offset + 20]:
                rid = artifacts[aid]["workflow_run"]["id"]

                def guard(attempt):
                    if attempt:
                        try:
                            require_idle()
                        except HTTPError as error:
                            raise RuntimeError("Could not recheck repository activity") from error
                    run = producer(api, root, rid)
                    reason = keep_reason(repo, run, rid, datetime.now(timezone.utc))
                    if reason:
                        raise ProtectedProducer(reason)

                try:
                    api.request(f"{root}/actions/artifacts/{aid}", "DELETE", before_delete=guard)
                    deleted.add(aid)
                except ProtectedProducer as error:
                    emit("deferred", repo=repo, id=aid, reason=str(error))
                except HTTPError as error:
                    if error.code not in (404, 410):
                        raise
                    absent.add(aid)
            emit("progress", repo=repo, processed=min(offset + 20, len(candidates)),
                 candidates=len(candidates), deleted=len(deleted), already_absent=len(absent))
    except BusyRepository as error:
        emit("deferred", repo=repo, active_run=error.args[0], reason="repository-active")
    remaining = verify_absence(api, root, deleted | absent)
    emit("verified", repo=repo, deleted=len(deleted), already_absent=len(absent),
         freed_bytes=sum(artifacts[i]["size_in_bytes"] for i in deleted),
         current_count=len(remaining), current_bytes=sum(a["size_in_bytes"] for a in remaining.values()),
         deferred=len(candidates) - len(deleted) - len(absent))


def workflow_apply(event, requested):
    # Reusable Actions workflows receive the original caller's event.
    return event == "schedule" or (event == "workflow_dispatch" and requested == "true")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=repo_argument, action="append", required=True)
    parser.add_argument("--apply", action="store_true", help="Delete eligible artifacts")
    parser.add_argument("--workflow", action="store_true", help="Honor the hosted schedule or manual apply input")
    parser.add_argument("--details", action="store_true", help="List artifact decisions by ID")
    args = parser.parse_args()
    repos = list(dict.fromkeys(args.repo))
    hosted = os.environ.get("GITHUB_ACTIONS") == "true"
    if args.workflow and not hosted:
        parser.error("--workflow requires a GitHub Actions job")
    own_id = None
    if hosted:
        current = os.environ.get("GITHUB_RUN_ID", "")
        if not current.isascii() or not current.isdigit() or int(current) < 1:
            parser.error("Missing or invalid GitHub Actions run ID")
        own_id = int(current)
    apply = args.apply or (args.workflow and workflow_apply(
        os.environ.get("GITHUB_EVENT_NAME"), os.environ.get("REQUESTED_APPLY")))
    api = credential(repos)
    failed = False
    for repo in repos:
        try:
            audit(api, repo, apply, args.details, own_id)
        except (HTTPError, URLError, OSError, ValueError, RuntimeError, KeyError) as error:
            emit("error", repo=repo, message=str(error))
            failed = True
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
