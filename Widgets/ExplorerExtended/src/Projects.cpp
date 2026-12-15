#include "Projects.h"

#include <sddl.h>

#include <cwchar>

namespace {
constexpr wchar_t RegistryPath[] = L"Software\\VibeWare\\ExplorerExtended\\Projects";
constexpr DWORD MaxListBytes = 1024 * 1024;
constexpr LPCWSTR ListValue = L"References";

LPCWSTR ReferenceKey(ReferenceList list)
{
    switch (list) {
    case ReferenceList::Projects: return RegistryPath;
    case ReferenceList::Favorites: return L"Software\\VibeWare\\ExplorerExtended\\Favorites";
    case ReferenceList::HiddenRecent: return L"Software\\VibeWare\\ExplorerExtended\\HiddenRecent";
    }
    return RegistryPath;
}
constexpr LPCWSTR SettingsValue = L"ViewSettings";
constexpr DWORD ViewMask = 0xff;
constexpr DWORD OrderShift = 8;

LSTATUS SetProjectValue(LPCWSTR name, DWORD type, const void* data, DWORD size)
{
    return RegSetKeyValueW(HKEY_CURRENT_USER, RegistryPath, name, type, data, size);
}
}

LSTATUS ReadReferences(ReferenceList list, std::vector<ProjectReference>& projects)
{
    DWORD size = 0;
    LSTATUS status = RegGetValueW(HKEY_CURRENT_USER, ReferenceKey(list), ListValue,
        RRF_RT_REG_MULTI_SZ, nullptr, nullptr, &size);
    if (status == ERROR_FILE_NOT_FOUND || status == ERROR_PATH_NOT_FOUND) {
        projects.clear();
        return ERROR_SUCCESS;
    }
    if (status != ERROR_SUCCESS) {
        return status;
    }
    if (size < sizeof(wchar_t) || size > MaxListBytes || size % sizeof(wchar_t) != 0) {
        return ERROR_INVALID_DATA;
    }

    // RegGetValue can append null terminators to older or incomplete REG_MULTI_SZ values.
    std::vector<wchar_t> buffer(size / sizeof(wchar_t) + 2);
    size = static_cast<DWORD>(buffer.size() * sizeof(wchar_t));
    status = RegGetValueW(HKEY_CURRENT_USER, ReferenceKey(list), ListValue,
        RRF_RT_REG_MULTI_SZ, nullptr, buffer.data(), &size);
    if (status != ERROR_SUCCESS) {
        return status;
    }

    std::vector<ProjectReference> loaded;
    const wchar_t* position = buffer.data();
    const wchar_t* end = buffer.data() + buffer.size();
    while (position < end && *position != L'\0') {
        const wchar_t* next = std::wmemchr(position, L'\0', end - position);
        if (!next || next - position < 2 || (*position != L'D' && *position != L'F')) {
            return ERROR_INVALID_DATA;
        }
        loaded.push_back({std::wstring(position + 1, next), *position == L'D'});
        position = next + 1;
    }
    for (; position < end; ++position) {
        if (*position != L'\0') {
            return ERROR_INVALID_DATA;
        }
    }
    projects.swap(loaded);
    return ERROR_SUCCESS;
}

LSTATUS SaveReferences(ReferenceList list, const std::vector<ProjectReference>& projects)
{
    std::vector<wchar_t> buffer;
    for (const auto& project : projects) {
        if (buffer.size() + project.path.size() + 3 > MaxListBytes / sizeof(wchar_t)) {
            return ERROR_FILE_TOO_LARGE;
        }
        buffer.push_back(project.isFolder ? L'D' : L'F');
        buffer.insert(buffer.end(), project.path.begin(), project.path.end());
        buffer.push_back(L'\0');
    }
    if (buffer.empty()) {
        buffer.push_back(L'\0');
    }
    buffer.push_back(L'\0');
    return RegSetKeyValueW(HKEY_CURRENT_USER, ReferenceKey(list), ListValue, REG_MULTI_SZ, buffer.data(),
        static_cast<DWORD>(buffer.size() * sizeof(wchar_t)));
}

LSTATUS ReadProjects(std::vector<ProjectReference>& projects)
{
    return ReadReferences(ReferenceList::Projects, projects);
}

LSTATUS SaveProjects(const std::vector<ProjectReference>& projects)
{
    return SaveReferences(ReferenceList::Projects, projects);
}

ProjectSettings ReadProjectSettings()
{
    DWORD value = 0;
    DWORD size = sizeof(value);
    if (RegGetValueW(HKEY_CURRENT_USER, RegistryPath, SettingsValue,
        RRF_RT_REG_DWORD, nullptr, &value, &size) != ERROR_SUCCESS) {
        return {};
    }
    ProjectSettings settings;
    const DWORD order = value >> OrderShift;
    const DWORD view = value & ViewMask;
    if (order <= static_cast<DWORD>(SortOrder::Type)) {
        settings.order = static_cast<SortOrder>(order);
    }
    if (view <= static_cast<DWORD>(ViewMode::List)) {
        settings.view = static_cast<ViewMode>(view);
    }
    return settings;
}

LSTATUS SaveProjectSettings(ProjectSettings settings)
{
    const DWORD value = (static_cast<DWORD>(settings.order) << OrderShift)
        | static_cast<DWORD>(settings.view);
    return SetProjectValue(SettingsValue, REG_DWORD, &value, sizeof(value));
}

HANDLE CreateProjectInstanceMutex()
{
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        return nullptr;
    }
    DWORD size = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &size);
    std::vector<BYTE> buffer(size);
    const BOOL gotUser = size && GetTokenInformation(token, TokenUser, buffer.data(), size, &size);
    CloseHandle(token);
    if (!gotUser) {
        return nullptr;
    }
    LPWSTR sid = nullptr;
    if (!ConvertSidToStringSidW(reinterpret_cast<const TOKEN_USER*>(buffer.data())->User.Sid, &sid)) {
        return nullptr;
    }
    const std::wstring name = std::wstring(L"Global\\VibeWare.ExplorerExtended.Projects.") + sid;
    LocalFree(sid);
    return CreateMutexW(nullptr, FALSE, name.c_str());
}
