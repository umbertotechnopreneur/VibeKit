#pragma once

#include <windows.h>
#include <span>
#include <string_view>

namespace ui {

struct Theme {
    COLORREF surface, bar, text, muted, line, hover, selected, accent;
    bool dark;
    bool highContrast;
};

enum class Glyph { Add, Remove, Sort, View, Down, Tick };

struct MenuEntry {
    UINT command;
    const wchar_t* label;
    bool checked = false;
};

Theme ReadTheme();
void ApplyFrame(HWND window, const Theme& theme);
void ApplyList(HWND list, const Theme& theme);
void AttachHeader(HWND list, const Theme& theme);
void Fill(HDC dc, RECT bounds, COLORREF color);
void Label(HDC dc, RECT bounds, std::wstring_view text, COLORREF color, UINT alignment = DT_LEFT);
void Rounded(HDC dc, RECT bounds, int radius, COLORREF color);
void Icon(HDC dc, int x, int y, int size, Glyph glyph, COLORREF color);
UINT Popup(HWND window, RECT anchor, std::span<const MenuEntry> entries, const Theme& theme);
bool MeasureMenu(const Theme& theme, int dpi, HFONT font, MEASUREITEMSTRUCT& item, HWND window);
bool DrawMenu(const Theme& theme, int dpi, HFONT font, const DRAWITEMSTRUCT& item);
UINT Dpi(HWND window);

}
