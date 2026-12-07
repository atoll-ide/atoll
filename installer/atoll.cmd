@echo off
rem The "atoll" command for cmd and PowerShell: opens files and folders in Atoll IDE ("atoll ." - this folder).
rem "start" does not wait for the window, so the terminal is free at once.
start "" "%~dp0..\Atoll.exe" %*
