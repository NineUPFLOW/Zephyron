@echo off
rem Removes everything Zephyron leaves behind on this machine.
rem
rem The program itself installs nothing: it runs from the folder it was
rem unpacked into. But three things do outlive that folder, and deleting it
rem alone leaves them behind - which is exactly the kind of leftover people
rem discover months later and cannot attribute to anything.
rem
rem   the autostart task     survives in Task Scheduler and fails silently
rem   the WinDivert driver   stays registered as a system service
rem   the Defender exclusion stays, quietly unprotecting a folder that is gone
rem
rem ASCII only on purpose: cmd.exe reads batch files in the OEM code page,
rem and UTF-8 Cyrillic here breaks apart into bogus commands.
setlocal

set "ROOT=%~dp0"

echo.
echo   Zephyron - removal
echo   ============================================================
echo.
echo   This will remove:
echo     - the autostart task
echo     - the WinDivert driver service
echo     - the Defender exclusion for this folder
echo.
echo   Your settings in config\ are NOT touched. Delete this folder
echo   afterwards if you want them gone too.
echo.

net session >nul 2>&1
if errorlevel 1 (
    echo   Administrator rights are required: the autostart task and the
    echo   driver service are system-wide. Right-click this file and choose
    echo   "Run as administrator".
    echo.
    pause
    exit /b 1
)

set /p CONFIRM="  Continue? [y/N]: "
if /i not "%CONFIRM%"=="y" (
    echo   Cancelled. Nothing was changed.
    exit /b 0
)

echo.
echo   Stopping the engines...

rem Through the program's own stop, so the supervisor takes its children with
rem it. Killing the processes by name would leave the state file behind and
rem the next start would refuse, believing an instance is still running.
if exist "%ROOT%Zephyron.exe" "%ROOT%Zephyron.exe" --stop >nul 2>&1

taskkill /f /im winws2.exe >nul 2>&1
taskkill /f /im sing-box.exe >nul 2>&1

echo   Removing the autostart task...
schtasks /delete /tn "Zephyron" /f >nul 2>&1

rem Service names: WinDivert for a stock build, Monkey for the one Zapret
rem ships (Monkey64.sys). Measured 23.09: Monkey, not Monkey64 - the old line missed it.
echo   Removing the driver service...
sc stop WinDivert >nul 2>&1
sc delete WinDivert >nul 2>&1
sc stop Monkey >nul 2>&1
sc delete Monkey >nul 2>&1

rem Our block in hosts (pins), between the begin/end markers. Lines outside it
rem are not ours (Zapret GUI writes there too) and stay. A copy of the old file
rem is kept next to it. Audit 05.12: uninstall used to leave dead pins behind.
echo   Removing the program's entries from hosts...
powershell -NoProfile -Command "$h=Join-Path $env:SystemRoot 'System32\drivers\etc\hosts'; $t=[IO.File]::ReadAllLines($h); $o=New-Object System.Collections.Generic.List[string]; $in=$false; foreach($l in $t){ if($l.StartsWith('# >>> zephyron begin >>>')){ $in=$true; continue }; if($in -and $l.StartsWith('# <<< zephyron end <<<')){ $in=$false; continue }; if(-not $in){ $o.Add($l) } }; if($o.Count -ne $t.Length){ Copy-Item $h ($h + '.before-zephyron-uninstall') -Force; [IO.File]::WriteAllLines($h, $o) }" >nul 2>&1
ipconfig /flushdns >nul 2>&1

echo   Removing the Defender exclusion...
powershell -NoProfile -Command "Remove-MpPreference -ExclusionPath '%ROOT:~0,-1%' -ErrorAction SilentlyContinue" >nul 2>&1

rem The TUN adapter disappears with sing-box; its routes go with it. Nothing
rem to remove here, and trying would touch adapters we did not create.

echo.
echo   Done.
echo.
echo   What is left:
echo     - this folder, including your settings in config\
echo     - hosts entries this program never wrote (Zapret GUI writes
echo       there too); ours are removed, a copy of the old file is
echo       hosts.before-zephyron-uninstall
echo.
echo   Delete the folder to finish.
echo.
pause
