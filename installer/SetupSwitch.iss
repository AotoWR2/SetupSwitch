; Built with Inno Setup 7.1.1. Standard per-user packaging, no application automation.
#ifndef PayloadDir
  #define PayloadDir "..\artifacts\win-x64"
#endif
#ifndef InstallerOutput
  #define InstallerOutput "..\artifacts\installer"
#endif

[Setup]
AppId={{92445372-76F8-45D8-A127-9C6533926A1C}
AppName=SetupSwitch
AppVersion=0.1.0-preview
VersionInfoVersion=0.1.0.0
AppPublisher=SetupSwitch contributors
DefaultDirName={localappdata}\Programs\SetupSwitch
DisableDirPage=yes
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
WizardStyle=modern
LicenseFile=..\LICENSE
OutputDir={#InstallerOutput}
OutputBaseFilename=SetupSwitch-0.1.0-preview-win-x64-Setup
Compression=lzma2
SolidCompression=yes
UninstallDisplayIcon={app}\SetupSwitch.App.exe
AppMutex=Local\SetupSwitch.Installer.v1
CloseApplications=no
RestartApplications=no
SetupLogging=yes

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
Source: "{#PayloadDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#ifdef CompilerLicense
Source: "{#CompilerLicense}"; DestDir: "{app}\licenses"; DestName: "Inno-Setup-LICENSE.txt"; Flags: ignoreversion
#endif

[Icons]
Name: "{userprograms}\SetupSwitch"; Filename: "{app}\SetupSwitch.App.exe"; WorkingDir: "{app}"
Name: "{userdesktop}\SetupSwitch"; Filename: "{app}\SetupSwitch.App.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Messages]
SetupAppRunningError=SetupSwitch is running. Use Exit SetupSwitch from its window or tray menu and wait for cleanup to finish. Closing the window only hides it. Then click OK to continue, or Cancel to leave setup.
UninstallAppRunningError=SetupSwitch is running. Use Exit SetupSwitch from its window or tray menu and wait for cleanup to finish, then try uninstalling again.
FinishedLabel=SetupSwitch is installed. Open it from the Start menu. Windows startup is optional and can be enabled in the app's Settings. This preview still requires release acceptance testing.

[Code]
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    { Remove only the startup value pointing exactly to this installation. Preserve
      unknown commands and all user profiles/settings in LocalAppData\SetupSwitch. }
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SetupSwitch', Command) then
      if CompareText(Command, '"' + ExpandConstant('{app}\SetupSwitch.App.exe') + '" --startup') = 0 then
        if not RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'SetupSwitch') then
          Log('The owned startup entry could not be removed.');
  end;
end;
