@echo off
title Cai dat Cap Ao J2534 Spy + Virtual ECU
net session >nul 2>&1
if %errorlevel% neq 0 (
    echo [LOI] Vui long chuot phai chon "Run as administrator"!
    pause
    exit /b 1
)

set "DLL_PATH=%~dp0ClonePCM_J2534Spy.dll"
if not exist "%DLL_PATH%" (
    echo [LOI] Khong tim thay file ClonePCM_J2534Spy.dll cung thu muc!
    pause
    exit /b 1
)

set "REG_KEY=HKLM\SOFTWARE\WOW6432Node\PassThruSupport.04.04\ClonePCM Spy J2534"
reg add "%REG_KEY%" /v "Name" /t REG_SZ /d "Scanmatik - SM2 USB (ClonePCM Spy)" /f >nul
reg add "%REG_KEY%" /v "Vendor" /t REG_SZ /d "ClonePCM Spy" /f >nul
reg add "%REG_KEY%" /v "FunctionLibrary" /t REG_SZ /d "%DLL_PATH%" /f >nul
reg add "%REG_KEY%" /v "CAN" /t REG_DWORD /d 1 /f >nul
reg add "%REG_KEY%" /v "ISO15765" /t REG_DWORD /d 1 /f >nul
reg add "%REG_KEY%" /v "ISO14230" /t REG_DWORD /d 1 /f >nul
reg add "%REG_KEY%" /v "ISO9141" /t REG_DWORD /d 1 /f >nul
reg add "%REG_KEY%" /v "J1850PWM" /t REG_DWORD /d 1 /f >nul
reg add "%REG_KEY%" /v "J1850VPW" /t REG_DWORD /d 1 /f >nul

if not exist "C:\ClonePCM_J2534_Log" mkdir "C:\ClonePCM_J2534_Log"

echo.
echo ========================================================
echo  DA CAI CAP AO J2534 SPY THANH CONG!
echo  Ten thiet bi trong PCMFlashPro/BoxSport:
echo    Scanmatik - SM2 USB (ClonePCM Spy)
echo  Log giao tiep va file flash se tu luu tai:
echo    C:\ClonePCM_J2534_Log\
echo ========================================================
pause
