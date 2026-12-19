@echo off
setlocal EnableExtensions EnableDelayedExpansion

cd /d "%~dp0"

:RENDERER_MENU
cls
echo.
echo ==========================================
echo                    ENGINE
echo ==========================================
echo.
echo  1. DirectX 12
echo  2. Vulkan
echo  3. DirectX 11
echo  0. Exit
echo.
set /p "RENDERER_CHOICE=Select rendering backend: "

if "%RENDERER_CHOICE%"=="0" exit /b 0
if "%RENDERER_CHOICE%"=="1" (
    set "BACKEND=dx12"
    set "RENDERER_NAME=DirectX 12"
) else if "%RENDERER_CHOICE%"=="2" (
    set "BACKEND=vulkan"
    set "RENDERER_NAME=Vulkan"
) else if "%RENDERER_CHOICE%"=="3" (
    set "BACKEND=dx11"
    set "RENDERER_NAME=DirectX 11"
) else (
    echo.
    echo Invalid selection.
    pause
    goto RENDERER_MENU
)

if not exist "Projects\" (
    echo.
    echo [ERROR] Folder "Projects" was not found.
    pause
    exit /b 1
)

set "COUNT=0"

cls
echo.
echo ==========================================
echo                    ENGINE
echo ==========================================
echo              Renderer: !RENDERER_NAME!
echo ==========================================
echo.

for /r "Projects" %%F in (*.project) do (
    set /a COUNT+=1
    set "PROJECT_PATH[!COUNT!]=%%~fF"
    echo  !COUNT!. %%~fF
)

if "!COUNT!"=="0" (
    echo No .project files were found in the Projects folder.
    pause
    exit /b 1
)

echo.
echo  0. Back
echo.
set /p "CHOICE=Select a project number: "

if "!CHOICE!"=="0" goto RENDERER_MENU

echo(!CHOICE!| findstr /r "^[1-9][0-9]*$" >nul
if errorlevel 1 (
    echo.
    echo Invalid selection.
    pause
    exit /b 1
)

if not defined PROJECT_PATH[!CHOICE!] (
    echo.
    echo No project with that number.
    pause
    exit /b 1
)

set "SELECTED_PROJECT=!PROJECT_PATH[%CHOICE%]!"

echo.
echo Renderer: !RENDERER_NAME!
echo Starting:
echo !SELECTED_PROJECT!
echo.

dotnet run --project "Samples\Editor" -- --editor --project "!SELECTED_PROJECT!" --backend !BACKEND!

echo.
pause
