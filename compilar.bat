@echo off
rem Genera PrimeClicker.exe con el compilador de C# incluido en Windows
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /target:winexe /optimize+ /win32manifest:app.manifest /win32icon:PrimeClicker.ico /resource:PrimeClicker.ico,app.ico /resource:inicio.wav,inicio.wav /resource:easteregg.gif,easteregg.gif /resource:easteregg.wav,easteregg.wav /out:PrimeClicker.exe PrimeClicker.cs
