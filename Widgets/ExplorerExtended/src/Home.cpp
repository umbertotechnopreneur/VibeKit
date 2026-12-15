#include "Home.h"
#include "HomeSources.h"
#include "WindowUi.h"

#include <commctrl.h>
#include <shellapi.h>
#include <shobjidl.h>
#include <wrl/client.h>

#include <algorithm>
#include <array>
#include <set>
#include <utility>
#include <vector>

namespace {
using Microsoft::WRL::ComPtr;

constexpr DWORD HomeStyle = WS_OVERLAPPEDWINDOW | WS_CLIPCHILDREN;
constexpr UINT DpiChanged = 0x02e0;
constexpr wchar_t HomeKey[] = L"Software\\VibeWare\\ExplorerExtended\\Home";

enum class Page : UINT { Projects, Favorites, Recent, Shared };
enum class HomeSort : UINT { Source, Name, Description };

enum CommandId : UINT {
    ProjectsTab = 200, FavoritesTab, RecentTab, SharedTab,
    Manage, Add, Remove, Sort, View, Search,
    AddFiles, AddFolders,
    SortSource, SortName, SortDescription,
    Details, LargeIcons, SmallIcons, List
};

constexpr std::array<const wchar_t*, 4> PageNames{L"Progetti", L"Preferiti", L"Più recenti", L"Condiviso"};
constexpr std::array<const wchar_t*, 4> PageKeys{L"Projects", L"Favorites", L"Recent", L"Shared"};
constexpr std::array<UINT, 4> ListViews{LV_VIEW_DETAILS, LV_VIEW_ICON, LV_VIEW_SMALLICON, LV_VIEW_LIST};

struct PageOptions {
    HomeSort order{};
    ViewMode view{};
};

int CompareText(const wchar_t* a, const wchar_t* b)
{
    return CompareStringEx(LOCALE_NAME_USER_DEFAULT, NORM_IGNORECASE | SORT_DIGITSASNUMBERS,
        a, -1, b, -1, nullptr, nullptr, 0);
}

struct ReferenceLess {
    bool operator()(const std::wstring& left, const std::wstring& right) const
    {
        return CompareStringOrdinal(left.c_str(), -1, right.c_str(), -1, TRUE) == CSTR_LESS_THAN;
    }
};

void ShowError(HWND window, LPCWSTR message)
{
    MessageBoxW(window, message, L"ExplorerExtended", MB_OK | MB_ICONERROR);
}

HIMAGELIST SystemImages(UINT size)
{
    SHFILEINFOW info{};
    return reinterpret_cast<HIMAGELIST>(SHGetFileInfoW(L"folder", FILE_ATTRIBUTE_DIRECTORY,
        &info, sizeof(info), SHGFI_USEFILEATTRIBUTES | SHGFI_SYSICONINDEX | size));
}

class HomeWindow {
public:
    int Run(HINSTANCE instance, int show);

private:
    static LRESULT CALLBACK Proc(HWND window, UINT message, WPARAM wparam, LPARAM lparam);
    static LRESULT CALLBACK ListKeys(HWND list, UINT message, WPARAM wparam, LPARAM lparam, UINT_PTR, DWORD_PTR context);
    static LRESULT CALLBACK ButtonHover(HWND button, UINT message, WPARAM wparam, LPARAM lparam, UINT_PTR, DWORD_PTR context);

    LRESULT Dispatch(UINT message, WPARAM wparam, LPARAM lparam);
    bool CreateControls();
    void UpdateDpi(UINT dpi);
    void UpdateTheme();
    void Layout();
    void ConfigureTile(HWND tile, int width, size_t itemCount, int& y, int maxRows);
    void LoadPage(Page page);
    void RebuildList();
    void PopulateTiles(HWND tile, const std::vector<HomeItem>& items);
    void RefreshSources();
    void RunCommand(UINT command);
    void ShowOptions(UINT command);
    void UpdateActions();
    void ChangeOptions(PageOptions next);
    void AddFavorites(bool folders);
    void RemoveSelected();
    LRESULT OnNotify(NMHDR& note);
    void DrawButton(const DRAWITEMSTRUCT& item);
    void Open(const HomeItem& item);
    void OpenSelection(HWND list, int row);

    int Px(int units) const { return MulDiv(units, dpi_, 96); }
    size_t PageIndex() const { return static_cast<size_t>(page_); }
    PageOptions Options() const { return options_[PageIndex()]; }
    int Focused(HWND list) const { return ListView_GetNextItem(list, -1, LVNI_FOCUSED | LVNI_SELECTED); }

    HWND window_{};
    HWND drivesLabel_{};
    HWND quickLabel_{};
    HWND drives_{};
    HWND quick_{};
    std::array<HWND, 4> pages_{};
    std::array<HWND, 5> actions_{};
    HWND search_{};
    HWND list_{};
    HWND empty_{};
    HWND hovered_{};
    HFONT font_{};
    HFONT heading_{};
    HBRUSH editBackground_{};
    UINT dpi_ = 96;
    Page page_ = Page::Projects;
    bool rebinding_ = false;
    ui::Theme theme_{};
    std::array<PageOptions, 4> options_{};
    std::array<std::wstring, 4> filters_{};
    std::array<std::vector<HomeItem>, 4> pagesData_;
    std::vector<HomeItem> units_;
    std::vector<HomeItem> shortcuts_;
    std::vector<size_t> shown_;
};

constexpr UINT ActionIndex(UINT command) { return command - Manage; }

int HomeWindow::Run(HINSTANCE instance, int show)
{
    WNDCLASSEXW type{};
    type.cbSize = sizeof(type);
    type.lpfnWndProc = Proc;
    type.hInstance = instance;
    type.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    type.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
    type.lpszClassName = HomeWindowClass;
    if (!RegisterClassExW(&type)) {
        ShowError(nullptr, L"Impossibile registrare la finestra Home.");
        return 1;
    }
    dpi_ = ui::Dpi(nullptr);
    RECT workArea{};
    SystemParametersInfoW(SPI_GETWORKAREA, 0, &workArea, 0);
    const int width = std::min<LONG>(Px(1110), workArea.right - workArea.left - Px(40));
    const int height = std::min<LONG>(Px(690), workArea.bottom - workArea.top - Px(40));
    const HWND created = CreateWindowExW(WS_EX_CONTROLPARENT, HomeWindowClass, L"ExplorerExtended",
        HomeStyle, workArea.left + (workArea.right - workArea.left - width) / 2,
        workArea.top + (workArea.bottom - workArea.top - height) / 2,
        width, height, nullptr, nullptr, instance, this);
    if (!created) {
        ShowError(nullptr, L"Impossibile aprire la Home.");
        return 1;
    }
    ShowWindow(created, show);
    SetFocus(pages_[0]);
    MSG command{};
    BOOL result{};
    while ((result = GetMessageW(&command, nullptr, 0, 0)) > 0) {
        if (command.message == WM_KEYDOWN && command.wParam == VK_TAB) {
            const HWND root = GetAncestor(command.hwnd, GA_ROOT);
            if (root && IsDialogMessageW(root, &command)) {
                continue;
            }
        }
        TranslateMessage(&command);
        DispatchMessageW(&command);
    }
    return result < 0 ? 1 : static_cast<int>(command.wParam);
}

LRESULT HomeWindow::Proc(HWND window, UINT message, WPARAM wparam, LPARAM lparam)
{
    if (message == WM_NCCREATE) {
        const auto& creation = *reinterpret_cast<const CREATESTRUCTW*>(lparam);
        auto* self = static_cast<HomeWindow*>(creation.lpCreateParams);
        self->window_ = window;
        SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(self));
    }
    auto* self = reinterpret_cast<HomeWindow*>(GetWindowLongPtrW(window, GWLP_USERDATA));
    return self ? self->Dispatch(message, wparam, lparam) : DefWindowProcW(window, message, wparam, lparam);
}

bool HomeWindow::CreateControls()
{
    const auto create = [&](LPCWSTR kind, LPCWSTR text, DWORD style, UINT id = 0) {
        return CreateWindowExW(0, kind, text, WS_CHILD | WS_VISIBLE | style, 0, 0, 0, 0,
            window_, reinterpret_cast<HMENU>(static_cast<UINT_PTR>(id)), nullptr, nullptr);
    };
    drivesLabel_ = create(L"STATIC", L"Unità disco", SS_NOPREFIX);
    quickLabel_ = create(L"STATIC", L"Accesso rapido", SS_NOPREFIX);
    constexpr DWORD tileStyle = LVS_REPORT | LVS_SINGLESEL | LVS_SHAREIMAGELISTS | LVS_AUTOARRANGE | WS_TABSTOP;
    drives_ = create(WC_LISTVIEWW, L"Unità disco", tileStyle | LVS_NOCOLUMNHEADER);
    quick_ = create(WC_LISTVIEWW, L"Accesso rapido", tileStyle | LVS_NOCOLUMNHEADER);
    const auto button = [&](LPCWSTR text, UINT id) {
        const HWND handle = create(L"BUTTON", text, BS_OWNERDRAW | WS_TABSTOP, id);
        if (handle) {
            SetWindowSubclass(handle, ButtonHover, 1, reinterpret_cast<DWORD_PTR>(this));
        }
        return handle;
    };
    for (UINT i = 0; i < pages_.size(); ++i) {
        pages_[i] = button(PageNames[i], ProjectsTab + i);
    }
    actions_[ActionIndex(Manage)] = button(L"Gestisci progetti", Manage);
    actions_[ActionIndex(Add)] = button(L"Aggiungi", Add);
    actions_[ActionIndex(Remove)] = button(L"Rimuovi dalla lista", Remove);
    actions_[ActionIndex(Sort)] = button(L"Ordina", Sort);
    actions_[ActionIndex(View)] = button(L"Visualizza", View);
    search_ = create(L"EDIT", L"", WS_TABSTOP | ES_AUTOHSCROLL | WS_BORDER, Search);
    list_ = create(WC_LISTVIEWW, L"Elenco", LVS_REPORT | LVS_SHAREIMAGELISTS | LVS_SHOWSELALWAYS
        | LVS_AUTOARRANGE | WS_TABSTOP);
    empty_ = create(L"STATIC", L"", SS_CENTER | SS_CENTERIMAGE | SS_NOPREFIX);
    if (!drivesLabel_ || !quickLabel_ || !drives_ || !quick_ || !search_ || !list_ || !empty_
        || std::ranges::find(pages_, nullptr) != pages_.end()
        || std::ranges::find(actions_, nullptr) != actions_.end()) {
        return false;
    }

    const HIMAGELIST smallImages = SystemImages(SHGFI_SMALLICON);
    const HIMAGELIST largeImages = SystemImages(SHGFI_LARGEICON);
    for (const HWND list : {drives_, quick_, list_}) {
        ListView_SetImageList(list, smallImages, LVSIL_SMALL);
        ListView_SetImageList(list, largeImages, LVSIL_NORMAL);
        ListView_SetExtendedListViewStyle(list, LVS_EX_DOUBLEBUFFER | LVS_EX_FULLROWSELECT | LVS_EX_INFOTIP);
        LVCOLUMNW first{};
        first.mask = LVCF_TEXT | LVCF_WIDTH;
        first.pszText = const_cast<LPWSTR>(L"Nome");
        first.cx = Px(310);
        ListView_InsertColumn(list, 0, &first);
        SetWindowSubclass(list, ListKeys, 1, reinterpret_cast<DWORD_PTR>(this));
    }
    LVCOLUMNW detail{};
    detail.mask = LVCF_TEXT | LVCF_WIDTH;
    detail.pszText = const_cast<LPWSTR>(L"Tipo");
    detail.cx = Px(255);
    ListView_InsertColumn(list_, 1, &detail);

    for (size_t i = 0; i < options_.size(); ++i) {
        DWORD packed{}, size = sizeof(packed);
        if (RegGetValueW(HKEY_CURRENT_USER, HomeKey, PageKeys[i],
            RRF_RT_REG_DWORD, nullptr, &packed, &size) == ERROR_SUCCESS
            && (packed >> 8) <= static_cast<DWORD>(HomeSort::Description)
            && (packed & 0xff) <= static_cast<DWORD>(ViewMode::List)) {
            options_[i] = {static_cast<HomeSort>(packed >> 8), static_cast<ViewMode>(packed & 0xff)};
        }
    }
    UpdateTheme();
    UpdateDpi(ui::Dpi(window_));
    RefreshSources();
    LoadPage(Page::Projects);
    return true;
}

void HomeWindow::UpdateDpi(UINT dpi)
{
    dpi_ = dpi;
    const auto makeFont = [&](int size, LONG weight) {
        return CreateFontW(-Px(size), 0, 0, 0, weight, FALSE, FALSE, FALSE,
            DEFAULT_CHARSET, OUT_DEFAULT_PRECIS, CLIP_DEFAULT_PRECIS, CLEARTYPE_QUALITY,
            DEFAULT_PITCH, L"Segoe UI");
    };
    const HFONT font = makeFont(14, FW_NORMAL);
    const HFONT heading = makeFont(16, FW_SEMIBOLD);
    if (font) {
        for (const HWND handle : {drives_, quick_, list_, search_, empty_, ListView_GetHeader(list_)}) {
            SendMessageW(handle, WM_SETFONT, reinterpret_cast<WPARAM>(font), TRUE);
        }
        for (const HWND page : pages_) {
            SendMessageW(page, WM_SETFONT, reinterpret_cast<WPARAM>(font), TRUE);
        }
        for (const HWND action : actions_) {
            SendMessageW(action, WM_SETFONT, reinterpret_cast<WPARAM>(font), TRUE);
        }
        if (font_) {
            DeleteObject(font_);
        }
        font_ = font;
    }
    if (heading) {
        SendMessageW(drivesLabel_, WM_SETFONT, reinterpret_cast<WPARAM>(heading), TRUE);
        SendMessageW(quickLabel_, WM_SETFONT, reinterpret_cast<WPARAM>(heading), TRUE);
        if (heading_) {
            DeleteObject(heading_);
        }
        heading_ = heading;
    }
    SendMessageW(search_, EM_SETMARGINS, EC_LEFTMARGIN | EC_RIGHTMARGIN, MAKELPARAM(Px(8), Px(8)));
}

void HomeWindow::UpdateTheme()
{
    theme_ = ui::ReadTheme();
    ui::ApplyFrame(window_, theme_);
    for (const HWND list : {drives_, quick_, list_}) {
        ui::ApplyList(list, theme_);
    }
    if (editBackground_) {
        DeleteObject(editBackground_);
    }
    editBackground_ = CreateSolidBrush(theme_.surface);
    RedrawWindow(window_, nullptr, nullptr, RDW_INVALIDATE | RDW_ERASE | RDW_ALLCHILDREN);
}

void HomeWindow::ConfigureTile(HWND tile, int width, size_t count, int& y, int maxRows)
{
    const int columns = std::clamp(width / Px(190), 1, 4);
    const int rows = std::clamp(static_cast<int>((count + columns - 1) / columns), 1, maxRows);
    const int height = rows * Px(51) + Px(4);
    MoveWindow(tile, Px(24), y, width, height, TRUE);

    LVTILEVIEWINFO tiles{};
    tiles.cbSize = sizeof(tiles);
    tiles.dwMask = LVTVIM_COLUMNS | LVTVIM_TILESIZE;
    tiles.dwFlags = LVTVIF_FIXEDSIZE;
    tiles.cLines = 1;
    tiles.sizeTile = {std::max(Px(100), (width - Px(21)) / columns), Px(50)};
    ListView_SetTileViewInfo(tile, &tiles);
    y += height;
}

void HomeWindow::Layout()
{
    if (!list_) {
        return;
    }
    RECT bounds{};
    GetClientRect(window_, &bounds);
    const int width = std::max(1L, bounds.right - Px(48));
    int y = Px(18);
    MoveWindow(drivesLabel_, Px(24), y, width, Px(23), TRUE);
    y += Px(26);
    ConfigureTile(drives_, width, units_.size(), y, 2);
    y += Px(16);
    MoveWindow(quickLabel_, Px(24), y, width, Px(23), TRUE);
    y += Px(26);
    ConfigureTile(quick_, width, shortcuts_.size(), y, 2);
    y += Px(14);
    const std::array widths{106, 106, 112, 112};
    int x = Px(24);
    for (size_t i = 0; i < pages_.size(); ++i) {
        MoveWindow(pages_[i], x, y, Px(widths[i]), Px(32), TRUE);
        x += Px(widths[i] + 6);
    }

    y += Px(42);
    x = Px(24);
    const auto placeAction = [&](UINT action, int size, bool visible) {
        const HWND button = actions_[ActionIndex(action)];
        ShowWindow(button, visible ? SW_SHOWNA : SW_HIDE);
        if (visible) {
            MoveWindow(button, x, y, Px(size), Px(30), TRUE);
            x += Px(size + 4);
        }
    };
    placeAction(Manage, 144, page_ == Page::Projects);
    placeAction(Add, 109, page_ == Page::Favorites);
    placeAction(Remove, 148, page_ == Page::Favorites || page_ == Page::Recent);
    placeAction(Sort, 92, true);
    placeAction(View, 103, true);
    const int searchWidth = std::clamp(bounds.right - x - Px(36), static_cast<LONG>(Px(130)), static_cast<LONG>(Px(235)));
    MoveWindow(search_, bounds.right - Px(24) - searchWidth, y + Px(2), searchWidth, Px(26), TRUE);
    y += Px(39);
    const int listHeight = std::max(1L, bounds.bottom - y - Px(17));
    MoveWindow(list_, Px(24), y, width, listHeight, TRUE);
    if (Options().view == ViewMode::Details) {
        RECT client{};
        GetClientRect(list_, &client);
        const int first = MulDiv(client.right - 1, 62, 100);
        ListView_SetColumnWidth(list_, 0, first);
        ListView_SetColumnWidth(list_, 1, client.right - first - 1);
        InvalidateRect(ListView_GetHeader(list_), nullptr, FALSE);
    }
    const int inset = Options().view == ViewMode::Details ? Px(28) : 0;
    MoveWindow(empty_, Px(25), y + inset, width - 2, std::max(1, listHeight - inset), TRUE);
    InvalidateRect(window_, nullptr, FALSE);
}

void HomeWindow::PopulateTiles(HWND tile, const std::vector<HomeItem>& items)
{
    SendMessageW(tile, WM_SETREDRAW, FALSE, 0);
    ListView_DeleteAllItems(tile);
    ListView_SetView(tile, LV_VIEW_TILE);
    for (const auto& item : items) {
        LVITEMW row{};
        row.mask = LVIF_TEXT | LVIF_IMAGE;
        row.iItem = ListView_GetItemCount(tile);
        row.pszText = const_cast<LPWSTR>(item.name.c_str());
        row.iImage = item.icon;
        ListView_InsertItem(tile, &row);
    }
    SendMessageW(tile, WM_SETREDRAW, TRUE, 0);
    InvalidateRect(tile, nullptr, TRUE);
}

void HomeWindow::RefreshSources()
{
    units_ = HomeDrives();
    shortcuts_ = HomeQuickAccess();
    PopulateTiles(drives_, units_);
    PopulateTiles(quick_, shortcuts_);
    Layout();
}

void HomeWindow::LoadPage(Page page)
{
    page_ = page;
    auto& items = pagesData_[PageIndex()];
    if (page == Page::Projects || page == Page::Favorites) {
        std::vector<ProjectReference> references;
        const auto kind = page == Page::Projects ? ReferenceList::Projects : ReferenceList::Favorites;
        if (ReadReferences(kind, references) == ERROR_SUCCESS) {
            items.clear();
            items.reserve(references.size());
            for (const auto& reference : references) {
                items.push_back(HomeReference(reference, page == Page::Favorites));
            }
        } else {
            ShowError(window_, L"Impossibile leggere l'elenco.");
        }
    } else if (page == Page::Recent) {
        std::vector<ProjectReference> hidden;
        ReadReferences(ReferenceList::HiddenRecent, hidden);
        std::set<std::wstring, ReferenceLess> excluded;
        for (const auto& reference : hidden) {
            excluded.insert(reference.path);
        }
        items = HomeRecent();
        std::erase_if(items, [&](const HomeItem& item) { return excluded.contains(item.identity); });
    }

    rebinding_ = true;
    SetWindowTextW(search_, filters_[PageIndex()].c_str());
    const std::wstring cue = std::wstring(L"Cerca in ") + PageNames[PageIndex()];
    SendMessageW(search_, EM_SETCUEBANNER, FALSE, reinterpret_cast<LPARAM>(cue.c_str()));
    EnableWindow(search_, page != Page::Shared);
    EnableWindow(actions_[ActionIndex(Sort)], page != Page::Shared);
    EnableWindow(actions_[ActionIndex(View)], page != Page::Shared);
    for (const HWND button : pages_) {
        InvalidateRect(button, nullptr, FALSE);
    }
    LVCOLUMNW column{};
    column.mask = LVCF_TEXT;
    column.pszText = const_cast<LPWSTR>(page == Page::Recent ? L"Data nella cronologia"
        : page == Page::Favorites ? L"Percorso" : L"Tipo");
    ListView_SetColumn(list_, 1, &column);
    rebinding_ = false;
    RebuildList();
}

void HomeWindow::RebuildList()
{
    const auto& items = pagesData_[PageIndex()];
    const auto& filter = filters_[PageIndex()];
    shown_.clear();
    const auto matches = [&](const std::wstring& text) {
        return FindNLSStringEx(LOCALE_NAME_USER_DEFAULT, FIND_FROMSTART | NORM_IGNORECASE,
            text.c_str(), static_cast<int>(text.size()), filter.c_str(), static_cast<int>(filter.size()),
            nullptr, nullptr, nullptr, 0) >= 0;
    };
    for (size_t i = 0; i < items.size(); ++i) {
        if (filter.empty() || matches(items[i].name) || matches(items[i].path)) {
            shown_.push_back(i);
        }
    }
    if (Options().order != HomeSort::Source) {
        std::stable_sort(shown_.begin(), shown_.end(), [&](size_t left, size_t right) {
            const auto& first = items[left];
            const auto& second = items[right];
            if (Options().order == HomeSort::Description && page_ != Page::Recent) {
                const int comparison = CompareText(first.detail.c_str(), second.detail.c_str());
                if (comparison == CSTR_LESS_THAN || comparison == CSTR_GREATER_THAN) {
                    return comparison == CSTR_LESS_THAN;
                }
            }
            return CompareText(first.name.c_str(), second.name.c_str()) == CSTR_LESS_THAN;
        });
    }
    rebinding_ = true;
    SendMessageW(list_, WM_SETREDRAW, FALSE, 0);
    ListView_SetView(list_, ListViews[static_cast<size_t>(Options().view)]);
    ui::AttachHeader(list_, theme_);
    ListView_DeleteAllItems(list_);
    for (const auto index : shown_) {
        const auto& item = items[index];
        LVITEMW row{};
        row.mask = LVIF_TEXT | LVIF_IMAGE;
        row.iItem = ListView_GetItemCount(list_);
        row.pszText = const_cast<LPWSTR>(item.name.c_str());
        row.iImage = item.icon;
        const int position = ListView_InsertItem(list_, &row);
        if (position >= 0) {
            ListView_SetItemText(list_, position, 1, const_cast<LPWSTR>(item.detail.c_str()));
        }
    }
    SendMessageW(list_, WM_SETREDRAW, TRUE, 0);
    InvalidateRect(list_, nullptr, TRUE);
    constexpr std::array<const wchar_t*, 4> emptyStates{
        L"Nessun progetto. Apri Gestisci progetti per aggiungerne uno.",
        L"Nessun preferito. Usa Aggiungi per salvare un riferimento.",
        L"Nessun elemento recente da mostrare.",
        L"Le condivisioni dell’account non sono disponibili in questa vista."
    };
    SetWindowTextW(empty_, filter.empty() ? emptyStates[PageIndex()] : L"Nessun risultato.");
    ShowWindow(empty_, shown_.empty() ? SW_SHOWNA : SW_HIDE);
    rebinding_ = false;
    Layout();
    UpdateActions();
}

void HomeWindow::UpdateActions()
{
    EnableWindow(actions_[ActionIndex(Remove)],
        (page_ == Page::Favorites || page_ == Page::Recent) && ListView_GetSelectedCount(list_) != 0);
}

void HomeWindow::ChangeOptions(PageOptions next)
{
    const DWORD packed = (static_cast<DWORD>(next.order) << 8) | static_cast<DWORD>(next.view);
    if (RegSetKeyValueW(HKEY_CURRENT_USER, HomeKey, PageKeys[PageIndex()], REG_DWORD, &packed,
        sizeof(packed)) != ERROR_SUCCESS) {
        ShowError(window_, L"Impossibile salvare le opzioni della vista.");
        return;
    }
    options_[PageIndex()] = next;
    RebuildList();
}

void HomeWindow::ShowOptions(UINT command)
{
    using ui::MenuEntry;
    const auto options = Options();
    const std::array add{MenuEntry{AddFiles, L"File e collegamenti…"}, MenuEntry{AddFolders, L"Cartelle…"}};
    const std::array sort{
        MenuEntry{SortSource, page_ == Page::Recent ? L"Più recenti" : L"Ordine della lista",
            options.order == HomeSort::Source},
        MenuEntry{SortName, L"Nome", options.order == HomeSort::Name},
        MenuEntry{SortDescription, page_ == Page::Favorites ? L"Percorso" : L"Tipo",
            options.order == HomeSort::Description}
    };
    const std::array view{
        MenuEntry{Details, L"Dettagli", options.view == ViewMode::Details},
        MenuEntry{LargeIcons, L"Icone grandi", options.view == ViewMode::LargeIcons},
        MenuEntry{SmallIcons, L"Icone piccole", options.view == ViewMode::SmallIcons},
        MenuEntry{List, L"Elenco", options.view == ViewMode::List}
    };
    std::span<const MenuEntry> entries;
    switch (command) {
    case Add: entries = add; break;
    case Sort: entries = std::span(sort).first(page_ == Page::Recent ? 2 : 3); break;
    case View: entries = view; break;
    }
    RECT anchor{};
    GetWindowRect(actions_[ActionIndex(command)], &anchor);
    if (const UINT chosen = ui::Popup(window_, anchor, entries, theme_)) {
        PostMessageW(window_, WM_COMMAND, chosen, 0);
    }
}

void HomeWindow::AddFavorites(bool folders)
{
    ComPtr<IFileOpenDialog> dialog;
    HRESULT result = CoCreateInstance(CLSID_FileOpenDialog, nullptr, CLSCTX_INPROC_SERVER,
        IID_PPV_ARGS(dialog.GetAddressOf()));
    FILEOPENDIALOGOPTIONS flags{};
    if (SUCCEEDED(result)) {
        result = dialog->GetOptions(&flags);
    }
    if (SUCCEEDED(result)) {
        result = dialog->SetOptions(flags | FOS_ALLOWMULTISELECT | FOS_FORCEFILESYSTEM
            | FOS_NOCHANGEDIR | FOS_NODEREFERENCELINKS | (folders ? FOS_PICKFOLDERS : FOS_FILEMUSTEXIST));
    }
    if (SUCCEEDED(result)) {
        dialog->SetTitle(folders ? L"Aggiungi cartelle ai preferiti" : L"Aggiungi file ai preferiti");
        dialog->SetOkButtonLabel(L"Aggiungi");
        result = dialog->Show(window_);
    }
    if (result == HRESULT_FROM_WIN32(ERROR_CANCELLED)) {
        return;
    }
    ComPtr<IShellItemArray> items;
    DWORD count{};
    if (SUCCEEDED(result)) {
        result = dialog->GetResults(items.GetAddressOf());
    }
    if (SUCCEEDED(result)) {
        result = items->GetCount(&count);
    }
    std::vector<ProjectReference> favorites;
    const auto state = ReadReferences(ReferenceList::Favorites, favorites);
    if (FAILED(result) || state != ERROR_SUCCESS) {
        ShowError(window_, L"Impossibile aggiungere gli elementi ai preferiti.");
        return;
    }

    std::set<std::wstring, ReferenceLess> existing;
    for (const auto& favorite : favorites) {
        existing.insert(favorite.path);
    }
    bool changed = false;
    for (DWORD i = 0; i < count; ++i) {
        ComPtr<IShellItem> item;
        PWSTR path{};
        if (FAILED(items->GetItemAt(i, item.GetAddressOf()))
            || FAILED(item->GetDisplayName(SIGDN_FILESYSPATH, &path))) {
            CoTaskMemFree(path);
            ShowError(window_, L"Impossibile leggere gli elementi selezionati.");
            return;
        }
        if (existing.insert(path).second) {
            favorites.push_back({path, folders});
            changed = true;
        }
        CoTaskMemFree(path);
    }
    if (changed && SaveReferences(ReferenceList::Favorites, favorites) != ERROR_SUCCESS) {
        ShowError(window_, L"Impossibile salvare i preferiti.");
        return;
    }
    LoadPage(Page::Favorites);
}

void HomeWindow::RemoveSelected()
{
    if (page_ != Page::Favorites && page_ != Page::Recent) {
        return;
    }
    std::set<std::wstring, ReferenceLess> selected;
    const auto& items = pagesData_[PageIndex()];
    for (int row = -1; (row = ListView_GetNextItem(list_, row, LVNI_SELECTED)) >= 0;) {
        if (static_cast<size_t>(row) < shown_.size()) {
            selected.insert(items[shown_[row]].identity);
        }
    }
    if (selected.empty()) {
        return;
    }
    std::vector<ProjectReference> references;
    const auto kind = page_ == Page::Favorites ? ReferenceList::Favorites : ReferenceList::HiddenRecent;
    if (ReadReferences(kind, references) != ERROR_SUCCESS) {
        ShowError(window_, L"Impossibile leggere i riferimenti della vista.");
        return;
    }
    if (page_ == Page::Favorites) {
        std::erase_if(references, [&](const ProjectReference& item) { return selected.contains(item.path); });
    } else {
        for (const auto& item : selected) {
            references.push_back({item, false});
        }
    }
    if (SaveReferences(kind, references) != ERROR_SUCCESS) {
        ShowError(window_, L"Impossibile aggiornare l'elenco.");
        return;
    }
    LoadPage(page_);
    SetFocus(list_);
}

void HomeWindow::Open(const HomeItem& item)
{
    SHELLEXECUTEINFOW open{};
    open.cbSize = sizeof(open);
    open.fMask = SEE_MASK_FLAG_NO_UI;
    open.hwnd = window_;
    open.lpFile = item.shortcut.empty() ? item.path.c_str() : item.shortcut.c_str();
    open.nShow = SW_SHOWNORMAL;
    if (!ShellExecuteExW(&open)) {
        ShowError(window_, L"Impossibile aprire l'elemento.");
    }
}

void HomeWindow::OpenSelection(HWND list, int row)
{
    if (row < 0) {
        return;
    }
    const auto index = static_cast<size_t>(row);
    if (list == list_ && index < shown_.size()) {
        Open(pagesData_[PageIndex()][shown_[index]]);
    } else if (list == drives_ && index < units_.size()) {
        Open(units_[index]);
    } else if (list == quick_ && index < shortcuts_.size()) {
        Open(shortcuts_[index]);
    }
}

void HomeWindow::RunCommand(UINT command)
{
    if (command >= ProjectsTab && command <= SharedTab) {
        LoadPage(static_cast<Page>(command - ProjectsTab));
    } else if (command >= SortSource && command <= SortDescription) {
        ChangeOptions({static_cast<HomeSort>(command - SortSource), Options().view});
    } else if (command >= Details && command <= List) {
        ChangeOptions({Options().order, static_cast<ViewMode>(command - Details)});
    } else if (command == Manage) {
        ShowProjectManager(window_);
    } else if (command == AddFiles || command == AddFolders) {
        AddFavorites(command == AddFolders);
    } else if (command == Remove) {
        RemoveSelected();
    } else if (command == Add || command == Sort || command == View) {
        ShowOptions(command);
    }
}

LRESULT HomeWindow::OnNotify(NMHDR& note)
{
    if (note.hwndFrom != list_ && note.hwndFrom != drives_ && note.hwndFrom != quick_) {
        return 0;
    }
    switch (note.code) {
    case NM_DBLCLK:
        OpenSelection(note.hwndFrom, reinterpret_cast<NMITEMACTIVATE&>(note).iItem);
        return 0;
    case LVN_ITEMCHANGED:
        if (note.hwndFrom == list_ && !rebinding_) {
            UpdateActions();
        }
        return 0;
    case LVN_GETINFOTIPW: {
        auto& tip = reinterpret_cast<NMLVGETINFOTIPW&>(note);
        if (tip.iItem < 0 || tip.cchTextMax <= 0) {
            return 0;
        }
        const auto row = static_cast<size_t>(tip.iItem);
        const HomeItem* item = nullptr;
        if (note.hwndFrom == list_ && row < shown_.size()) {
            item = &pagesData_[PageIndex()][shown_[row]];
        } else if (note.hwndFrom == quick_ && row < shortcuts_.size()) {
            item = &shortcuts_[row];
        } else if (note.hwndFrom == drives_ && row < units_.size()) {
            item = &units_[row];
        }
        if (item) {
            wcsncpy_s(tip.pszText, tip.cchTextMax, item->path.c_str(), _TRUNCATE);
        }
        return 0;
    }
    case NM_CUSTOMDRAW: {
        if (theme_.highContrast) {
            return CDRF_DODEFAULT;
        }
        auto& draw = reinterpret_cast<NMLVCUSTOMDRAW&>(note);
        if (draw.nmcd.dwDrawStage == CDDS_PREPAINT) {
            return CDRF_NOTIFYITEMDRAW;
        }
        if (draw.nmcd.dwDrawStage == CDDS_ITEMPREPAINT) {
            draw.clrText = theme_.text;
            draw.clrTextBk = theme_.surface;
        }
        return CDRF_DODEFAULT;
    }
    }
    return 0;
}

void HomeWindow::DrawButton(const DRAWITEMSTRUCT& item)
{
    const UINT id = item.CtlID;
    const bool tab = id >= ProjectsTab && id <= SharedTab;
    const bool current = tab && id - ProjectsTab == PageIndex();
    const bool hot = item.hwndItem == hovered_ || (item.itemState & (ODS_HOTLIGHT | ODS_SELECTED));
    const bool disabled = (item.itemState & ODS_DISABLED) != 0;
    const RECT outer = item.rcItem;
    ui::Fill(item.hDC, outer, theme_.surface);
    RECT bounds = outer;
    InflateRect(&bounds, -1, -1);
    if (current || tab || (hot && !disabled)) {
        const COLORREF background = current ? theme_.accent : hot ? theme_.hover : theme_.bar;
        ui::Rounded(item.hDC, bounds, Px(tab ? 15 : 5), background);
    }
    const COLORREF foreground = disabled ? theme_.muted : current
        ? (theme_.highContrast ? GetSysColor(COLOR_HIGHLIGHTTEXT)
            : theme_.dark ? RGB(24, 14, 22) : RGB(255, 255, 255))
        : theme_.text;
    const bool dropdown = id == Add || id == Sort || id == View;
    const bool glyph = dropdown || id == Remove;
    const int size = Px(15);
    const int center = (bounds.top + bounds.bottom - size) / 2;
    if (glyph) {
        const auto icon = id == Add ? ui::Glyph::Add : id == Remove ? ui::Glyph::Remove
            : id == Sort ? ui::Glyph::Sort : ui::Glyph::View;
        ui::Icon(item.hDC, bounds.left + Px(8), center, size, icon, foreground);
    }
    if (dropdown) {
        ui::Icon(item.hDC, bounds.right - Px(15), center + Px(2), Px(11), ui::Glyph::Down, foreground);
    }
    wchar_t caption[80]{};
    GetWindowTextW(item.hwndItem, caption, ARRAYSIZE(caption));
    RECT label = bounds;
    label.left += Px(glyph ? 29 : 6);
    label.right -= Px(dropdown ? 19 : 6);
    const auto previous = font_ ? SelectObject(item.hDC, font_) : nullptr;
    ui::Label(item.hDC, label, caption, foreground, glyph ? DT_LEFT : DT_CENTER);
    if (previous) {
        SelectObject(item.hDC, previous);
    }
    if ((item.itemState & (ODS_FOCUS | ODS_NOFOCUSRECT)) == ODS_FOCUS) {
        InflateRect(&bounds, -Px(3), -Px(3));
        DrawFocusRect(item.hDC, &bounds);
    }
}

LRESULT HomeWindow::Dispatch(UINT message, WPARAM wparam, LPARAM lparam)
{
    switch (message) {
    case WM_CREATE:
        return CreateControls() ? 0 : -1;
    case WM_SIZE:
        if (wparam != SIZE_MINIMIZED) {
            Layout();
        }
        return 0;
    case WM_GETMINMAXINFO: {
        auto& limits = *reinterpret_cast<MINMAXINFO*>(lparam);
        limits.ptMinTrackSize.x = Px(745);
        limits.ptMinTrackSize.y = Px(530);
        return 0;
    }
    case DpiChanged: {
        UpdateDpi(LOWORD(wparam));
        const auto& bounds = *reinterpret_cast<RECT*>(lparam);
        SetWindowPos(window_, nullptr, bounds.left, bounds.top, bounds.right - bounds.left,
            bounds.bottom - bounds.top, SWP_NOZORDER | SWP_NOACTIVATE);
        Layout();
        return 0;
    }
    case WM_SETTINGCHANGE:
    case WM_SYSCOLORCHANGE:
        if (list_) {
            UpdateTheme();
        }
        return 0;
    case WM_ERASEBKGND: {
        RECT bounds{};
        GetClientRect(window_, &bounds);
        ui::Fill(reinterpret_cast<HDC>(wparam), bounds, theme_.surface);
        return 1;
    }
    case WM_CTLCOLORSTATIC:
    case WM_CTLCOLOREDIT:
        SetTextColor(reinterpret_cast<HDC>(wparam), reinterpret_cast<HWND>(lparam) == empty_
            ? theme_.muted : theme_.text);
        SetBkColor(reinterpret_cast<HDC>(wparam), theme_.surface);
        return reinterpret_cast<LRESULT>(editBackground_);
    case WM_NOTIFY:
        return OnNotify(*reinterpret_cast<NMHDR*>(lparam));
    case WM_DRAWITEM: {
        const auto& item = *reinterpret_cast<const DRAWITEMSTRUCT*>(lparam);
        if (item.CtlType == ODT_BUTTON) {
            DrawButton(item);
            return TRUE;
        }
        return ui::DrawMenu(theme_, dpi_, font_, item);
    }
    case WM_MEASUREITEM:
        return ui::MeasureMenu(theme_, dpi_, font_, *reinterpret_cast<MEASUREITEMSTRUCT*>(lparam), window_);
    case WM_COMMAND:
        if (LOWORD(wparam) == Search && HIWORD(wparam) == EN_CHANGE && !rebinding_) {
            const int count = GetWindowTextLengthW(search_);
            std::wstring filter(count + 1, L'\0');
            filter.resize(GetWindowTextW(search_, filter.data(), count + 1));
            filters_[PageIndex()] = std::move(filter);
            RebuildList();
        } else if (LOWORD(wparam) != Search) {
            RunCommand(LOWORD(wparam));
        }
        return 0;
    case ProjectListChanged:
        if (page_ == Page::Projects) {
            LoadPage(Page::Projects);
        }
        return 0;
    case WM_DEVICECHANGE:
        PostMessageW(window_, WM_APP + 13, 0, 0);
        return 0;
    case WM_APP + 13:
        RefreshSources();
        LoadPage(page_);
        return 0;
    case WM_DESTROY:
        if (font_) {
            DeleteObject(font_);
        }
        if (heading_) {
            DeleteObject(heading_);
        }
        if (editBackground_) {
            DeleteObject(editBackground_);
        }
        PostQuitMessage(0);
        return 0;
    }
    return DefWindowProcW(window_, message, wparam, lparam);
}

LRESULT HomeWindow::ListKeys(HWND list, UINT message, WPARAM wparam, LPARAM lparam, UINT_PTR, DWORD_PTR context)
{
    auto& home = *reinterpret_cast<HomeWindow*>(context);
    if (message == WM_NCDESTROY) {
        RemoveWindowSubclass(list, ListKeys, 1);
    }
    if (message == WM_KEYDOWN) {
        if (wparam == VK_RETURN) {
            home.OpenSelection(list, home.Focused(list));
            return 0;
        }
        if (wparam == VK_DELETE && list == home.list_) {
            home.RemoveSelected();
            return 0;
        }
        if (wparam == 'A' && GetKeyState(VK_CONTROL) < 0 && list == home.list_) {
            ListView_SetItemState(list, -1, LVIS_SELECTED, LVIS_SELECTED);
            return 0;
        }
    }
    return DefSubclassProc(list, message, wparam, lparam);
}

LRESULT HomeWindow::ButtonHover(HWND button, UINT message, WPARAM wparam, LPARAM lparam, UINT_PTR, DWORD_PTR context)
{
    auto& home = *reinterpret_cast<HomeWindow*>(context);
    if (message == WM_MOUSEMOVE && button != home.hovered_) {
        TRACKMOUSEEVENT track{sizeof(track), TME_LEAVE, button, 0};
        TrackMouseEvent(&track);
        home.hovered_ = button;
        InvalidateRect(button, nullptr, FALSE);
    } else if (message == WM_MOUSELEAVE && button == home.hovered_) {
        home.hovered_ = nullptr;
        InvalidateRect(button, nullptr, FALSE);
    } else if (message == WM_NCDESTROY) {
        RemoveWindowSubclass(button, ButtonHover, 1);
    }
    return DefSubclassProc(button, message, wparam, lparam);
}
}

int RunHome(HINSTANCE instance, int show)
{
    HomeWindow home;
    return home.Run(instance, show);
}
