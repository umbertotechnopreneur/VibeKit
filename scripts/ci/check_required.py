"""Require one consolidated Nostalgia pipeline instead of five duplicate packagers."""
import json
import os

from select_projects import EFFECTS


def required_jobs(projects):
    """Map changed products to their actual CI jobs, keeping suite failures mandatory."""
    required = set(projects)
    if required & EFFECTS:
        required.difference_update(EFFECTS)
        required.add("nostalgia-suite")
    if "worktrail" in required:
        required.add("worktrail-scripts")
    return required


def validate(results):
    """Reject failed/cancelled selection or any missing, skipped or failing required job."""
    if results["changes"]["result"] != "success":
        raise ValueError("Project selection failed or was cancelled.")
    selected = json.loads(results["changes"]["outputs"]["projects"])
    failed = [name for name in required_jobs(selected) if results.get(name, {}).get("result") != "success"]
    if failed:
        raise ValueError("Required pipelines failed, were cancelled or skipped: " + ", ".join(sorted(failed)))


if __name__ == "__main__":
    validate(json.loads(os.environ["JOB_RESULTS"]))
    print("Every selected pipeline succeeded; duplicate packagers and unrelated projects were skipped.")
