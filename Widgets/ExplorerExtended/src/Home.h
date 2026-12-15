#pragma once

#include <windows.h>

inline constexpr wchar_t HomeWindowClass[] = L"VibeWare.ExplorerExtended.Home";
inline constexpr UINT ProjectListChanged = WM_APP + 12;

int RunHome(HINSTANCE instance, int show);
void ShowProjectManager(HWND owner);
