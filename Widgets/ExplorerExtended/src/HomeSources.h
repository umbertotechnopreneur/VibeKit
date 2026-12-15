#pragma once

#include "Projects.h"

#include <string>
#include <vector>

struct HomeItem {
    std::wstring name;
    std::wstring path;
    std::wstring detail;
    std::wstring identity;
    std::wstring shortcut;
    int icon = -2;
    bool isFolder = false;
};

std::vector<HomeItem> HomeDrives();
std::vector<HomeItem> HomeQuickAccess();
std::vector<HomeItem> HomeRecent();
HomeItem HomeReference(const ProjectReference& reference, bool showPath);
