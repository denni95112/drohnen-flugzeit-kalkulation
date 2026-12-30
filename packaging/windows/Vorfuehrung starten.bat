@echo off
rem Erfundene Fluege zum Ueben und Zeigen, mit eigener Datenbank und ohne Verbindung zu UAV-BOS
cd /d "%~dp0"
start "" http://localhost:5081
Flugzeit.exe --demo --urls=http://*:5081
pause
