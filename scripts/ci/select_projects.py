#!/usr/bin/env python3
"""Select independent VibeKit pipelines from a complete Git diff."""

import argparse
import json
import os
import subprocess

from pathlib import Path, PurePosixPath

CATALOG = json.loads(Path(__file__).with_name("projects.json").read_text(encoding="utf-8"))
PROJECTS = {slug: item["path"] for slug, item in CATALOG.items()}


def is_documentation(path):
    file = PurePosixPath(path)
    return file.suffix in {".md", ".mdx", ".markdown", ".rst", ".adoc"} or (
        "docs" in file.parts[:-1] and file.suffix in {".png", ".jpg", ".jpeg", ".webp", ".svg", ".pdf"}
    )


FAMILY_ROOT = "Widgets/Nostalgia/"
NOSTALGIA = {
    "desktop-ripple": FAMILY_ROOT + "WaterRipple/",
    "retro-terminal": FAMILY_ROOT + "RetroTerminal/",
    "vignette": FAMILY_ROOT + "Vignette/",
    "crt-degauss": FAMILY_ROOT + "CrtDegauss/",
    "retro-sound": FAMILY_ROOT + "RetroSound/",
}


EFFECTS = set(NOSTALGIA)
NON_BUILD_INPUTS = {
    "scripts/bash/common.sh",
    "scripts/powershell/Common.ps1",
    "scripts/packaging/Import-VibeWareDevelopmentSigning.cmd",
    "scripts/packaging/Import-VibeWareDevelopmentSigning.ps1",
    "scripts/release/projects.json",
    "scripts/release/release.py",
    "scripts/release/test_release.py",
    "scripts/ci/projects.json",
    "scripts/ci/check_required.py",
    "scripts/ci/reuse_nostalgia.py",
    "scripts/ci/reuse_pr.py",
    "scripts/ci/select_projects.py",
}


class SelectionError(ValueError):
    '''An input could not be routed safely.'''


# CRT Degauss also compiles Retro Terminal's capture implementation from source.
CRT_RENDERER_INPUTS = {
    NOSTALGIA["retro-terminal"] + "Windows/" + name for name in (
        "Renderer.cpp", "Renderer.h", "EffectSettings.h", "PresentationRetry.h", "RippleFrameInput.h")
}


def select_paths(paths):
    """Include both sides of renames and every consumer of shared scripts."""
    selected = set()
    for path in paths:
        if is_documentation(path):
            continue
        if path == ".github/workflows/package-missing.yml":
            selected.update({"ghostty-shaders", "worktrail"})
            continue
        if path == ".github/workflows/widget-releases.yml":
            selected.add("openai-usage")
            continue
        if path in {".github/workflows/ci-nostalgia-suite.yml", ".github/workflows/nostalgia-beta.yml"}:
            selected.update(EFFECTS)
            continue
        consumers = {
            slug for slug, item in CATALOG.items()
            if any(path == shared or (shared.endswith("/") and path.startswith(shared))
                   for shared in item["shared"])
        }
        selected.update(consumers)
        if path.startswith(("Widgets/Shared/", "scripts/", ".github/actions/")):
            coordinator_test = path.startswith("scripts/ci/test_") and path.endswith(".py")
            if not (consumers or coordinator_test or path in NON_BUILD_INPUTS):
                raise SelectionError(f"Declare the consumers of {path} in scripts/ci/projects.json, "
                                     "or mark it as a non-build input in the selector.")
            continue
        if path.startswith(FAMILY_ROOT) and not path.startswith(tuple(NOSTALGIA.values())):
            selected.update(EFFECTS)
            continue
        if path in CRT_RENDERER_INPUTS:
            selected.add("crt-degauss")
        for project, prefix in PROJECTS.items():
            if path.startswith(prefix) or path in {
                f".github/workflows/ci-{project}.yml",
                f".github/workflows/{project}-release.yml",
                f".github/workflows/{project}-package-windows.yml",
                f".github/workflows/{project}-store-msix.yml",
                f".github/workflows/{project}-debug-msix.yml",
                f".github/workflows/{project}-codeql.yml",
                f".github/workflows/{project}-dependency-review.yml",
                f".github/workflows/ci-{project}-scripts.yml",
            }:
                selected.add(project)
    return [project for project in PROJECTS if project in selected]


def changed_projects(base, head, event):
    """Compare the full push or pull request against its Git base."""
    if not base or set(base) == {"0"}:
        raise SelectionError("The comparison requires a Git base commit.")
    # PRs compare with their merge base; pushes include every pushed commit.
    comparison = f"{base}{'...' if event == 'pull_request' else '..'}{head}"
    try:
        result = subprocess.run(
            ["git", "diff", "--name-only", "--no-renames", "-z", comparison, "--"],
            check=True, capture_output=True,
        )
    except subprocess.CalledProcessError as error:
        raise SelectionError(f"Cannot resolve Git comparison {comparison}.") from error
    paths = os.fsdecode(result.stdout).rstrip("\0").split("\0")
    return select_paths(path for path in paths if not retention_only(comparison, path))


def retention_only(comparison, path):
    workflow = PurePosixPath(path)
    if workflow.parent != PurePosixPath(".github/workflows") or not (
            workflow.name.startswith("ci-") and workflow.suffix == ".yml"):
        return False
    # The coordinator still lints the workflow. An expiry-only edit needs no package build.
    difference = subprocess.run(
        ["git", "--literal-pathspecs", "diff", "--exit-code", "--no-ext-diff",
         "-I", "^          retention-days: [0-9]+[[:space:]]*$", comparison, "--", path],
        capture_output=True,
    )
    return difference.returncode == 0



def main():
    """Write a JSON selection for GitHub Actions and local inspection."""
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--event", default=os.getenv("EVENT_NAME", "push"))
    parser.add_argument("--base", default=os.getenv("BASE_SHA", ""))
    parser.add_argument("--head", default=os.getenv("HEAD_SHA", "HEAD"))
    parser.add_argument("--project", default=os.getenv("SELECTED_PROJECT", "all"),
                        choices=["all", *PROJECTS])
    parser.add_argument("--platform", default=os.getenv("SELECTED_PLATFORM", "all"),
                        choices=("all", "linux", "windows"))
    args = parser.parse_args()
    if args.event == "workflow_dispatch":
        projects = list(PROJECTS) if args.project == "all" else [args.project]
        if args.platform != "all":
            projects = [project for project in projects if args.platform in CATALOG[project]["platforms"]]
            if not projects:
                parser.exit(1, f"No {args.platform} project jobs are available for {args.project}.\n")
    else:
        try:
            projects = changed_projects(args.base, args.head, args.event)
        except SelectionError as error:
            parser.exit(1, f"{error}\n")
    result = json.dumps(projects, separators=(",", ":"))
    if output := os.getenv("GITHUB_OUTPUT"):
        with open(output, "a", encoding="utf-8") as stream:
            stream.write(f"projects={result}\n")
    print(result)


if __name__ == "__main__":
    main()
