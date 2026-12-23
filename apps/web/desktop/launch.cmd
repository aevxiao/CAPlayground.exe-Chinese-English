@echo off
cd /d "%~dp0app"
"%~dp0node.exe" "server.js" >> "%~dp0server.log" 2>> "%~dp0server.err.log"
