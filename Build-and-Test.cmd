@echo off
setlocal
cd /d "%~dp0" || exit /b 1
call "%~dp0Start.cmd" --self-test
if errorlevel 1 exit /b 1
for %%T in (--test-dashboard --test-motion --test-mcp --test-inspection --test-remote-focus --test-team) do (
  echo Running %%T ...
  start "" /wait "%~dp0FocusWidget.exe" %%T
  if errorlevel 1 (
    echo %%T FAILED.
    exit /b 1
  )
)
echo All built-in tests passed.
exit /b 0
