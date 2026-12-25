@echo off
title Go bo Cap Ao J2534 Spy
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo [LOI] Vui long chuot phai chon "Run as administrator"!
    pause
    exit /b 1
)

reg delete "HKLM\SOFTWARE\WOW6432Node\PassThruSupport.04.04\ClonePCM Spy J2534" /f >nul 2>&1
echo Da go bo cap ao ClonePCM Spy J2534 khoi Registry!
pause
