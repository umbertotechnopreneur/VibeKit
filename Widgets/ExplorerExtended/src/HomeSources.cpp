#include "HomeSources.h"

#include <shellapi.h>
#include <shlobj.h>
#include <wrl/client.h>

#include <algorithm>
#include <array>
#include <cwchar>
#include <memory>
#include <set>
#include <utility>

namespace {
using Microsoft::WRL::ComPtr;

struct CoFree {
    void operator()(void* value) const { CoTaskMemFree(value); }
};
using ShellString = std::unique_ptr<wchar_t, CoFree>;

std::wstring PathLabel(const std::wstring& path)
{
    const size_t end = path.find_last_not_of(L"/\\");
    if (end == std::wstring::npos || (end == 1 && path[1] == L':')) {
        return path;
    }
    const size_t previous = path.find_last_of(L"/\\", end);
    const size_t start = previous == std::wstring::npos ? 0 : previous + 1;
    return path.substr(start, end + 1 - start);
}

std::wstring FolderPath(REFKNOWNFOLDERID folder)
{
    PWSTR result{};
    if (FAILED(SHGetKnownFolderPath(folder, KF_FLAG_DONT_VERIFY, nullptr, &result))) {
        return {};
    }
    const ShellString data(result);
    return data.get();
}

int ShellNamespaceIcon(PIDLIST_ABSOLUTE id, int fallback)
{
    if (!id) {
        return fallback;
    }
    SHFILEINFOW info{};
    const auto result = SHGetFileInfoW(reinterpret_cast<PCWSTR>(id), 0, &info, sizeof(info),
        SHGFI_PIDL | SHGFI_SYSICONINDEX);
    CoTaskMemFree(reinterpret_cast<void*>(id));
    return result ? info.iIcon : fallback;
}

std::wstring LocalDate(FILETIME date)
{
    FILETIME local{};
    SYSTEMTIME time{};
    if (!FileTimeToLocalFileTime(&date, &local) || !FileTimeToSystemTime(&local, &time)) {
        return {};
    }
    wchar_t formattedDate[64]{};
    wchar_t formattedTime[64]{};
    GetDateFormatW(LOCALE_USER_DEFAULT, DATE_SHORTDATE, &time, nullptr, formattedDate, ARRAYSIZE(formattedDate));
    GetTimeFormatW(LOCALE_USER_DEFAULT, TIME_NOSECONDS, &time, nullptr, formattedTime, ARRAYSIZE(formattedTime));
    return std::wstring(formattedDate) + L" " + formattedTime;
}

std::wstring ReadLink(IShellLinkW& link, IPersistFile& file, const std::wstring& shortcut)
{
    if (FAILED(file.Load(shortcut.c_str(), STGM_READ))) {
        return {};
    }
    std::wstring target(32768, L'\0');
    if (FAILED(link.GetPath(target.data(), static_cast<int>(target.size()), nullptr, SLGP_RAWPATH))) {
        return {};
    }
    target.resize(std::wcslen(target.c_str()));
    if (target.find(L'%') != std::wstring::npos) {
        const DWORD required = ExpandEnvironmentStringsW(target.c_str(), nullptr, 0);
        if (required > 1 && required <= 32768) {
            std::wstring expanded(required, L'\0');
            const DWORD count = ExpandEnvironmentStringsW(target.c_str(), expanded.data(), required);
            if (count && count <= required) {
                expanded.resize(count - 1);
                target = std::move(expanded);
            }
        }
    }
    return target;
}
}

HomeItem HomeReference(const ProjectReference& reference, bool showPath)
{
    HomeItem item;
    item.name = PathLabel(reference.path);
    item.path = reference.path;
    item.identity = reference.path;
    item.isFolder = reference.isFolder;
    item.detail = showPath ? reference.path : reference.isFolder ? L"Cartella" : L"File";

    std::wstring sample = L"item";
    if (!reference.isFolder) {
        const auto dot = item.name.find_last_of(L'.');
        if (dot != std::wstring::npos && item.name.size() - dot < MAX_PATH - 4) {
            sample += item.name.substr(dot);
        }
    }
    SHFILEINFOW shell{};
    if (SHGetFileInfoW(sample.c_str(), reference.isFolder ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL,
        &shell, sizeof(shell), SHGFI_USEFILEATTRIBUTES | SHGFI_SYSICONINDEX | SHGFI_SMALLICON | SHGFI_TYPENAME)) {
        item.icon = shell.iIcon;
        if (!showPath && !reference.isFolder && shell.szTypeName[0]) {
            item.detail = shell.szTypeName;
        }
    }
    return item;
}

std::vector<HomeItem> HomeDrives()
{
    std::vector<HomeItem> items;
    const DWORD available = GetLogicalDrives();
    for (int letter = 0; letter < 26; ++letter) {
        if (!(available & (1u << letter))) {
            continue;
        }
        const wchar_t root[]{static_cast<wchar_t>(L'A' + letter), L':', L'\\', L'\0'};
        HomeItem item = HomeReference({root, true}, false);
        item.name = std::wstring(root, 2);
        const UINT type = GetDriveTypeW(root);
        SHSTOCKICONINFO stock{};
        stock.cbSize = sizeof(stock);
        const auto stockId = type == DRIVE_REMOTE ? SIID_DRIVENET
            : type == DRIVE_REMOVABLE ? SIID_DRIVEREMOVE
            : type == DRIVE_CDROM ? SIID_DRIVECD : SIID_DRIVEFIXED;
        if (SUCCEEDED(SHGetStockIconInfo(stockId, SHGSI_SYSICONINDEX, &stock))) {
            item.icon = stock.iSysImageIndex;
        }
        if (type == DRIVE_FIXED) {
            wchar_t label[MAX_PATH]{};
            if (GetVolumeInformationW(root, label, ARRAYSIZE(label), nullptr, nullptr, nullptr, nullptr, 0)
                && label[0]) {
                item.name = std::wstring(label) + L" (" + item.name + L")";
            }
        }
        items.push_back(std::move(item));
    }
    return items;
}

std::vector<HomeItem> HomeQuickAccess()
{
    std::vector<HomeItem> result;
    ComPtr<IShellItem> quick;
    // The Quick Access namespace may not be present on older versions of Windows.
    if (SUCCEEDED(SHCreateItemFromParsingName(L"shell:::{679F85CB-0220-4080-B29B-5540CC05AAB6}",
        nullptr, IID_PPV_ARGS(quick.GetAddressOf())))) {
        ComPtr<IEnumShellItems> items;
        if (SUCCEEDED(quick->BindToHandler(nullptr, BHID_EnumItems, IID_PPV_ARGS(items.GetAddressOf())))) {
            std::set<std::wstring> paths;
            ComPtr<IShellItem> folder;
            while (result.size() < 8 && items->Next(1, folder.ReleaseAndGetAddressOf(), nullptr) == S_OK) {
                SFGAOF attributes{};
                constexpr SFGAOF folderType = SFGAO_FOLDER | SFGAO_FILESYSTEM;
                if (FAILED(folder->GetAttributes(folderType, &attributes)) || attributes != folderType) {
                    continue;
                }
                PWSTR rawPath{};
                if (FAILED(folder->GetDisplayName(SIGDN_FILESYSPATH, &rawPath))) {
                    continue;
                }
                const ShellString path(rawPath);
                if (!paths.insert(path.get()).second) {
                    continue;
                }
                HomeItem item = HomeReference({path.get(), true}, true);
                PIDLIST_ABSOLUTE id{};
                if (SUCCEEDED(SHGetIDListFromObject(folder.Get(), &id))) {
                    item.icon = ShellNamespaceIcon(id, item.icon);
                }
                PWSTR rawName{};
                if (SUCCEEDED(folder->GetDisplayName(SIGDN_NORMALDISPLAY, &rawName))) {
                    const ShellString name(rawName);
                    item.name = name.get();
                }
                result.push_back(std::move(item));
            }
        }
    }
    if (!result.empty()) {
        return result;
    }
    struct KnownLocation { const KNOWNFOLDERID* id; const wchar_t* label; };
    const std::array known{
        KnownLocation{&FOLDERID_Desktop, L"Desktop"}, KnownLocation{&FOLDERID_Downloads, L"Download"},
        KnownLocation{&FOLDERID_Documents, L"Documenti"}, KnownLocation{&FOLDERID_Pictures, L"Immagini"}
    };
    for (const auto& folder : known) {
        if (auto path = FolderPath(*folder.id); !path.empty()) {
            HomeItem item = HomeReference({std::move(path), true}, true);
            item.name = folder.label;
            PIDLIST_ABSOLUTE id{};
            if (SUCCEEDED(SHGetKnownFolderIDList(*folder.id, KF_FLAG_DONT_VERIFY, nullptr, &id))) {
                item.icon = ShellNamespaceIcon(id, item.icon);
            }
            result.push_back(std::move(item));
        }
    }
    return result;
}

std::vector<HomeItem> HomeRecent()
{
    const auto folder = FolderPath(FOLDERID_Recent);
    if (folder.empty()) {
        return {};
    }
    WIN32_FIND_DATAW entry{};
    const HANDLE search = FindFirstFileW((folder + L"\\*.lnk").c_str(), &entry);
    if (search == INVALID_HANDLE_VALUE) {
        return {};
    }
    std::vector<WIN32_FIND_DATAW> links;
    do {
        if (!(entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY)) {
            links.push_back(entry);
        }
    } while (FindNextFileW(search, &entry));
    FindClose(search);
    std::stable_sort(links.begin(), links.end(), [](const auto& a, const auto& b) {
        return CompareFileTime(&a.ftLastWriteTime, &b.ftLastWriteTime) > 0;
    });

    ComPtr<IShellLinkW> link;
    ComPtr<IPersistFile> file;
    if (FAILED(CoCreateInstance(CLSID_ShellLink, nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(link.GetAddressOf()))) || FAILED(link.As(&file))) {
        return {};
    }
    std::vector<HomeItem> result;
    for (const auto& candidate : links) {
        const std::wstring shortcut = folder + L"\\" + candidate.cFileName;
        const auto target = ReadLink(*link.Get(), *file.Get(), shortcut);
        if (target.empty()) {
            continue;
        }
        HomeItem item = HomeReference({target, false}, true);
        item.shortcut = shortcut;
        item.detail = LocalDate(candidate.ftLastWriteTime);
        const auto fileTime = (static_cast<ULONGLONG>(candidate.ftLastWriteTime.dwHighDateTime) << 32)
            | candidate.ftLastWriteTime.dwLowDateTime;
        item.identity = shortcut + L"|" + std::to_wstring(fileTime);
        result.push_back(std::move(item));
    }
    return result;
}
