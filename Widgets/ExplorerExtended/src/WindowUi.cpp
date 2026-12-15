#include "WindowUi.h"

#include <commctrl.h>
#include <dwmapi.h>

#include <algorithm>

namespace ui {
namespace {
LRESULT CALLBACK HeaderPaint(HWND header, UINT message, WPARAM wparam, LPARAM lparam,
    UINT_PTR, DWORD_PTR context)
{
    const auto& theme = *reinterpret_cast<const Theme*>(context);
    if (message == WM_NCDESTROY) {
        RemoveWindowSubclass(header, HeaderPaint, 1);
    }
    if (theme.highContrast) {
        return DefSubclassProc(header, message, wparam, lparam);
    }
    if (message == WM_ERASEBKGND) {
        return 1;
    }
    if (message != WM_PAINT) {
        return DefSubclassProc(header, message, wparam, lparam);
    }

    PAINTSTRUCT paint{};
    HDC dc = BeginPaint(header, &paint);
    RECT client{};
    GetClientRect(header, &client);
    Fill(dc, client, theme.surface);
    const int padding = MulDiv(12, Dpi(header), 96);
    const HFONT font = reinterpret_cast<HFONT>(SendMessageW(header, WM_GETFONT, 0, 0));
    const auto oldFont = font ? SelectObject(dc, font) : nullptr;
    const int count = Header_GetItemCount(header);
    for (int i = 0; i < count; ++i) {
        RECT cell{};
        if (!Header_GetItemRect(header, i, &cell)) {
            continue;
        }
        wchar_t text[128]{};
        HDITEMW item{};
        item.mask = HDI_TEXT;
        item.pszText = text;
        item.cchTextMax = ARRAYSIZE(text);
        if (Header_GetItem(header, i, &item)) {
            RECT label{cell.left + padding, cell.top, cell.right - padding, cell.bottom};
            Label(dc, label, text, theme.text);
        }
        if (i + 1 < count) {
            Fill(dc, {cell.right - 1, cell.top + 4, cell.right, cell.bottom - 4}, theme.line);
        }
    }
    Fill(dc, {client.left, client.bottom - 1, client.right, client.bottom}, theme.line);
    if (oldFont) {
        SelectObject(dc, oldFont);
    }
    EndPaint(header, &paint);
    return 0;
}
}

Theme ReadTheme()
{
    HIGHCONTRASTW contrast{sizeof(HIGHCONTRASTW)};
    SystemParametersInfoW(SPI_GETHIGHCONTRAST, sizeof(contrast), &contrast, 0);
    if (contrast.dwFlags & HCF_HIGHCONTRASTON) {
        return {GetSysColor(COLOR_WINDOW), GetSysColor(COLOR_BTNFACE), GetSysColor(COLOR_WINDOWTEXT),
            GetSysColor(COLOR_GRAYTEXT), GetSysColor(COLOR_WINDOWTEXT), GetSysColor(COLOR_BTNFACE),
            GetSysColor(COLOR_HIGHLIGHT), GetSysColor(COLOR_HIGHLIGHT), false, true};
    }

    DWORD light = 1;
    DWORD size = sizeof(light);
    RegGetValueW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Themes\\Personalize",
        L"AppsUseLightTheme", RRF_RT_REG_DWORD, nullptr, &light, &size);
    if (light) {
        return {RGB(255, 255, 255), RGB(248, 249, 251), RGB(29, 31, 35), RGB(91, 96, 105),
            RGB(219, 225, 232), RGB(237, 241, 247), RGB(223, 237, 252), RGB(0, 94, 179), false, false};
    }
    return {RGB(22, 22, 25), RGB(27, 27, 31), RGB(244, 244, 246), RGB(175, 176, 184),
        RGB(65, 65, 71), RGB(46, 46, 52), RGB(77, 32, 63), RGB(236, 84, 189), true, false};
}

void ApplyFrame(HWND window, const Theme& theme)
{
    constexpr auto immersiveDark = static_cast<DWMWINDOWATTRIBUTE>(20);
    const BOOL enable = theme.dark;
    DwmSetWindowAttribute(window, immersiveDark, &enable, sizeof(enable));
}

void ApplyList(HWND list, const Theme& theme)
{
    ListView_SetBkColor(list, theme.surface);
    ListView_SetTextBkColor(list, theme.surface);
    ListView_SetTextColor(list, theme.text);
    if (const HWND header = ListView_GetHeader(list)) {
        InvalidateRect(header, nullptr, TRUE);
    }
}

void AttachHeader(HWND list, const Theme& theme)
{
    if (const HWND header = ListView_GetHeader(list)) {
        SetWindowSubclass(header, HeaderPaint, 1, reinterpret_cast<DWORD_PTR>(&theme));
    }
}

UINT Dpi(HWND window)
{
    using GetWindowDpi = UINT(WINAPI*)(HWND);
    const auto query = reinterpret_cast<GetWindowDpi>(
        GetProcAddress(GetModuleHandleW(L"user32.dll"), "GetDpiForWindow"));
    if (window && query) {
        if (const UINT dpi = query(window)) {
            return dpi;
        }
    }
    const HDC dc = GetDC(nullptr);
    const int dpi = dc ? GetDeviceCaps(dc, LOGPIXELSX) : 96;
    if (dc) {
        ReleaseDC(nullptr, dc);
    }
    return dpi > 0 ? static_cast<UINT>(dpi) : 96;
}

void Fill(HDC dc, RECT bounds, COLORREF color)
{
    SetDCBrushColor(dc, color);
    FillRect(dc, &bounds, static_cast<HBRUSH>(GetStockObject(DC_BRUSH)));
}

void Label(HDC dc, RECT bounds, std::wstring_view text, COLORREF color, UINT alignment)
{
    if (bounds.right <= bounds.left || bounds.bottom <= bounds.top) {
        return;
    }
    SetBkMode(dc, TRANSPARENT);
    SetTextColor(dc, color);
    DrawTextW(dc, text.data(), static_cast<int>(text.size()), &bounds,
        alignment | DT_VCENTER | DT_SINGLELINE | DT_END_ELLIPSIS | DT_NOPREFIX);
}

void Rounded(HDC dc, RECT bounds, int radius, COLORREF color)
{
    const int state = SaveDC(dc);
    SelectObject(dc, GetStockObject(DC_BRUSH));
    SelectObject(dc, GetStockObject(NULL_PEN));
    SetDCBrushColor(dc, color);
    RoundRect(dc, bounds.left, bounds.top, bounds.right, bounds.bottom, radius * 2, radius * 2);
    RestoreDC(dc, state);
}

void Icon(HDC dc, int x, int y, int size, Glyph glyph, COLORREF color)
{
    const HPEN pen = CreatePen(PS_SOLID, std::max(1, size / 12), color);
    const int state = SaveDC(dc);
    SelectObject(dc, pen);
    SelectObject(dc, GetStockObject(NULL_BRUSH));
    const auto px = [size](int coordinate) { return MulDiv(coordinate, size, 16); };
    const auto line = [&](int left, int top, int right, int bottom) {
        MoveToEx(dc, x + px(left), y + px(top), nullptr);
        LineTo(dc, x + px(right), y + px(bottom));
    };
    const auto ellipse = [&](int left, int top, int right, int bottom) {
        Ellipse(dc, x + px(left), y + px(top), x + px(right), y + px(bottom));
    };
    switch (glyph) {
    case Glyph::Add:
        line(8, 2, 8, 15);
        line(2, 8, 15, 8);
        break;
    case Glyph::Remove:
        ellipse(1, 1, 15, 15);
        line(5, 8, 12, 8);
        break;
    case Glyph::Sort:
        line(5, 14, 5, 3);
        line(1, 6, 5, 2);
        line(5, 2, 9, 6);
        line(12, 2, 12, 14);
        line(8, 11, 12, 15);
        line(12, 15, 16, 11);
        break;
    case Glyph::View:
        ellipse(1, 2, 6, 7);
        ellipse(1, 10, 6, 15);
        line(8, 4, 16, 4);
        line(8, 12, 16, 12);
        break;
    case Glyph::Down:
        line(3, 6, 8, 11);
        line(8, 11, 14, 5);
        break;
    case Glyph::Tick:
        line(2, 8, 6, 12);
        line(6, 12, 14, 4);
        break;
    }
    RestoreDC(dc, state);
    DeleteObject(pen);
}

UINT Popup(HWND window, RECT anchor, std::span<const MenuEntry> entries, const Theme& theme)
{
    const HMENU menu = CreatePopupMenu();
    if (!menu) {
        return 0;
    }
    const HBRUSH background = theme.highContrast ? nullptr : CreateSolidBrush(theme.bar);
    if (background) {
        MENUINFO style{};
        style.cbSize = sizeof(style);
        style.fMask = MIM_BACKGROUND;
        style.hbrBack = background;
        SetMenuInfo(menu, &style);
    }
    for (const auto& entry : entries) {
        MENUITEMINFOW item{};
        item.cbSize = sizeof(item);
        item.fMask = MIIM_FTYPE | MIIM_ID | MIIM_STATE | MIIM_STRING | MIIM_DATA;
        item.fType = theme.highContrast ? MFT_STRING : MFT_OWNERDRAW;
        item.fState = entry.checked ? MFS_CHECKED : MFS_UNCHECKED;
        item.wID = entry.command;
        item.dwTypeData = const_cast<wchar_t*>(entry.label);
        item.dwItemData = reinterpret_cast<ULONG_PTR>(entry.label);
        InsertMenuItemW(menu, GetMenuItemCount(menu), TRUE, &item);
    }
    const UINT command = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_NONOTIFY | TPM_RIGHTBUTTON,
        anchor.left, anchor.bottom, window, nullptr);
    DestroyMenu(menu);
    if (background) {
        DeleteObject(background);
    }
    return command;
}

bool MeasureMenu(const Theme& theme, int dpi, HFONT font, MEASUREITEMSTRUCT& item, HWND window)
{
    if (item.CtlType != ODT_MENU || !item.itemData || theme.highContrast) {
        return false;
    }
    const auto label = reinterpret_cast<const wchar_t*>(item.itemData);
    const HDC dc = GetDC(window);
    SIZE text{};
    if (dc) {
        const auto previous = font ? SelectObject(dc, font) : nullptr;
        GetTextExtentPoint32W(dc, label, lstrlenW(label), &text);
        if (previous) {
            SelectObject(dc, previous);
        }
        ReleaseDC(window, dc);
    }
    item.itemWidth = std::max<LONG>(MulDiv(150, dpi, 96), text.cx + MulDiv(50, dpi, 96));
    item.itemHeight = MulDiv(30, dpi, 96);
    return true;
}

bool DrawMenu(const Theme& theme, int dpi, HFONT font, const DRAWITEMSTRUCT& item)
{
    if (item.CtlType != ODT_MENU || !item.itemData || theme.highContrast) {
        return false;
    }
    const auto label = reinterpret_cast<const wchar_t*>(item.itemData);
    const bool active = (item.itemState & ODS_SELECTED) != 0;
    const int icon = MulDiv(14, dpi, 96);
    const int pad = MulDiv(10, dpi, 96);
    const auto oldFont = font ? SelectObject(item.hDC, font) : nullptr;
    RECT bounds = item.rcItem;
    Fill(item.hDC, bounds, active ? theme.hover : theme.bar);
    if (item.itemState & ODS_CHECKED) {
        Icon(item.hDC, bounds.left + pad, (bounds.top + bounds.bottom - icon) / 2,
            icon, Glyph::Tick, theme.accent);
    }
    bounds.left += pad * 2 + icon;
    bounds.right -= pad;
    Label(item.hDC, bounds, label, theme.text);
    if (oldFont) {
        SelectObject(item.hDC, oldFont);
    }
    return true;
}
}
