"""Reuse fresh suite packages from the successful PR for the exact promoted tree."""
from datetime import datetime, timedelta, timezone
import os
import subprocess

from reuse_pr import github, successful_run


def reusable_run(repo, head, base, tree, api=github, find_run=successful_run, now=None):
    """Require verified PR provenance and both unexpired package artifacts under one day old."""
    run_id = find_run(repo, head, base, tree, api)
    if not run_id:
        return None
    metadata = api(f"repos/{repo}/actions/runs/{run_id}")
    if metadata["conclusion"] != "success" or metadata["event"] != "pull_request":
        return None
    artifacts = api(f"repos/{repo}/actions/runs/{run_id}/artifacts?per_page=100")["artifacts"]
    now = now or datetime.now(timezone.utc)
    for name in ("nostalgia-windows", "nostalgia-debian"):
        matches = [item for item in artifacts if item["name"] == name]
        if len(matches) != 1 or matches[0]["expired"] or matches[0]["size_in_bytes"] <= 0:
            return None
        created = datetime.fromisoformat(matches[0]["created_at"].replace("Z", "+00:00"))
        if not timedelta(0) <= now - created <= timedelta(days=1):
            return None
    return run_id


if __name__ == "__main__":
    try:
        tree = subprocess.check_output(["git", "rev-parse", "HEAD^{tree}"], text=True).strip()
        base = subprocess.check_output(["git", "rev-parse", "HEAD^1"], text=True).strip()
        run = reusable_run(os.environ["GITHUB_REPOSITORY"], os.environ["GITHUB_SHA"], base, tree)
    except (OSError, ValueError, KeyError, TypeError, subprocess.CalledProcessError) as error:
        print(f"Verified packages unavailable; build once for this release ({type(error).__name__}).")
    else:
        if run:
            with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as output:
                print(f"run={run}", file=output)
            print(f"Reuse the exact tested packages from PR run {run}; no release rebuild.")
