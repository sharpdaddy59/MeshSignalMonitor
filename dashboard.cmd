@echo off
rem Builds the dashboard and starts it in its own window. With --no-window it stays in this console.
setlocal
set "project=%~dp0src\MeshSignalMonitor.Web"
set "app=%project%\bin\app\MeshSignalMonitor.Dashboard.exe"

echo %* | find /i "--no-window" >nul && (
    dotnet run -c Release --project "%project%" -- --data "%~dp0data" %*
    exit /b
)

rem While it is running its files can't be replaced, and starting it again only shows its window.
if exist "%app%" tasklist /fi "imagename eq MeshSignalMonitor.Dashboard.exe" | find /i "MeshSignalMonitor.Dashboard.exe" >nul && goto start

dotnet build "%project%" -c Release -o "%project%\bin\app" --nologo -v quiet
if errorlevel 1 (
    pause
    exit /b 1
)

:start
start "" "%app%" --data "%~dp0data" %*
