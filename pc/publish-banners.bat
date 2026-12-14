@echo off
chcp 65001 >nul
REM Double-click this file after you change anything in the "banners" folder.
REM It uploads the changes to GitHub; the TV picks them up within ~10 minutes.
cd /d "%~dp0.."
git --version >nul 2>&1 || (echo Git is not installed. Install it from https://git-scm.com/download/win & pause & exit /b 1)
git pull --rebase --quiet
git add -A banners
git diff --cached --quiet && (echo No changes in the banners folder. & pause & exit /b 0)
git commit -m "Update banners %date% %time%" --quiet
git push --quiet && (echo. & echo Published! The TV will show the new banners within about 10 minutes.) || (echo. & echo Upload FAILED - check your internet / GitHub login.)
echo.
pause
