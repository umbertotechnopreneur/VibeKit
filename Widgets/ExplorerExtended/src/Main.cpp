#include "Projects.h"
#include "Home.h"
#include "WindowUi.h"

#include <commctrl.h>
#include <ole2.h>
#include <shellapi.h>
#include <shobjidl.h>
#include <uxtheme.h>
#include <windowsx.h>
#include <wrl/client.h>

#include <algorithm>
#include <array>
#include <optional>
#include <set>
#include <span>
#include <string_view>

namespace {
using Microsoft::WRL::ComPtr;

constexpr wchar_t WindowClass[] = L"VibeWare.ExplorerExtended.ProjectManager";
constexpr wchar_t WindowTitle[] = L"Gestione progetti";
constexpr DWORD WindowStyle = WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_THICKFRAME | WS_CLIPCHILDREN;
constexpr UINT BeginDragMessage = WM_APP + 1;
constexpr UINT DpiChangedMessage = 0x02e0;
constexpr UINT_PTR ScrollTimer = 1;

enum CommandId : UINT {
    Add = 100, Remove, Sort, View,
    AddFiles, AddFolders,
    SortManual, SortName, SortType,
    ViewDetails, ViewLarge, ViewSmall, ViewList
};

struct PathLess {
    bool operator()(const std::wstring& left, const std::wstring& right) const
    {
        return CompareStringOrdinal(left.c_str(), -1, right.c_str(), -1, TRUE) == CSTR_LESS_THAN;
    }
};

void ShowError(HWND window, const wchar_t* message, DWORD error = ERROR_SUCCESS)
{
    std::wstring text = message;
    wchar_t detail[512]{};
    if (error && FormatMessageW(FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS,
        nullptr, error, 0, detail, ARRAYSIZE(detail), nullptr)) {
        text += L"\n\n";
        text += detail;
    }
    MessageBoxW(window, text.c_str(), WindowTitle, MB_OK | MB_ICONERROR);
}

std::wstring DisplayName(const std::wstring& path)
{
    const auto end = path.find_last_not_of(L"\\/");
    if (end == std::wstring::npos || (end == 1 && path[1] == L':')) {
        return path;
    }
    const auto slash = path.find_last_of(L"\\/", end);
    const size_t start = slash == std::wstring::npos ? 0 : slash + 1;
    return path.substr(start, end + 1 - start);
}

std::wstring AbsolutePath(const std::wstring& path)
{
    const DWORD capacity = GetFullPathNameW(path.c_str(), 0, nullptr, nullptr);
    if (!capacity) {
        return {};
    }
    std::wstring result(capacity, L'\0');
    const DWORD length = GetFullPathNameW(path.c_str(), capacity, result.data(), nullptr);
    if (!length || length >= capacity) {
        return {};
    }
    result.resize(length);
    return result;
}

HIMAGELIST ShellImages(UINT size)
{
    SHFILEINFOW info{};
    return reinterpret_cast<HIMAGELIST>(SHGetFileInfoW(L"folder", FILE_ATTRIBUTE_DIRECTORY,
        &info, sizeof(info), SHGFI_USEFILEATTRIBUTES | SHGFI_SYSICONINDEX | size));
}

struct Row {
    size_t project{};
    std::wstring name;
    std::wstring type;
    int image = I_IMAGENONE;
};

Row MakeRow(size_t index, const ProjectReference& project)
{
    Row row;
    row.project = index;
    row.name = DisplayName(project.path);
    row.type = project.isFolder ? L"Cartella" : L"File";

    // Query an association from the extension so drawing does not access the target drive.
    std::wstring example = L"item";
    if (!project.isFolder) {
        const auto extension = row.name.find_last_of(L'.');
        if (extension != std::wstring::npos && row.name.size() - extension < MAX_PATH - 4) {
            example += row.name.substr(extension);
        }
    }
    SHFILEINFOW info{};
    if (SHGetFileInfoW(example.c_str(), project.isFolder ? FILE_ATTRIBUTE_DIRECTORY : FILE_ATTRIBUTE_NORMAL,
        &info, sizeof(info), SHGFI_USEFILEATTRIBUTES | SHGFI_SYSICONINDEX | SHGFI_SMALLICON | SHGFI_TYPENAME)) {
        row.image = info.iIcon;
        if (!project.isFolder && info.szTypeName[0]) {
            row.type = info.szTypeName;
        }
    }
    return row;
}

constexpr std::array<const wchar_t*, 2> ColumnLabels{L"Nome", L"Tipo"};
constexpr std::array<UINT, 4> ListViews{LV_VIEW_DETAILS, LV_VIEW_ICON, LV_VIEW_SMALLICON, LV_VIEW_LIST};

class ProjectsWindow;

class ProjectDropTarget final : public IDropTarget {
public:
    explicit ProjectDropTarget(ProjectsWindow& window) : window_(window) {}

    IFACEMETHODIMP QueryInterface(REFIID iid, void** object) override
    {
        if (!object) {
            return E_POINTER;
        }
        *object = nullptr;
        if (iid != IID_IUnknown && iid != IID_IDropTarget) {
            return E_NOINTERFACE;
        }
        *object = static_cast<IDropTarget*>(this);
        AddRef();
        return S_OK;
    }

    IFACEMETHODIMP_(ULONG) AddRef() override { return ++references_; }

    IFACEMETHODIMP_(ULONG) Release() override
    {
        const ULONG references = --references_;
        if (!references) {
            delete this;
        }
        return references;
    }

    IFACEMETHODIMP DragEnter(IDataObject* object, DWORD, POINTL, DWORD* effect) override;
    IFACEMETHODIMP DragOver(DWORD, POINTL, DWORD* effect) override;
    IFACEMETHODIMP DragLeave() override
    {
        canLink_ = false;
        return S_OK;
    }
    IFACEMETHODIMP Drop(IDataObject* object, DWORD, POINTL, DWORD* effect) override;

private:
    ProjectsWindow& window_;
    ULONG references_ = 1;
    bool canLink_ = false;
};

class ProjectsWindow {
public:
    void Show(HWND owner);
    bool AddReferences(std::span<const std::wstring> paths, bool fromFolderPicker = false);

private:
    struct DropSlot {
        int row;
        bool after;
        bool operator==(const DropSlot&) const = default;
        int Index() const { return row + (after ? 1 : 0); }
    };

    static LRESULT CALLBACK Dispatch(HWND window, UINT message, WPARAM wparam, LPARAM lparam);
    static LRESULT CALLBACK ListSubclass(HWND list, UINT message, WPARAM wparam, LPARAM lparam,
        UINT_PTR, DWORD_PTR context);

    LRESULT OnMessage(UINT message, WPARAM wparam, LPARAM lparam);
    LRESULT OnNotify(NMHDR& header);
    bool CreateControls();
    void SetDpi(UINT dpi);
    void SetColors();
    void Layout();
    void Rebuild(const std::vector<std::wstring>& keepSelection = {});
    std::vector<size_t> SelectedProjects() const;
    std::vector<std::wstring> SelectedPaths() const;
    void UpdateToolbar() const;
    bool Save(std::vector<ProjectReference> projects, const std::vector<std::wstring>& selection);
    void ChangeSettings(ProjectSettings settings);
    void ChooseReferences(bool folders);
    void RemoveSelected();
    void OpenRow(int row);
    void Command(UINT command);
    void ShowMenu(UINT command, NMTOOLBARW& info);

    LRESULT DrawToolbar(NMTBCUSTOMDRAW& draw);
    LRESULT DrawList(NMLVCUSTOMDRAW& draw);
    void SizeToolbar();
    void DrawEmptyList() const;

    void StartDrag();
    void TrackDrag(bool autoScroll);
    void StopDrag(bool drop);
    void DrawInsertMark() const;
    std::optional<DropSlot> FindDropSlot(POINT position) const;

    int Px(int value) const { return MulDiv(value, dpi_, 96); }
    int FocusedRow() const
    {
        return ListView_GetNextItem(list_, -1, LVNI_FOCUSED | LVNI_SELECTED);
    }

    HWND window_{};
    HWND toolbar_{};
    HWND list_{};
    HFONT font_{};
    HIMAGELIST smallImages_{};
    UINT dpi_ = 96;
    int toolbarWidth_ = 0;
    ui::Theme theme_{};
    bool dropRegistered_ = false;
    bool dragging_ = false;
    bool updating_ = false;
    std::optional<DropSlot> dropSlot_;
    std::vector<ProjectReference> projects_;
    std::vector<Row> rows_;
    ProjectSettings settings_;
};

DWORD ReferenceDropEffect(DWORD allowed)
{
    if (allowed & DROPEFFECT_LINK) {
        return DROPEFFECT_LINK;
    }
    return allowed & DROPEFFECT_COPY;
}

FORMATETC FileDropFormat()
{
    return {CF_HDROP, nullptr, DVASPECT_CONTENT, -1, TYMED_HGLOBAL};
}

HRESULT ProjectDropTarget::DragEnter(IDataObject* object, DWORD, POINTL, DWORD* effect)
{
    auto format = FileDropFormat();
    canLink_ = object && object->QueryGetData(&format) == S_OK;
    *effect = canLink_ ? ReferenceDropEffect(*effect) : DROPEFFECT_NONE;
    return S_OK;
}

HRESULT ProjectDropTarget::DragOver(DWORD, POINTL, DWORD* effect)
{
    *effect = canLink_ ? ReferenceDropEffect(*effect) : DROPEFFECT_NONE;
    return S_OK;
}

HRESULT ProjectDropTarget::Drop(IDataObject* object, DWORD, POINTL, DWORD* effect)
{
    const DWORD acceptedEffect = canLink_ ? ReferenceDropEffect(*effect) : DROPEFFECT_NONE;
    *effect = DROPEFFECT_NONE;
    canLink_ = false;
    if (!object || acceptedEffect == DROPEFFECT_NONE) {
        return S_OK;
    }
    auto format = FileDropFormat();
    STGMEDIUM storage{};
    if (FAILED(object->GetData(&format, &storage))) {
        return S_OK;
    }
    struct ReleaseStorage {
        STGMEDIUM& storage;
        ~ReleaseStorage() { ReleaseStgMedium(&storage); }
    } release{storage};

    const auto drop = static_cast<HDROP>(storage.hGlobal);
    const UINT count = DragQueryFileW(drop, 0xffffffff, nullptr, 0);
    std::vector<std::wstring> paths;
    for (UINT i = 0; i < count; ++i) {
        const UINT length = DragQueryFileW(drop, i, nullptr, 0);
        std::wstring path(length + 1, L'\0');
        const UINT copied = DragQueryFileW(drop, i, path.data(), length + 1);
        if (copied) {
            path.resize(copied);
            paths.push_back(std::move(path));
        }
    }
    if (window_.AddReferences(paths)) {
        *effect = acceptedEffect;
    }
    return S_OK;
}

void ProjectsWindow::Show(HWND owner)
{
    if (window_) {
        if (IsIconic(window_)) {
            ShowWindow(window_, SW_RESTORE);
        }
        SetForegroundWindow(window_);
        return;
    }
    if (const auto error = ReadProjects(projects_); error != ERROR_SUCCESS) {
        ShowError(owner, L"Impossibile leggere l'elenco dei progetti.", static_cast<DWORD>(error));
        return;
    }
    settings_ = ReadProjectSettings();

    const auto instance = reinterpret_cast<HINSTANCE>(GetWindowLongPtrW(owner, GWLP_HINSTANCE));
    WNDCLASSEXW windowClass{};
    windowClass.cbSize = sizeof(windowClass);
    windowClass.hInstance = instance;
    windowClass.lpfnWndProc = Dispatch;
    windowClass.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    windowClass.lpszClassName = WindowClass;
    if (!RegisterClassExW(&windowClass) && GetLastError() != ERROR_CLASS_ALREADY_EXISTS) {
        ShowError(owner, L"Impossibile creare la finestra.", GetLastError());
        return;
    }

    dpi_ = ui::Dpi(owner);
    constexpr DWORD extendedStyle = WS_EX_CONTROLPARENT | WS_EX_DLGMODALFRAME;
    RECT bounds{0, 0, Px(595), Px(271)};
    AdjustWindowRectEx(&bounds, WindowStyle, FALSE, extendedStyle);
    RECT parent{};
    GetWindowRect(owner, &parent);
    const int width = bounds.right - bounds.left;
    const int height = bounds.bottom - bounds.top;
    const int x = (parent.left + parent.right - width) / 2;
    const int y = (parent.top + parent.bottom - height) / 2;
    const HWND created = CreateWindowExW(extendedStyle, WindowClass, WindowTitle, WindowStyle,
        x, y, width, height, owner, nullptr, instance, this);
    if (!created) {
        ShowError(owner, L"Impossibile creare la finestra.", GetLastError());
        return;
    }
    ShowWindow(created, SW_SHOW);
    SetFocus(list_);
}

LRESULT ProjectsWindow::Dispatch(HWND window, UINT message, WPARAM wparam, LPARAM lparam)
{
    auto* self = reinterpret_cast<ProjectsWindow*>(GetWindowLongPtrW(window, GWLP_USERDATA));
    if (message == WM_NCCREATE) {
        const auto* creation = reinterpret_cast<CREATESTRUCTW*>(lparam);
        self = static_cast<ProjectsWindow*>(creation->lpCreateParams);
        self->window_ = window;
        SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
    }
    if (!self) {
        return DefWindowProcW(window, message, wparam, lparam);
    }
    const auto result = self->OnMessage(message, wparam, lparam);
    if (message == WM_NCDESTROY) {
        self->window_ = nullptr;
        self->toolbar_ = nullptr;
        self->list_ = nullptr;
    }
    return result;
}

bool ProjectsWindow::CreateControls()
{
    const HINSTANCE instance = reinterpret_cast<HINSTANCE>(GetWindowLongPtrW(window_, GWLP_HINSTANCE));
    toolbar_ = CreateWindowExW(0, TOOLBARCLASSNAMEW, nullptr,
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | TBSTYLE_FLAT | TBSTYLE_LIST
        | TBSTYLE_TRANSPARENT | CCS_NOPARENTALIGN | CCS_NORESIZE | CCS_NODIVIDER,
        0, 0, 0, 0, window_, nullptr, instance, nullptr);
    list_ = CreateWindowExW(0, WC_LISTVIEWW, nullptr,
        WS_CHILD | WS_VISIBLE | WS_TABSTOP | LVS_REPORT | LVS_SHOWSELALWAYS
        | LVS_AUTOARRANGE | LVS_SHAREIMAGELISTS,
        0, 0, 0, 0, window_, nullptr, instance, nullptr);
    if (!toolbar_ || !list_) {
        return false;
    }

    SendMessageW(toolbar_, TB_BUTTONSTRUCTSIZE, sizeof(TBBUTTON), 0);
    SendMessageW(toolbar_, TB_SETEXTENDEDSTYLE, 0, TBSTYLE_EX_MIXEDBUTTONS | TBSTYLE_EX_DRAWDDARROWS);
    const auto button = [](UINT id, LPCWSTR label, BYTE style, BYTE state) {
        TBBUTTON entry{};
        entry.iBitmap = style == BTNS_SEP ? 9 : I_IMAGENONE;
        entry.idCommand = static_cast<int>(id);
        entry.fsStyle = style;
        entry.fsState = state;
        entry.iString = reinterpret_cast<INT_PTR>(label);
        return entry;
    };
    constexpr BYTE push = BTNS_SHOWTEXT;
    constexpr BYTE dropdown = push | BTNS_WHOLEDROPDOWN;
    const std::array buttons{
        button(Add, L"Aggiungi", dropdown, TBSTATE_ENABLED),
        button(Remove, L"Rimuovi dalla lista", push, 0),
        button(0, nullptr, BTNS_SEP, 0),
        button(Sort, L"Ordina", dropdown, TBSTATE_ENABLED),
        button(View, L"Visualizza", dropdown, TBSTATE_ENABLED)
    };
    if (!SendMessageW(toolbar_, TB_ADDBUTTONSW, buttons.size(),
        reinterpret_cast<LPARAM>(buttons.data()))) {
        return false;
    }

    ListView_SetExtendedListViewStyle(list_, LVS_EX_FULLROWSELECT | LVS_EX_DOUBLEBUFFER | LVS_EX_INFOTIP);
    smallImages_ = ShellImages(SHGFI_SMALLICON);
    ListView_SetImageList(list_, smallImages_, LVSIL_SMALL);
    ListView_SetImageList(list_, ShellImages(SHGFI_LARGEICON), LVSIL_NORMAL);
    for (int i = 0; i < static_cast<int>(ColumnLabels.size()); ++i) {
        LVCOLUMNW column{};
        column.mask = LVCF_TEXT | LVCF_FMT | LVCF_WIDTH;
        column.pszText = const_cast<LPWSTR>(ColumnLabels[i]);
        column.fmt = LVCFMT_LEFT;
        column.cx = Px(i == 0 ? 385 : 200);
        if (ListView_InsertColumn(list_, i, &column) < 0) {
            return false;
        }
    }
    if (!SetWindowSubclass(list_, ListSubclass, 1, reinterpret_cast<DWORD_PTR>(this))) {
        return false;
    }

    SetColors();
    SetDpi(ui::Dpi(window_));
    ListView_SetView(list_, ListViews[static_cast<size_t>(settings_.view)]);
    ui::AttachHeader(list_, theme_);
    Rebuild();
    ComPtr<IDropTarget> target;
    target.Attach(new ProjectDropTarget(*this));
    dropRegistered_ = SUCCEEDED(RegisterDragDrop(list_, target.Get()));
    if (!dropRegistered_) {
        ShowError(window_, L"Il trascinamento da Esplora file non è disponibile.");
    }
    return true;
}

LRESULT ProjectsWindow::OnMessage(UINT message, WPARAM wparam, LPARAM lparam)
{
    switch (message) {
    case WM_CREATE:
        return CreateControls() ? 0 : -1;
    case WM_SIZE:
        if (toolbar_ && list_ && wparam != SIZE_MINIMIZED) {
            Layout();
        }
        return 0;
    case WM_GETMINMAXINFO: {
        auto& limits = *reinterpret_cast<MINMAXINFO*>(lparam);
        RECT bounds{0, 0, std::max(Px(525), toolbarWidth_ + Px(26)), Px(160)};
        AdjustWindowRectEx(&bounds, WindowStyle, FALSE, WS_EX_CONTROLPARENT | WS_EX_DLGMODALFRAME);
        limits.ptMinTrackSize.x = bounds.right - bounds.left;
        limits.ptMinTrackSize.y = bounds.bottom - bounds.top;
        return 0;
    }
    case DpiChangedMessage: {
        SetDpi(LOWORD(wparam));
        const auto& bounds = *reinterpret_cast<RECT*>(lparam);
        SetWindowPos(window_, nullptr, bounds.left, bounds.top,
            bounds.right - bounds.left, bounds.bottom - bounds.top, SWP_NOZORDER | SWP_NOACTIVATE);
        Layout();
        return 0;
    }
    case WM_SETTINGCHANGE:
    case WM_SYSCOLORCHANGE:
        if (list_) {
            SetColors();
            SizeToolbar();
            RedrawWindow(window_, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
        }
        break;
    case WM_ERASEBKGND: {
        RECT bounds{};
        GetClientRect(window_, &bounds);
        ui::Fill(reinterpret_cast<HDC>(wparam), bounds, theme_.bar);
        return 1;
    }
    case WM_COMMAND:
        Command(LOWORD(wparam));
        return 0;
    case WM_MEASUREITEM:
        if (ui::MeasureMenu(theme_, dpi_, font_, *reinterpret_cast<MEASUREITEMSTRUCT*>(lparam), window_)) {
            return TRUE;
        }
        break;
    case WM_DRAWITEM:
        if (ui::DrawMenu(theme_, dpi_, font_, *reinterpret_cast<DRAWITEMSTRUCT*>(lparam))) {
            return TRUE;
        }
        break;
    case WM_NOTIFY:
        return OnNotify(*reinterpret_cast<NMHDR*>(lparam));
    case BeginDragMessage:
        StartDrag();
        return 0;
    case WM_MOUSEMOVE:
        if (dragging_) {
            TrackDrag(false);
        }
        return 0;
    case WM_TIMER:
        if (wparam == ScrollTimer && dragging_) {
            TrackDrag(true);
        }
        return 0;
    case WM_LBUTTONUP:
        StopDrag(true);
        return 0;
    case WM_CAPTURECHANGED:
    case WM_CANCELMODE:
        StopDrag(false);
        break;
    case WM_DESTROY:
        StopDrag(false);
        if (dropRegistered_) {
            RevokeDragDrop(list_);
            dropRegistered_ = false;
        }
        if (font_) {
            SendMessageW(toolbar_, WM_SETFONT, 0, 0);
            SendMessageW(list_, WM_SETFONT, 0, 0);
            SendMessageW(ListView_GetHeader(list_), WM_SETFONT, 0, 0);
            DeleteObject(font_);
            font_ = nullptr;
        }
        return 0;
    }
    return DefWindowProcW(window_, message, wparam, lparam);
}

void ProjectsWindow::SetDpi(UINT dpi)
{
    dpi_ = dpi;
    LOGFONTW description{};
    description.lfHeight = -Px(15);
    description.lfWeight = FW_NORMAL;
    wcscpy_s(description.lfFaceName, L"Segoe UI");
    const HFONT font = CreateFontIndirectW(&description);
    if (font) {
        SendMessageW(toolbar_, WM_SETFONT, reinterpret_cast<WPARAM>(font), FALSE);
        SendMessageW(list_, WM_SETFONT, reinterpret_cast<WPARAM>(font), FALSE);
        SendMessageW(ListView_GetHeader(list_), WM_SETFONT, reinterpret_cast<WPARAM>(font), FALSE);
        if (font_) {
            DeleteObject(font_);
        }
        font_ = font;
    }
    SizeToolbar();
}

void ProjectsWindow::SetColors()
{
    theme_ = ui::ReadTheme();
    ui::ApplyFrame(window_, theme_);
    ui::ApplyList(list_, theme_);
}

void ProjectsWindow::Layout()
{
    RECT bounds{};
    GetClientRect(window_, &bounds);
    const int barHeight = Px(33);
    MoveWindow(toolbar_, Px(10), Px(5), std::max(0L, bounds.right - Px(20)), barHeight, TRUE);
    const int listTop = Px(44);
    MoveWindow(list_, 0, listTop, bounds.right, std::max(0L, bounds.bottom - listTop), TRUE);
    RECT listBounds{};
    GetClientRect(list_, &listBounds);
    if (settings_.view == ViewMode::Details && listBounds.right > Px(150)) {
        const int nameWidth = MulDiv(listBounds.right - 1, 65, 100);
        ListView_SetColumnWidth(list_, 0, nameWidth);
        ListView_SetColumnWidth(list_, 1, listBounds.right - nameWidth - 1);
        InvalidateRect(ListView_GetHeader(list_), nullptr, FALSE);
    }
}

void ProjectsWindow::SizeToolbar()
{
    if (!toolbar_) {
        return;
    }
    const HDC dc = GetDC(toolbar_);
    if (!dc) {
        return;
    }
    const auto previous = font_ ? SelectObject(dc, font_) : nullptr;
    SendMessageW(toolbar_, TB_SETBUTTONSIZE, 0, MAKELPARAM(Px(42), Px(32)));
    toolbarWidth_ = Px(9);
    struct Action {
        UINT command;
        LPCWSTR label;
        bool dropdown;
    };
    const std::array actions{
        Action{Add, L"Aggiungi", true},
        Action{Remove, L"Rimuovi dalla lista", false},
        Action{Sort, L"Ordina", true},
        Action{View, L"Visualizza", true}
    };
    for (const auto& action : actions) {
        SIZE text{};
        GetTextExtentPoint32W(dc, action.label, lstrlenW(action.label), &text);
        TBBUTTONINFOW info{};
        info.cbSize = sizeof(info);
        info.dwMask = TBIF_SIZE;
        info.cx = static_cast<WORD>(text.cx + Px(action.dropdown ? 63 : 45));
        SendMessageW(toolbar_, TB_SETBUTTONINFOW, action.command, reinterpret_cast<LPARAM>(&info));
        toolbarWidth_ += info.cx;
    }
    if (previous) {
        SelectObject(dc, previous);
    }
    ReleaseDC(toolbar_, dc);
    SendMessageW(toolbar_, TB_AUTOSIZE, 0, 0);
}

void ProjectsWindow::Rebuild(const std::vector<std::wstring>& keepSelection)
{
    StopDrag(false);
    updating_ = true;
    rows_.clear();
    rows_.reserve(projects_.size());
    for (size_t i = 0; i < projects_.size(); ++i) {
        rows_.push_back(MakeRow(i, projects_[i]));
    }
    if (settings_.order != SortOrder::Manual) {
        const auto compare = [](const std::wstring& left, const std::wstring& right) {
            return CompareStringEx(LOCALE_NAME_USER_DEFAULT, SORT_DIGITSASNUMBERS | NORM_IGNORECASE,
                left.c_str(), -1, right.c_str(), -1, nullptr, nullptr, 0);
        };
        std::stable_sort(rows_.begin(), rows_.end(), [&](const Row& left, const Row& right) {
            if (settings_.order == SortOrder::Type) {
                const int byType = compare(left.type, right.type);
                if (byType != CSTR_EQUAL && byType != 0) {
                    return byType == CSTR_LESS_THAN;
                }
            }
            return compare(left.name, right.name) == CSTR_LESS_THAN;
        });
    }

    const std::set<std::wstring, PathLess> selected(keepSelection.begin(), keepSelection.end());
    SendMessageW(list_, WM_SETREDRAW, FALSE, 0);
    ListView_DeleteAllItems(list_);
    int firstSelected = -1;
    for (int i = 0; i < static_cast<int>(rows_.size()); ++i) {
        Row& row = rows_[i];
        LVITEMW item{};
        item.mask = LVIF_TEXT | LVIF_IMAGE;
        item.iItem = i;
        item.pszText = row.name.data();
        item.iImage = row.image;
        if (ListView_InsertItem(list_, &item) < 0) {
            break;
        }
        ListView_SetItemText(list_, i, 1, row.type.data());
        if (selected.contains(projects_[row.project].path)) {
            ListView_SetItemState(list_, i, LVIS_SELECTED, LVIS_SELECTED);
            if (firstSelected < 0) {
                firstSelected = i;
            }
        }
    }
    if (firstSelected >= 0) {
        ListView_SetItemState(list_, firstSelected, LVIS_FOCUSED, LVIS_FOCUSED);
        ListView_EnsureVisible(list_, firstSelected, FALSE);
    }
    SendMessageW(list_, WM_SETREDRAW, TRUE, 0);
    Layout();
    RedrawWindow(list_, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
    updating_ = false;
    UpdateToolbar();
}

std::vector<size_t> ProjectsWindow::SelectedProjects() const
{
    std::vector<size_t> selected;
    int row = -1;
    while ((row = ListView_GetNextItem(list_, row, LVNI_SELECTED)) >= 0) {
        selected.push_back(rows_[row].project);
    }
    return selected;
}

std::vector<std::wstring> ProjectsWindow::SelectedPaths() const
{
    std::vector<std::wstring> paths;
    for (const size_t index : SelectedProjects()) {
        paths.push_back(projects_[index].path);
    }
    return paths;
}

void ProjectsWindow::UpdateToolbar() const
{
    SendMessageW(toolbar_, TB_ENABLEBUTTON, Remove, MAKELPARAM(ListView_GetSelectedCount(list_) != 0, 0));
}

bool ProjectsWindow::Save(std::vector<ProjectReference> projects, const std::vector<std::wstring>& selection)
{
    if (const auto error = SaveProjects(projects); error != ERROR_SUCCESS) {
        ShowError(window_, L"Impossibile salvare l'elenco dei progetti.", static_cast<DWORD>(error));
        return false;
    }
    projects_.swap(projects);
    Rebuild(selection);
    if (const HWND owner = GetWindow(window_, GW_OWNER)) {
        PostMessageW(owner, ProjectListChanged, 0, 0);
    }
    return true;
}

void ProjectsWindow::ChangeSettings(ProjectSettings settings)
{
    if (const auto error = SaveProjectSettings(settings); error != ERROR_SUCCESS) {
        ShowError(window_, L"Impossibile salvare le opzioni.", static_cast<DWORD>(error));
        return;
    }
    const auto selected = SelectedPaths();
    settings_ = settings;
    ListView_SetView(list_, ListViews[static_cast<size_t>(settings_.view)]);
    ui::AttachHeader(list_, theme_);
    Rebuild(selected);
}

bool ProjectsWindow::AddReferences(std::span<const std::wstring> paths, bool fromFolderPicker)
{
    auto updated = projects_;
    std::set<std::wstring, PathLess> existing;
    for (const auto& project : projects_) {
        existing.insert(project.path);
    }
    std::vector<std::wstring> added;
    for (const auto& raw : paths) {
        auto path = AbsolutePath(raw);
        if (path.empty() || !existing.insert(path).second) {
            continue;
        }
        const DWORD attributes = GetFileAttributesW(path.c_str());
        const bool isFolder = fromFolderPicker || (attributes != INVALID_FILE_ATTRIBUTES
            && (attributes & FILE_ATTRIBUTE_DIRECTORY));
        added.push_back(path);
        updated.push_back({std::move(path), isFolder});
    }
    if (added.empty()) {
        return false;
    }
    const bool saved = Save(std::move(updated), added);
    if (saved) {
        SetFocus(list_);
    }
    return saved;
}

void ProjectsWindow::ChooseReferences(bool folders)
{
    ComPtr<IFileOpenDialog> picker;
    HRESULT result = CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(picker.GetAddressOf()));
    if (SUCCEEDED(result)) {
        FILEOPENDIALOGOPTIONS options{};
        result = picker->GetOptions(&options);
        if (SUCCEEDED(result)) {
            options |= FOS_ALLOWMULTISELECT | FOS_FORCEFILESYSTEM | FOS_NOCHANGEDIR | FOS_NODEREFERENCELINKS;
            options |= folders ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST;
            result = picker->SetOptions(options);
        }
    }
    if (SUCCEEDED(result)) {
        picker->SetTitle(folders ? L"Aggiungi cartelle" : L"Aggiungi file o collegamenti");
        picker->SetOkButtonLabel(L"Aggiungi");
        result = picker->Show(window_);
    }
    if (result == HRESULT_FROM_WIN32(ERROR_CANCELLED)) {
        return;
    }
    ComPtr<IShellItemArray> items;
    if (SUCCEEDED(result)) {
        result = picker->GetResults(items.GetAddressOf());
    }
    DWORD count = 0;
    if (SUCCEEDED(result)) {
        result = items->GetCount(&count);
    }
    std::vector<std::wstring> paths;
    for (DWORD i = 0; SUCCEEDED(result) && i < count; ++i) {
        ComPtr<IShellItem> item;
        result = items->GetItemAt(i, item.GetAddressOf());
        if (SUCCEEDED(result)) {
            PWSTR path = nullptr;
            result = item->GetDisplayName(SIGDN_FILESYSPATH, &path);
            if (SUCCEEDED(result)) {
                paths.emplace_back(path);
            }
            CoTaskMemFree(path);
        }
    }
    if (FAILED(result)) {
        ShowError(window_, L"Impossibile leggere gli elementi selezionati.", static_cast<DWORD>(result));
        return;
    }
    AddReferences(paths, folders);
}

void ProjectsWindow::RemoveSelected()
{
    const auto selected = SelectedProjects();
    if (selected.empty()) {
        return;
    }
    const int firstSelectedRow = ListView_GetNextItem(list_, -1, LVNI_SELECTED);
    std::vector<bool> remove(projects_.size());
    for (const size_t index : selected) {
        remove[index] = true;
    }
    std::vector<ProjectReference> updated;
    for (size_t i = 0; i < projects_.size(); ++i) {
        if (!remove[i]) {
            updated.push_back(projects_[i]);
        }
    }
    if (!Save(std::move(updated), {})) {
        return;
    }
    const int count = ListView_GetItemCount(list_);
    const int row = std::min(firstSelectedRow, count - 1);
    if (row >= 0) {
        ListView_SetItemState(list_, row, LVIS_FOCUSED, LVIS_FOCUSED);
        ListView_EnsureVisible(list_, row, FALSE);
    }
    SetFocus(list_);
}

void ProjectsWindow::OpenRow(int row)
{
    if (row < 0 || row >= static_cast<int>(rows_.size())) {
        return;
    }
    SHELLEXECUTEINFOW execute{};
    execute.cbSize = sizeof(execute);
    execute.fMask = SEE_MASK_FLAG_NO_UI;
    execute.hwnd = window_;
    execute.lpFile = projects_[rows_[row].project].path.c_str();
    execute.nShow = SW_SHOWNORMAL;
    if (!ShellExecuteExW(&execute)) {
        ShowError(window_, L"Impossibile aprire l'elemento.", GetLastError());
    }
}

void ProjectsWindow::Command(UINT command)
{
    if (command >= SortManual && command <= SortType) {
        ChangeSettings({static_cast<SortOrder>(command - SortManual), settings_.view});
    } else if (command >= ViewDetails && command <= ViewList) {
        ChangeSettings({settings_.order, static_cast<ViewMode>(command - ViewDetails)});
    } else if (command == Remove) {
        RemoveSelected();
    } else if (command == AddFiles || command == AddFolders) {
        ChooseReferences(command == AddFolders);
    }
}

void ProjectsWindow::ShowMenu(UINT command, NMTOOLBARW& info)
{
    using ui::MenuEntry;
    const std::array add{MenuEntry{AddFiles, L"File e collegamenti…"}, MenuEntry{AddFolders, L"Cartelle…"}};
    const std::array sort{
        MenuEntry{SortManual, L"Manuale", settings_.order == SortOrder::Manual},
        MenuEntry{SortName, L"Nome", settings_.order == SortOrder::Name},
        MenuEntry{SortType, L"Tipo", settings_.order == SortOrder::Type}
    };
    const std::array view{
        MenuEntry{ViewDetails, L"Dettagli", settings_.view == ViewMode::Details},
        MenuEntry{ViewLarge, L"Icone grandi", settings_.view == ViewMode::LargeIcons},
        MenuEntry{ViewSmall, L"Icone piccole", settings_.view == ViewMode::SmallIcons},
        MenuEntry{ViewList, L"Elenco", settings_.view == ViewMode::List}
    };
    RECT bounds{};
    if (!SendMessageW(toolbar_, TB_GETRECT, info.iItem, reinterpret_cast<LPARAM>(&bounds))) {
        bounds = info.rcButton;
    }
    MapWindowPoints(toolbar_, nullptr, reinterpret_cast<POINT*>(&bounds), 2);
    std::span<const MenuEntry> entries;
    switch (command) {
    case Add: entries = add; break;
    case Sort: entries = sort; break;
    case View: entries = view; break;
    }
    if (const UINT selected = ui::Popup(window_, bounds, entries, theme_)) {
        PostMessageW(window_, WM_COMMAND, selected, 0);
    }
}

LRESULT ProjectsWindow::OnNotify(NMHDR& header)
{
    if (header.hwndFrom == toolbar_) {
        if (header.code == NM_CUSTOMDRAW) {
            return DrawToolbar(reinterpret_cast<NMTBCUSTOMDRAW&>(header));
        }
        if (header.code == TBN_DROPDOWN) {
            auto& notification = reinterpret_cast<NMTOOLBARW&>(header);
            ShowMenu(notification.iItem, notification);
            return TBDDRET_DEFAULT;
        }
        return 0;
    }
    if (header.hwndFrom != list_) {
        return 0;
    }
    switch (header.code) {
    case LVN_ITEMCHANGED:
        if (!updating_) {
            UpdateToolbar();
        }
        return 0;
    case NM_DBLCLK:
        OpenRow(reinterpret_cast<NMITEMACTIVATE&>(header).iItem);
        return 0;
    case LVN_BEGINDRAG:
        if (settings_.order == SortOrder::Manual) {
            PostMessageW(window_, BeginDragMessage, 0, 0);
        }
        return 0;
    case LVN_COLUMNCLICK:
        PostMessageW(window_, WM_COMMAND,
            reinterpret_cast<NMLISTVIEW&>(header).iSubItem == 0 ? SortName : SortType, 0);
        return 0;
    case LVN_GETINFOTIPW: {
        auto& tip = reinterpret_cast<NMLVGETINFOTIPW&>(header);
        if (tip.iItem >= 0 && tip.iItem < static_cast<int>(rows_.size()) && tip.cchTextMax > 0) {
            wcsncpy_s(tip.pszText, tip.cchTextMax, projects_[rows_[tip.iItem].project].path.c_str(), _TRUNCATE);
        }
        return 0;
    }
    case NM_CUSTOMDRAW:
        return DrawList(reinterpret_cast<NMLVCUSTOMDRAW&>(header));
    }
    return 0;
}

LRESULT ProjectsWindow::DrawToolbar(NMTBCUSTOMDRAW& draw)
{
    const auto& item = draw.nmcd;
    if (item.dwDrawStage == CDDS_PREPAINT) {
        RECT bounds{};
        GetClientRect(toolbar_, &bounds);
        ui::Fill(item.hdc, bounds, theme_.bar);
        return CDRF_NOTIFYITEMDRAW;
    }
    if (item.dwDrawStage != CDDS_ITEMPREPAINT) {
        return CDRF_DODEFAULT;
    }
    const auto command = static_cast<UINT>(item.dwItemSpec);
    if (command < Add || command > View) {
        return CDRF_DODEFAULT;
    }
    constexpr std::array<const wchar_t*, 4> labels{L"Aggiungi", L"Rimuovi dalla lista", L"Ordina", L"Visualizza"};
    constexpr std::array glyphs{ui::Glyph::Add, ui::Glyph::Remove, ui::Glyph::Sort, ui::Glyph::View};
    const unsigned index = command - Add;
    RECT bounds = item.rc;
    InflateRect(&bounds, -Px(2), -Px(2));
    const bool hot = (item.uItemState & (CDIS_HOT | CDIS_SELECTED)) != 0;
    if (hot) {
        ui::Rounded(item.hdc, bounds, Px(5), theme_.highContrast ? theme_.accent : theme_.hover);
    }
    const bool disabled = (item.uItemState & CDIS_DISABLED) != 0;
    const COLORREF color = disabled ? theme_.muted : hot && theme_.highContrast
        ? GetSysColor(COLOR_HIGHLIGHTTEXT) : theme_.text;
    const int size = Px(16);
    const int center = (bounds.top + bounds.bottom - size) / 2;
    ui::Icon(item.hdc, bounds.left + Px(9), center, size, glyphs[index], color);
    const bool dropdown = command != Remove;
    if (dropdown) {
        ui::Icon(item.hdc, bounds.right - Px(21), center + Px(2), Px(12), ui::Glyph::Down, color);
    }
    RECT label{bounds.left + Px(33), bounds.top, bounds.right - Px(dropdown ? 25 : 4), bounds.bottom};
    const auto previous = font_ ? SelectObject(item.hdc, font_) : nullptr;
    ui::Label(item.hdc, label, labels[index], color);
    if (previous) {
        SelectObject(item.hdc, previous);
    }
    if (item.uItemState & CDIS_FOCUS) {
        DrawFocusRect(item.hdc, &bounds);
    }
    return CDRF_SKIPDEFAULT;
}

LRESULT ProjectsWindow::DrawList(NMLVCUSTOMDRAW& draw)
{
    if (theme_.highContrast || settings_.view != ViewMode::Details) {
        return CDRF_DODEFAULT;
    }
    if (draw.nmcd.dwDrawStage == CDDS_PREPAINT) {
        return CDRF_NOTIFYITEMDRAW;
    }
    if (draw.nmcd.dwDrawStage != CDDS_ITEMPREPAINT) {
        return CDRF_DODEFAULT;
    }
    const int index = static_cast<int>(draw.nmcd.dwItemSpec);
    if (index < 0 || index >= static_cast<int>(rows_.size())) {
        return CDRF_DODEFAULT;
    }
    RECT rowBounds{};
    if (!ListView_GetItemRect(list_, index, &rowBounds, LVIR_BOUNDS)) {
        return CDRF_DODEFAULT;
    }
    const UINT state = ListView_GetItemState(list_, index, LVIS_SELECTED | LVIS_FOCUSED);
    const bool selected = (state & LVIS_SELECTED) != 0;
    const HDC dc = draw.nmcd.hdc;
    ui::Fill(dc, rowBounds, selected ? theme_.selected : theme_.surface);
    if (selected || (state & LVIS_FOCUSED && GetFocus() == list_)) {
        SetDCBrushColor(dc, selected ? theme_.accent : theme_.muted);
        FrameRect(dc, &rowBounds, static_cast<HBRUSH>(GetStockObject(DC_BRUSH)));
    }

    const Row& row = rows_[index];
    RECT first{};
    Header_GetItemRect(ListView_GetHeader(list_), 0, &first);
    RECT second{};
    Header_GetItemRect(ListView_GetHeader(list_), 1, &second);
    MapWindowPoints(ListView_GetHeader(list_), list_, reinterpret_cast<POINT*>(&first), 2);
    MapWindowPoints(ListView_GetHeader(list_), list_, reinterpret_cast<POINT*>(&second), 2);

    const int pad = Px(10);
    int iconWidth = 0;
    int iconHeight = 0;
    if (row.image >= 0 && ImageList_GetIconSize(smallImages_, &iconWidth, &iconHeight)
        && first.right - first.left > pad + iconWidth) {
        ImageList_Draw(smallImages_, row.image, dc, first.left + pad,
            rowBounds.top + (rowBounds.bottom - rowBounds.top - iconHeight) / 2, ILD_TRANSPARENT);
    }
    RECT name{first.left + pad + iconWidth + Px(8), rowBounds.top, first.right - Px(4), rowBounds.bottom};
    RECT type{second.left + pad, rowBounds.top, second.right - Px(4), rowBounds.bottom};
    ui::Label(dc, name, row.name, theme_.text);
    ui::Label(dc, type, row.type, theme_.text);
    return CDRF_SKIPDEFAULT;
}

void ProjectsWindow::DrawEmptyList() const
{
    RECT bounds{};
    GetClientRect(list_, &bounds);
    bounds.top += Px(26);
    const HDC dc = GetDC(list_);
    if (!dc) {
        return;
    }
    const auto previous = font_ ? SelectObject(dc, font_) : nullptr;
    ui::Label(dc, bounds, L"Trascina qui file, cartelle o collegamenti.", theme_.muted, DT_CENTER);
    if (previous) {
        SelectObject(dc, previous);
    }
    ReleaseDC(list_, dc);
}

LRESULT ProjectsWindow::ListSubclass(HWND list, UINT message, WPARAM wparam, LPARAM lparam,
    UINT_PTR, DWORD_PTR context)
{
    auto& self = *reinterpret_cast<ProjectsWindow*>(context);
    if (message == WM_NCDESTROY) {
        RemoveWindowSubclass(list, ListSubclass, 1);
    }
    if (message == WM_KEYDOWN) {
        if (wparam == VK_DELETE) {
            self.RemoveSelected();
            return 0;
        }
        if (wparam == VK_RETURN) {
            self.OpenRow(self.FocusedRow());
            return 0;
        }
        if (wparam == VK_ESCAPE && self.dragging_) {
            self.StopDrag(false);
            return 0;
        }
        if (wparam == 'A' && GetKeyState(VK_CONTROL) < 0) {
            ListView_SetItemState(list, -1, LVIS_SELECTED, LVIS_SELECTED);
            return 0;
        }
    }
    const LRESULT result = DefSubclassProc(list, message, wparam, lparam);
    if (message == WM_PAINT) {
        if (self.rows_.empty()) {
            self.DrawEmptyList();
        }
        if (self.dragging_) {
            self.DrawInsertMark();
        }
    }
    return result;
}

void ProjectsWindow::StartDrag()
{
    if (dragging_ || settings_.order != SortOrder::Manual || GetKeyState(VK_LBUTTON) >= 0
        || ListView_GetSelectedCount(list_) == 0) {
        return;
    }
    dragging_ = true;
    SetCapture(window_);
    SetTimer(window_, ScrollTimer, 70, nullptr);
    TrackDrag(false);
}

std::optional<ProjectsWindow::DropSlot> ProjectsWindow::FindDropSlot(POINT position) const
{
    RECT viewport{};
    GetClientRect(list_, &viewport);
    const int count = ListView_GetItemCount(list_);
    if (!count || !PtInRect(&viewport, position)) {
        return {};
    }

    LVHITTESTINFO hit{};
    hit.pt = position;
    const bool details = settings_.view == ViewMode::Details;
    int row = details ? ListView_SubItemHitTest(list_, &hit) : ListView_HitTest(list_, &hit);
    RECT bounds{};
    if (row < 0 && details) {
        RECT header{};
        GetWindowRect(ListView_GetHeader(list_), &header);
        MapWindowPoints(nullptr, list_, reinterpret_cast<POINT*>(&header), 2);
        if (position.y < header.bottom) {
            return {};
        }
        for (int i = ListView_GetTopIndex(list_); i < count; ++i) {
            if (!ListView_GetItemRect(list_, i, &bounds, LVIR_BOUNDS) || bounds.top > position.y) {
                break;
            }
            if (position.y < bounds.bottom) {
                row = i;
                break;
            }
        }
    }
    if (row < 0) {
        return DropSlot{count - 1, true};
    }
    ListView_GetItemRect(list_, row, &bounds, LVIR_BOUNDS);
    const bool horizontal = settings_.view == ViewMode::LargeIcons || settings_.view == ViewMode::SmallIcons;
    const bool after = horizontal ? position.x >= (bounds.left + bounds.right) / 2
                                  : position.y >= (bounds.top + bounds.bottom) / 2;
    return DropSlot{row, after};
}

void ProjectsWindow::TrackDrag(bool autoScroll)
{
    POINT position{};
    GetCursorPos(&position);
    ScreenToClient(list_, &position);
    RECT viewport{};
    GetClientRect(list_, &viewport);
    bool scrolled = false;
    if (autoScroll && PtInRect(&viewport, position)) {
        const int delta = Px(24);
        if (settings_.view == ViewMode::List) {
            if (position.x < delta || position.x >= viewport.right - delta) {
                scrolled = ListView_Scroll(list_, position.x < delta ? -delta : delta, 0) != FALSE;
            }
        } else {
            RECT header{};
            if (settings_.view == ViewMode::Details) {
                GetWindowRect(ListView_GetHeader(list_), &header);
                MapWindowPoints(nullptr, list_, reinterpret_cast<POINT*>(&header), 2);
            }
            if (position.y <= header.bottom + delta || position.y >= viewport.bottom - delta) {
                const int scroll = position.y <= header.bottom + delta ? -delta : delta;
                scrolled = ListView_Scroll(list_, 0, scroll) != FALSE;
            }
        }
    }
    const auto previous = dropSlot_;
    dropSlot_ = FindDropSlot(position);
    SetCursor(LoadCursorW(nullptr, dropSlot_ ? IDC_ARROW : IDC_NO));
    if (scrolled || previous != dropSlot_) {
        InvalidateRect(list_, nullptr, FALSE);
    }
}

void ProjectsWindow::DrawInsertMark() const
{
    if (!dropSlot_) {
        return;
    }
    RECT item{};
    if (!ListView_GetItemRect(list_, dropSlot_->row, &item, LVIR_BOUNDS)) {
        return;
    }
    const int thickness = Px(2);
    if (settings_.view == ViewMode::LargeIcons || settings_.view == ViewMode::SmallIcons) {
        const LONG x = dropSlot_->after ? item.right - thickness : item.left;
        item.left = x;
        item.right = x + thickness;
    } else {
        const LONG y = dropSlot_->after ? item.bottom - thickness : item.top;
        item.top = y;
        item.bottom = y + thickness;
    }
    if (HDC dc = GetDC(list_)) {
        ui::Fill(dc, item, theme_.accent);
        ReleaseDC(list_, dc);
    }
}

void ProjectsWindow::StopDrag(bool drop)
{
    if (!dragging_) {
        return;
    }
    if (drop) {
        TrackDrag(false);
    }
    const auto slot = dropSlot_;
    dragging_ = false;
    dropSlot_.reset();
    KillTimer(window_, ScrollTimer);
    if (GetCapture() == window_) {
        ReleaseCapture();
    }
    InvalidateRect(list_, nullptr, FALSE);
    if (!drop || !slot) {
        return;
    }
    const auto selectedPaths = SelectedPaths();
    std::vector<bool> selected(projects_.size());
    for (const size_t index : SelectedProjects()) {
        selected[index] = true;
    }

    std::vector<ProjectReference> moving;
    std::vector<ProjectReference> remaining;
    size_t destination = 0;
    for (size_t i = 0; i < projects_.size(); ++i) {
        if (selected[i]) {
            moving.push_back(projects_[i]);
        } else {
            if (i < static_cast<size_t>(slot->Index())) {
                ++destination;
            }
            remaining.push_back(projects_[i]);
        }
    }
    remaining.insert(remaining.begin() + destination, moving.begin(), moving.end());
    Save(std::move(remaining), selectedPaths);
}
}

void ShowProjectManager(HWND owner)
{
    static ProjectsWindow manager;
    manager.Show(owner);
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int show)
{
    HANDLE mutex = CreateProjectInstanceMutex();
    const DWORD error = GetLastError();
    if (!mutex) {
        ShowError(nullptr, L"Impossibile avviare ExplorerExtended.", error);
        return 1;
    }
    struct CloseMutex {
        HANDLE mutex;
        ~CloseMutex() { CloseHandle(mutex); }
    } close{mutex};

    if (error == ERROR_ALREADY_EXISTS) {
        if (HWND window = FindWindowW(HomeWindowClass, nullptr)) {
            if (IsIconic(window)) {
                ShowWindow(window, SW_RESTORE);
            }
            SetForegroundWindow(window);
        } else if (const HWND previous = FindWindowW(WindowClass, nullptr)) {
            MessageBoxW(previous, L"Chiudi la versione precedente per aprire la Home.",
                L"ExplorerExtended", MB_OK | MB_ICONINFORMATION);
        }
        return 0;
    }

    if (FAILED(OleInitialize(nullptr))) {
        ShowError(nullptr, L"Impossibile inizializzare i componenti di Windows.");
        return 1;
    }
    const INITCOMMONCONTROLSEX controls{sizeof(INITCOMMONCONTROLSEX), ICC_LISTVIEW_CLASSES | ICC_BAR_CLASSES};
    if (!InitCommonControlsEx(&controls)) {
        OleUninitialize();
        ShowError(nullptr, L"Impossibile inizializzare i componenti di Windows.");
        return 1;
    }

    const int result = RunHome(instance, show);
    OleUninitialize();
    return result;
}
