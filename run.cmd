@echo off
dotnet run -c Release --project "%~dp0src\MeshSignalMonitor" -- --data "%~dp0data" %* --device KBBM7257
