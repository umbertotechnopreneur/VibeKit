@echo off
rem File: LLM.cmd | Date: 2026-10-27 | Author: Umberto Giacobbi
rem Copyright (c) 2026 UmbertoGiacobbiDotBiz. All rights reserved.
rem Proprietary. No disclosure outside UmbertoGiacobbiDotBiz without an explicit agreement.
setlocal
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0LLM.ps1" %*
set "result=%errorlevel%"
if not "%result%"=="0" pause
exit /b %result%
