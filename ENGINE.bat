@echo off
setlocal
pushd "%~dp0"
dotnet run --project "Launcher\Launcher.csproj" -- --workspace "%~dp0." %*
set "launcher_exit=%errorlevel%"
popd
exit /b %launcher_exit%
