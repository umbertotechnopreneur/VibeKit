"""Prune superseded GitHub Actions artifacts for the owner's repositories."""

import argparse
import json
import os
import re
import subprocess
import sys
import time
from collections import Counter, defaultdict
from urllib.error import HTTPError, URLError
from urllib.parse import quote, urlencode
from urllib.request import HTTPRedirectHandler, Request, build_opener

OWNER = "umbertotechnopreneur"
REPOSITORIES = {
    "AgentInbox", "HelpMe", "MarkVibe", "VibeKit", "VoiceDucker", "iAViews",
    "taskman", "thermalright-vibeware", "ulanzi-dock-vibeware",
    "VibeKit-private-archive-20261117",
}
ALLOWED = {f"{OWNER}/{name}".lower(): f"{OWNER}/{name}" for name in REPOSITORIES}
RELEASE = re.compile(r"(?:^|[^a-z0-9])(?:releases?|publish(?:ing)?|deployment)(?:$|[^a-z0-9])", re.I)
STORE = re.compile(r"store|(?:^|[^a-z0-9])msix(?:bundle|upload)?(?:$|[^a-z0-9])", re.I)
VERSION_TAG = re.compile(r"^v?\d+\.\d+(?:\.\d+)*(?:[-+].*)?$", re.I)
MARKVIBE = re.compile(r"^(MarkVibe)-\d+(?:\.\d+){2,3}(-Release-Windows)$", re.I)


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

    def request(self, path, method="GET"):
        if not path.startswith("/") or path.startswith("//"):
            raise ValueError("Expected a relative API path")
        for attempt in range(6):
            if method == "DELETE":
                time.sleep(max(0, 1.05 - (time.monotonic() - self.last_delete)))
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


def release_refs(api, root):
    tags = api.all(root + "/tags")
    names = {tag["name"] for tag in tags}
    tagged_shas = {tag["commit"]["sha"] for tag in tags}
    for release in api.all(root + "/releases"):
        name = release["tag_name"]
        if name not in names:
            target = release.get("target_commitish")
            if not target:
                raise RuntimeError("Release without a resolvable target")
            commit = api.get(root + "/commits/" + quote(target, safe=""))
            tagged_shas.add(commit["sha"])
        names.add(name)
    return names, tagged_shas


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


def protection(artifact, run, names, shas, repo):
    if not run:
        return "missing-run"
    if run["status"] != "completed":
        return "in-progress"
    branch = run.get("head_branch") or ""
    source = artifact.get("workflow_run") or {}
    path = run.get("path") or ""
    workflow = run.get("name") or ""
    if not path or not workflow or not run.get("head_sha") or not run.get("workflow_id"):
        return "incomplete-run"
    if run["event"] == "release" or "@refs/tags/" in path:
        return "release"
    # TaskMan uses release.yml for ordinary builds as well as tagged publications.
    workflow_path = path.split("@", 1)[0].lower()
    mixed_taskman = repo.lower().endswith("/taskman") and workflow_path == ".github/workflows/release.yml"
    if not mixed_taskman and (RELEASE.search(workflow_path) or RELEASE.search(workflow) or RELEASE.search(branch)):
        return "release"
    if artifact["name"].lower() == "release-bundle" or re.fullmatch(
            r"ThermalrightVibeWare-.+-Release", artifact["name"], re.I):
        return "release-bundle"
    if STORE.search(path) or STORE.search(workflow) or STORE.search(artifact["name"]):
        return "store"
    if (branch.startswith("refs/tags/") or branch in names or VERSION_TAG.fullmatch(branch)
            or run["head_sha"] in shas or source.get("head_sha") in shas):
        return "tag"
    if not branch or not run.get("conclusion") or not run.get("created_at"):
        return "incomplete-run"
    return None


def family(artifact, repo):
    # These filenames vary by product version but have a stable channel and platform.
    # Other names, including architecture, build mode and packaging format, stay distinct.
    name = MARKVIBE.sub(r"\1\2", artifact["name"])
    if repo.lower().endswith("/iaviews"):
        name = re.sub(r"^frontend-[0-9a-f]{40}$", "frontend", name, flags=re.I)
        name = re.sub(r"^lighthouse-reports-\d+$", "lighthouse-reports", name)
    return name


def make_plan(artifacts, runs, refs, repo):
    keep = {}
    groups = defaultdict(list)
    for artifact_id, artifact in artifacts.items():
        run = runs.get((artifact.get("workflow_run") or {}).get("id"))
        reason = protection(artifact, run, *refs, repo)
        if reason:
            keep[artifact_id] = reason
        else:
            groups[family(artifact, repo)].append(artifact)
    remove = set()
    for members in groups.values():
        run_ids = {artifact["workflow_run"]["id"] for artifact in members}
        # Prefer successful runs, filling empty slots with the most recent completed runs.
        def priority(run_id):
            run = runs[run_id]
            return run["conclusion"] == "success", run["created_at"], run_id

        latest = set(sorted(run_ids, key=priority, reverse=True)[:2])
        for artifact in members:
            aid = artifact["id"]
            if artifact["workflow_run"]["id"] in latest:
                keep[aid] = "latest-two"
            else:
                remove.add(aid)
    return keep, remove


def audit(api, repo, apply, details):
    root = "/repos/" + repo
    meta = api.get(root)
    if meta["full_name"].lower() != repo.lower() or meta["owner"]["login"].lower() != OWNER:
        raise RuntimeError("Repository identity changed")
    artifacts = artifact_list(api, root)
    if not artifacts:
        emit("summary", repo=repo, total=0, candidates=0, bytes_to_free=0)
        return
    runs = load_runs(api, root, artifacts)
    refs = release_refs(api, root)
    keep, remove = make_plan(artifacts, runs, refs, repo)
    amount = sum(artifacts[aid]["size_in_bytes"] for aid in remove)
    emit("summary", repo=repo, archived=meta["archived"], total=len(artifacts),
         total_bytes=sum(a["size_in_bytes"] for a in artifacts.values()),
         retained=len(keep), reasons=dict(Counter(keep.values())),
         candidates=len(remove), bytes_to_free=amount)
    if details:
        for aid, artifact in sorted(artifacts.items()):
            emit("artifact", repo=repo, id=aid, name=artifact["name"],
                 run=(artifact.get("workflow_run") or {}).get("id"),
                 bytes=artifact["size_in_bytes"], reason=keep.get(aid, "superseded"))
    if not apply or not remove:
        return

    # Work only from this initial snapshot. Replan between batches to account for
    # expiring survivors, new tags, new releases and runs that have been re-run.
    ordered = sorted(remove, key=lambda aid: (artifacts[aid]["created_at"], aid))
    deleted = set()
    absent = set()
    for start in range(0, len(ordered), 40):
        current = artifact_list(api, root)
        current_runs = load_runs(api, root, current)
        current_refs = release_refs(api, root)
        _, eligible = make_plan(current, current_runs, current_refs, repo)
        for aid in ordered[start:start + 40]:
            if aid not in current:
                absent.add(aid)
            elif aid in eligible:
                try:
                    api.request(f"{root}/actions/artifacts/{aid}", "DELETE")
                    deleted.add(aid)
                except HTTPError as error:
                    if meta["archived"] and error.code == 403:
                        emit("archive_access_denied", repo=repo, candidates=len(remove), deleted=len(deleted))
                    if error.code != 404:
                        raise
                    absent.add(aid)
        emit("progress", repo=repo, processed=min(start + 40, len(ordered)),
             candidates=len(ordered), deleted=len(deleted), already_absent=len(absent))
    remaining = artifact_list(api, root)
    if (deleted | absent) & remaining.keys():
        raise RuntimeError("A removed artifact ID still exists after verification")
    emit("verified", repo=repo, deleted=len(deleted), already_absent=len(absent),
         freed_bytes=sum(artifacts[i]["size_in_bytes"] for i in deleted),
         current_count=len(remaining), current_bytes=sum(a["size_in_bytes"] for a in remaining.values()),
         initial_retained_missing=sorted(keep.keys() - remaining.keys()),
         deferred=len(remove - deleted - absent))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--repo", type=repo_argument, action="append", required=True)
    parser.add_argument("--apply", action="store_true", help="Delete eligible artifacts")
    parser.add_argument("--details", action="store_true", help="List artifact decisions by ID")
    args = parser.parse_args()
    repos = list(dict.fromkeys(args.repo))
    api = credential(repos)
    failed = False
    for repo in repos:
        try:
            audit(api, repo, args.apply, args.details)
        except (HTTPError, URLError, OSError, ValueError, RuntimeError, KeyError) as error:
            emit("error", repo=repo, message=str(error))
            failed = True
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
