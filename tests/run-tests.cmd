@echo off
rem Build and run automated tests (.NET Framework csc, no third-party libraries).
chcp 65001 >nul
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] csc.exe not found
  exit /b 1
)

if not exist "bin" mkdir "bin"
echo [tests] compiling...
"%CSC%" -nologo -target:exe -main:TestProgram -out:"bin\MusicPlayer.Tests.exe" ^
  -codepage:65001 ^
  -r:System.dll -r:System.Core.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:System.Xml.dll -r:System.Runtime.dll ^
  -r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.InteropServices.WindowsRuntime\v4.0_4.0.0.0__b03f5f7f11d50a3a\System.Runtime.InteropServices.WindowsRuntime.dll" ^
  -r:"%WINDIR%\Microsoft.NET\assembly\GAC_MSIL\System.Runtime.WindowsRuntime\v4.0_4.0.0.0__b77a5c561934e089\System.Runtime.WindowsRuntime.dll" ^
  -r:"%WINDIR%\System32\WinMetadata\Windows.Foundation.winmd" ^
  -r:"%WINDIR%\System32\WinMetadata\Windows.Media.winmd" ^
  -r:"%WINDIR%\System32\WinMetadata\Windows.Storage.winmd" ^
  ..\src\*.cs *.cs
if errorlevel 1 (
  echo [ERROR] test build failed
  exit /b 1
)

echo [tests] running...
"bin\MusicPlayer.Tests.exe"
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" (
  echo [ERROR] tests failed
  exit /b %RC%
)
echo [tests] all passed
endlocal
