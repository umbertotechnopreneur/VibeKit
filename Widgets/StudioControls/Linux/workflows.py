"""Compose GTK editor drafts. The shared core validates and atomically persists each accepted edit."""

from copy import deepcopy
from uuid import UUID, uuid4

LEGACY_PROJECT_ID = str(UUID(int=0))


def new_step(scene, seconds=15, note="", transition="default"):
    return dict(id=str(uuid4()), scene=scene, seconds=seconds, note=note, transition=transition)


def _workflow(name):
    return dict(id=str(uuid4()), name=name, targetSeconds=180, steps=[])


def _project(key, name):
    return dict(id=key, name=name, workflows=[_workflow("Workflow 1")])


class StudioLibrary:
    def __init__(self, path, name, *, bridge):
        self.bridge = bridge
        self.data = bridge.live("libraryLoad", path=str(path), name=name)
        self._saved = deepcopy(self.data)

    def save(self):
        try:
            saved = self.bridge.live("librarySave", library=self.data)
        except (ValueError, OSError, TypeError):
            self.data = deepcopy(self._saved)
            raise
        self._saved = saved

    @property
    def project(self):
        return next(p for p in self.data["projects"] if p["id"] == self.data["activeProjectId"])

    def select_project(self, project_id):
        self.data["activeProjectId"] = project_id
        self.save()

    def create_project(self, name):
        project = _project(str(uuid4()), name)
        self.data["projects"].append(project)
        self.select_project(project["id"])
        return project

    @staticmethod
    def _find(entries, entry_id):
        for entry in entries:
            if entry["id"] == entry_id:
                return entry
        raise ValueError("The selected project or workflow no longer exists.")

    def rename_project(self, project_id, name):
        self._find(self.data["projects"], project_id)["name"] = name
        self.save()

    def remove_project(self, project_id):
        projects = self.data["projects"]
        if len(projects) <= 1:
            raise ValueError("Keep at least one project.")
        projects.remove(self._find(projects, project_id))
        if self.data["activeProjectId"] == project_id:
            self.data["activeProjectId"] = projects[0]["id"]
        self.save()

    def create_workflow(self, name, source=None):
        workflow = _workflow(name)
        if source is not None:
            workflow["targetSeconds"] = source["targetSeconds"]
            workflow["steps"] = [
                new_step(
                    step["scene"], step["seconds"], step["note"], step.get("transition", "default")
                )
                for step in source["steps"]
            ]
        self.project["workflows"].append(workflow)
        self.save()
        return workflow

    def rename_workflow(self, workflow_id, name):
        self._find(self.project["workflows"], workflow_id)["name"] = name
        self.save()

    def remove_workflow(self, workflow_id):
        workflows = self.project["workflows"]
        if len(workflows) <= 1:
            raise ValueError("Keep at least one workflow in this project.")
        workflows.remove(self._find(workflows, workflow_id))
        self.save()
