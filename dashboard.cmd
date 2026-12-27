@echo off
dotnet run -c Release --project "%~dp0src\MeshSignalMonitor.Web" -- --data "%~dp0data" %*
