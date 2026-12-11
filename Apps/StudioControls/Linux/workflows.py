"""Compose GTK editor drafts. The shared core validates and atomically persists each accepted edit."""

from copy import deepcopy
from uuid import UUID, uuid4

LEGACY_PROJECT_ID = str(UUID(int=0))


def new_step(scene, seconds=15, note="", transition="default"):
    return dict(id=str(uuid4()), scene=scene, seconds=seconds, note=note, transition=transition)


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

    def _edit(self, kind, **arguments):
        # GTK commits each confirmed dialog action immediately. WinUI applies this same
        # edit to an in-memory draft until the operator accepts the enclosing dialog.
        try:
            result = self.bridge.live("libraryEdit", library=self.data, edit=dict(kind=kind, **arguments))
        except (ValueError, OSError, TypeError):
            self.data = deepcopy(self._saved)
            raise
        self.data = result["library"]
        self.save()
        return result["workflowId"]

    def select_project(self, project_id):
        self._edit("selectProject", id=project_id)

    def create_project(self, name):
        self._edit("createProject", name=name)
        return self.project

    def rename_project(self, project_id, name):
        self._edit("renameProject", id=project_id, name=name)

    def duplicate_project(self, name, workflow_id, prepare):
        result = self.bridge.live("libraryEdit", library=self.data, workflowId=workflow_id,
                                  edit=dict(kind="duplicateProject", id=self.project["id"], name=name))
        project = next(item for item in result["library"]["projects"]
                       if item["id"] == result["library"]["activeProjectId"])
        prepare(project)
        self.data = result["library"]
        self.save()
        return result["workflowId"]

    def remove_project(self, project_id):
        self._edit("removeProject", id=project_id)

    def create_workflow(self, name, source=None, *, target_seconds=...):
        arguments = dict(name=name)
        if target_seconds is not ...:
            arguments.update(setTarget=True, targetSeconds=target_seconds)
        if source is not None:
            arguments["id"] = source["id"]
        workflow_id = self._edit("duplicateWorkflow" if source is not None else "createWorkflow", **arguments)
        return next(w for w in self.project["workflows"] if w["id"] == workflow_id)

    def rename_workflow(self, workflow_id, name, *, target_seconds=...):
        arguments = dict(id=workflow_id, name=name)
        if target_seconds is not ...:
            arguments.update(setTarget=True, targetSeconds=target_seconds)
        self._edit("renameWorkflow", **arguments)

    def remove_workflow(self, workflow_id):
        self._edit("removeWorkflow", id=workflow_id)
