AssetHub - project files
=====================================

Extract into:  C:\dev\AssetHub   (overwrite all)

FILES
  Form1.cs                    App code (screen, scan, send to JTKMS, once-a-day check)
  Form1.Designer.cs           Created by Visual Studio - do not edit
  Program.cs                  Starts the app - do not edit
  AssetHub.csproj     Project settings + VERSION (change version here only)
  AssetHub.ico        App + installer icon
  update_laptop_inventory.bat Laptop check script v8 (packed inside the exe)
  schedule_task.ps1           Creates the automatic scan task (used by installer)
  installer.iss               Inno Setup installer script
  build.bat                   Builds the exe + installer in one go

BUILD
  Double-click build.bat   (or in VS Code terminal:  .\build.bat )
  Result: installer\AssetHub_Setup_<version>.exe

NEW VERSION
  1. Change <Version> in AssetHub.csproj
  2. Run build.bat

TEST ONLY (no installer)
  dotnet run
