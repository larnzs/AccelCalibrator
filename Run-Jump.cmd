@echo off
call "%~dp0Run-Synchronous.cmd" --jump
exit /b %errorlevel%
