#pragma once

#include <windows.h>

#include <string>
#include <vector>

struct ProjectReference {
    std::wstring path;
    bool isFolder{};
};

enum class SortOrder : DWORD { Manual, Name, Type };
enum class ViewMode : DWORD { Details, LargeIcons, SmallIcons, List };

struct ProjectSettings {
    SortOrder order = SortOrder::Manual;
    ViewMode view = ViewMode::Details;
};

enum class ReferenceList { Projects, Favorites, HiddenRecent };

LSTATUS ReadReferences(ReferenceList list, std::vector<ProjectReference>& projects);
LSTATUS SaveReferences(ReferenceList list, const std::vector<ProjectReference>& projects);

LSTATUS ReadProjects(std::vector<ProjectReference>& projects);
LSTATUS SaveProjects(const std::vector<ProjectReference>& projects);
ProjectSettings ReadProjectSettings();
LSTATUS SaveProjectSettings(ProjectSettings settings);
HANDLE CreateProjectInstanceMutex();
