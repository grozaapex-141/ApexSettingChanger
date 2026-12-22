@echo off
rem Windows 標準の .NET Framework 4 コンパイラで、この PC 上で exe を作ります（追加インストール不要）
rem 自分の PC で作った exe はダウンロード扱いにならないため、SmartScreen の警告が出ません
chcp 65001 >nul
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
"%CSC%" /nologo /target:winexe /codepage:65001 /optimize+ /win32manifest:src\app.manifest /win32icon:src\app.ico /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.IO.Compression.dll /out:ApexSettingChanger.exe src\Program.cs
if errorlevel 1 (echo ビルドに失敗しました) else (echo ApexSettingChanger.exe を作成しました)
pause