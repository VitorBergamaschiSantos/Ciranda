; Ciranda installer (Inno Setup 6). Built by build/package.ps1, which publishes the app first:
;   ISCC.exe /DArch=x64 /DAppVersion=1.0.0 installer\Ciranda.iss
; Per-user install (no administrator rights): %LOCALAPPDATA%\Programs\Ciranda.

#ifndef Arch
  #define Arch "x64"
#endif
#ifndef AppVersion
  #define AppVersion "1.0.0"
#endif
#define PublishDir "..\artifacts\publish\win-" + Arch
#define EnginesDir "..\engines"

[Setup]
AppId={{6C1F4B2E-8A7D-4C3B-9E51-7D2A0F9B3C64}
AppName=Ciranda
AppVersion={#AppVersion}
AppVerName=Ciranda {#AppVersion}
AppPublisher=Ciranda
VersionInfoVersion={#AppVersion}
DefaultDirName={autopf}\Ciranda
DefaultGroupName=Ciranda
DisableProgramGroupPage=yes
DisableDirPage=auto
PrivilegesRequired=lowest
#if Arch == "arm64"
; The bundled engines are x64: Windows 11 on ARM emulates them, Windows 10 on ARM cannot.
MinVersion=10.0.22000
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
MinVersion=10.0.19045
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif
OutputDir=..\artifacts\installer
OutputBaseFilename=Ciranda-Setup-{#AppVersion}-{#Arch}
SetupIconFile=..\src\Ciranda.App\Assets\ciranda.ico
UninstallDisplayIcon={app}\Ciranda.exe
UninstallDisplayName=Ciranda
Compression=lzma2/ultra64
SolidCompression=yes
LZMANumBlockThreads=4
; ~950 MB of input: compress in the 64-bit helper (islzma64.exe), the 32-bit compiler runs out of memory.
LZMAUseSeparateProcess=yes
WizardStyle=modern
AppMutex=CirandaRunning
CloseApplications=yes
RestartApplications=no
ShowLanguageDialog=auto

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
brazilianportuguese.StartWithWindows=Iniciar a Ciranda com o Windows (recomendado)
english.StartWithWindows=Start Ciranda with Windows (recommended)
brazilianportuguese.ContextMenu=Adicionar “Abrir na Ciranda” ao menu do botão direito do Explorer
english.ContextMenu=Add “Open in Ciranda” to the Explorer right-click menu
brazilianportuguese.OpenInCiranda=Abrir na Ciranda
english.OpenInCiranda=Open in Ciranda
brazilianportuguese.RemoveSettings=Remover também as configurações e os registros da Ciranda?%n%nEscolha “Não” para manter suas preferências caso instale de novo.
english.RemoveSettings=Also remove Ciranda's settings and logs?%n%nChoose “No” to keep your preferences in case you install it again.
brazilianportuguese.Integration=Integração com o Windows:
english.Integration=Windows integration:

[Tasks]
Name: "startup"; Description: "{cm:StartWithWindows}"; GroupDescription: "{cm:Integration}"
Name: "contextmenu"; Description: "{cm:ContextMenu}"; GroupDescription: "{cm:Integration}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Excludes: "*.pdb"; Flags: recursesubdirs ignoreversion
Source: "{#EnginesDir}\ffmpeg\*"; DestDir: "{app}\engines\ffmpeg"; Excludes: ".stamp"; Flags: recursesubdirs ignoreversion
Source: "{#EnginesDir}\pandoc\*"; DestDir: "{app}\engines\pandoc"; Excludes: ".stamp"; Flags: recursesubdirs ignoreversion
Source: "{#EnginesDir}\qpdf\*"; DestDir: "{app}\engines\qpdf"; Excludes: ".stamp"; Flags: recursesubdirs ignoreversion
Source: "{#EnginesDir}\engines.json"; DestDir: "{app}\engines"; Flags: ignoreversion
Source: "..\docs\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion isreadme

[Icons]
Name: "{autoprograms}\Ciranda"; Filename: "{app}\Ciranda.exe"
Name: "{autodesktop}\Ciranda"; Filename: "{app}\Ciranda.exe"; Tasks: desktopicon

[Registry]
; Start with Windows (the app's Settings write the same value).
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "Ciranda"; ValueData: """{app}\Ciranda.exe"" --startup"; Tasks: startup; Flags: uninsdeletevalue
; "Abrir na Ciranda" for files and folders (the app's Settings write the same keys).
Root: HKCU; Subkey: "Software\Classes\*\shell\Ciranda"; ValueType: string; ValueName: "MUIVerb"; ValueData: "{cm:OpenInCiranda}"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\*\shell\Ciranda"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Ciranda.exe"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\*\shell\Ciranda"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\*\shell\Ciranda\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Ciranda.exe"" --open ""%1"""; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Ciranda"; ValueType: string; ValueName: "MUIVerb"; ValueData: "{cm:OpenInCiranda}"; Tasks: contextmenu; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Ciranda"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Ciranda.exe"",0"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Ciranda"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Tasks: contextmenu
Root: HKCU; Subkey: "Software\Classes\Directory\shell\Ciranda\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Ciranda.exe"" --open ""%1"""; Tasks: contextmenu

[Run]
Filename: "{app}\Ciranda.exe"; Description: "{cm:LaunchProgram,Ciranda}"; Flags: nowait postinstall skipifsilent

[Code]
// Clean uninstall: whatever the app registered later from its Settings (start-up entry, context menu, toast
// identity) goes too, and the user decides whether settings and logs stay.
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
  begin
    RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Ciranda');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\*\shell\Ciranda');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\Directory\shell\Ciranda');
    RegDeleteKeyIncludingSubkeys(HKCU, 'Software\Classes\AppUserModelId\Ciranda.App');
  end;
  if CurUninstallStep = usPostUninstall then
  begin
    if (not UninstallSilent) and (MsgBox(CustomMessage('RemoveSettings'), mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES) then
    begin
      DelTree(ExpandConstant('{userappdata}\Ciranda'), True, True, True);
      DelTree(ExpandConstant('{localappdata}\Ciranda'), True, True, True);
    end;
  end;
end;
