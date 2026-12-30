@echo off
net session >nul 2>&1
if errorlevel 1 (
    echo Bitte mit der rechten Maustaste anklicken und "Als Administrator ausfuehren" waehlen.
    pause
    exit /b 1
)
sc stop Flugzeit >nul 2>&1
timeout /t 8 /nobreak >nul
sc delete Flugzeit
netsh advfirewall firewall delete rule name="Drohnen Flugzeit Kalkulation" >nul 2>&1
echo Der Dienst ist entfernt. Die Daten im Ordner "daten" bleiben.
pause
