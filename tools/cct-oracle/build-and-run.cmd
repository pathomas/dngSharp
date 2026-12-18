@echo off
rem Builds the native CCT oracle with MSVC and prints native results. Run from the repo root.
rem Needs Visual Studio C++ tools; edit VCVARS if your install differs.
setlocal
set VCVARS=D:\Program Files\Microsoft Visual Studio\18\Community\VC\Auxiliary\Build\vcvars64.bat
call "%VCVARS%" >nul
pushd "%~dp0"
bash extract.sh
cl /nologo /EHsc /O2 driver.cpp /Fe:cct_native.exe || exit /b 1
cct_native.exe
popd
endlocal
