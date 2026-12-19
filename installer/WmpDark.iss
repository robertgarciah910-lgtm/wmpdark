; WmpDark installer for Inno Setup 6.
;
; Build it with tools\build-installer.ps1, which stages the payload, checks that no
; model file travels with it and passes the version numbers from WmpDark.csproj:
;
;   ISCC.exe /DAppVersion=1.0.0-beta.1 /DAppFileVersion=1.0.0.1 ...
;
; Rules this file keeps:
;   * all-users install by default: PrivilegesRequired=admin, {autopf}\WmpDark, which is
;     C:\Program Files\WmpDark on a 64-bit Windows. The folder page stays on, and
;     PrivilegesRequiredOverridesAllowed=dialog offers "for me only" for a user with no
;     administrator rights (that mode lands in %LOCALAPPDATA%\Programs\WmpDark).
;   * x64 only: ArchitecturesAllowed and InstallIn64BitMode are x64compatible, the same
;     platform the app is built for. Setup refuses a 32-bit Windows, so no 32-bit copy
;     of the app is ever installed.
;   * one fixed AppId, so an upgrade lands on the same install and the same uninstall entry;
;     an admin install refuses to add a second copy while a per-user entry exists in HKCU
;   * CloseApplications=yes lets the Restart Manager close the running app before files
;     are replaced; RestartApplications=no leaves it closed until the user opens it again
;   * the uninstaller refuses to run while the app holds its single-instance mutex, so it
;     never removes half an installation and leaves locked files behind
;   * no .gguf and no .onnx: the local model and the separator model are downloads
;   * controlled folder access: when Windows has it on, the setup adds {app}\WmpDark.exe to
;     the allow list (Add-MpPreference) and the uninstaller takes it out again
;     (Remove-MpPreference). Without that entry Windows refuses every tag write in Music.
;   * the uninstaller asks "¿Conservar biblioteca y ajustes?"; Yes is the default.
;   * a silent uninstall keeps the data unless the caller names the folder:
;     /DELETEAPPDATA="C:\path\profile". A bare /DELETEAPPDATA deletes nothing. The
;     dialog's No answer goes through the same DeleteDataFiles function.

#ifndef AppVersion
  #define AppVersion "1.0.0-beta.1"
#endif
#ifndef AppFileVersion
  #define AppFileVersion "1.0.0.1"
#endif
#ifndef Payload
  #define Payload "..\src\WmpDark\bin\x64\Release\net10.0-windows"
#endif
#ifndef OutputDir
  #define OutputDir "out"
#endif
#ifndef OutputBaseName
  #define OutputBaseName "WmpDark-Setup-" + AppVersion
#endif

[Setup]
; Fixed for the whole 1.x line: an upgrade must find this install, not make a second one.
AppId={{8E4C2D6A-5F1B-4C3E-9A7D-2B6F0C1E4A93}
AppName=WmpDark
AppVersion={#AppVersion}
AppVerName=WmpDark {#AppVersion}
AppPublisher=Roberto García Pacheco
DefaultDirName={autopf}\WmpDark
DefaultGroupName=WmpDark
DisableProgramGroupPage=yes
PrivilegesRequired=admin
PrivilegesRequiredOverridesAllowed=dialog
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
OutputDir={#OutputDir}
OutputBaseFilename={#OutputBaseName}
SetupIconFile=..\src\WmpDark\Assets\WmpDark.ico
UninstallDisplayIcon={app}\WmpDark.exe
UninstallDisplayName=WmpDark {#AppVersion}
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppFileVersion}
VersionInfoProductVersion={#AppFileVersion}
VersionInfoProductName=WmpDark
VersionInfoCompany=Roberto García Pacheco
VersionInfoDescription=WmpDark {#AppVersion} Setup
VersionInfoCopyright=© 2026 Roberto García Pacheco

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "es"; MessagesFile: "compiler:Languages\Spanish.isl"

[CustomMessages]
en.KeepDataNote=The uninstaller keeps the library and settings (library.json, settings.json). Downloaded models, stems and reels stay on disk. Music files are never touched.
en.AllUsersOverPerUserBlocked=WmpDark is already installed for this user only. Uninstall that copy before installing it for all users; otherwise Windows would keep two installations.
es.KeepDataNote=El desinstalador conserva la biblioteca y los ajustes (library.json, settings.json). Los modelos descargados, los stems y los reels se quedan en disco. Los archivos de música nunca se tocan.
es.AllUsersOverPerUserBlocked=WmpDark ya está instalado solo para este usuario. Desinstale esa copia antes de instalarlo para todos los usuarios; de lo contrario Windows conservaría dos instalaciones.
en.AppRunningBlocked=WmpDark is still running. Close WmpDark and run the uninstaller again; nothing was removed.
es.AppRunningBlocked=WmpDark sigue abierto. Cierre WmpDark y vuelva a ejecutar el desinstalador; no se borró nada.

[Files]
; The model files are never part of the normal product: the app downloads them on first use.
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Excludes: "*.pdb,*.gguf,*.onnx"
#ifdef IncludeAiModel
; AI variant: bundles the local GGUF model. Installed in {app}\models (read-only fallback).
Source: "{#ModelPath}"; DestDir: "{app}\models"; DestName: "{#ModelFileName}"; Flags: ignoreversion
#endif

[Icons]
Name: "{autoprograms}\WmpDark"; Filename: "{app}\WmpDark.exe"; WorkingDir: "{app}"

[Run]
; runasoriginaluser: the app is a normal user program, so it must not inherit the
; elevated token of the setup. Its profile stays in %LOCALAPPDATA%\WmpDark.
Filename: "{app}\WmpDark.exe"; Description: "{cm:LaunchProgram,WmpDark}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
// The app's own state files. Models, stems and reels are not in this list: they are
// downloads and renders that survive an uninstall.
function DataFiles: TArrayOfString;
begin
  SetArrayLength(Result, 11);
  Result[0] := 'library.json';
  Result[1] := 'settings.json';
  Result[2] := 'trackstats.json';
  Result[3] := 'leveling.json';
  Result[4] := 'collections.json';
  Result[5] := 'albumaudit.json';
  Result[6] := 'crash.log';
  Result[7] := 'transport.log';
  Result[8] := 'transport.old.log';
  Result[9] := 'discogs.token';
  Result[10] := 'ai_endpoint.key';
end;

function DataFolder: String;
var
  Custom: String;
begin
  // The app itself reads WMPDARK_PROFILE, so the uninstaller follows the same profile.
  Custom := GetEnv('WMPDARK_PROFILE');
  if Custom <> '' then
    Result := Custom
  else
    Result := ExpandConstant('{localappdata}\WmpDark');
end;

// Reads /NAME=value from the uninstaller command line. A bare /NAME gives ''.
function GetParamValue(const Name: String): String;
var
  I: Integer;
  Prefix, Value: String;
begin
  Result := '';
  Prefix := '/' + Name + '=';
  for I := 1 to ParamCount do
  begin
    Value := ParamStr(I);
    if CompareText(Copy(Value, 1, Length(Prefix)), Prefix) = 0 then
    begin
      Result := Copy(Value, Length(Prefix) + 1, Length(Value));
      Exit;
    end;
  end;
end;

// The one refusal that keeps the delete path safe: only an absolute folder counts.
function IsAbsolutePath(const Value: String): Boolean;
begin
  Result := (Length(Value) >= 3) and (Value[2] = ':') and
            ((Value[3] = '\') or (Value[3] = '/'));
end;

// A per-user install leaves its fixed-AppId uninstall entry under HKCU. A normal upgrade
// keeps that mode through UsePreviousPrivileges; only an all-users setup would otherwise
// add a second copy beside it (both HKCU and HKLM entries, two folders, two shortcuts).
function PerUserInstallPresent: Boolean;
var
  Key: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\' +
         '{8E4C2D6A-5F1B-4C3E-9A7D-2B6F0C1E4A93}_is1';
  Result := RegKeyExists(HKCU64, Key);
end;

function InitializeSetup(): Boolean;
begin
  if IsAdminInstallMode and PerUserInstallPresent then
  begin
    Log('A per-user WmpDark install exists in HKCU; refusing the all-users install');
    SuppressibleMsgBox(ExpandConstant('{cm:AllUsersOverPerUserBlocked}'),
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
  Result := True;
end;

// Inno's CloseApplications only covers Setup, not Uninstall. Refusing a running
// uninstall leaves the install and its files intact instead of leaving locked debris.
function InitializeUninstall(): Boolean;
begin
  if CheckForMutexes('Local\WmpDark.SingleInstance') then
  begin
    Log('WmpDark is still running; refusing the uninstall');
    SuppressibleMsgBox(ExpandConstant('{cm:AppRunningBlocked}'),
      mbError, MB_OK, IDOK);
    Result := False;
    Exit;
  end;
  Result := True;
end;

// --- controlled folder access ----------------------------------------------------
// Windows protects Music, Documents, Pictures, Videos and Desktop. A program it does not
// know cannot save tags there, and the only fix Microsoft supports is an entry in the
// allow list, which needs an administrator. Setup already is that administrator, so it
// adds the exe; the uninstaller takes the entry out again so no stale path stays behind.
// A machine with the protection off needs no entry, and the app offers the same button
// in Settings for a user who installs for himself only.

function ControlledFolderAccessOn: Boolean;
var
  Value: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM,
    'SOFTWARE\Microsoft\Windows Defender\Windows Defender Exploit Guard\Controlled Folder Access',
    'EnableControlledFolderAccess', Value) and (Value = 1);
end;

function FolderAccessScript: String;
begin
  Result :=
    'param([string]$Path, [switch]$Remove)' + #13#10 +
    'try {' + #13#10 +
    '  $list = @((Get-MpPreference -ErrorAction Stop).ControlledFolderAccessAllowedApplications)' + #13#10 +
    '  if ($Remove) {' + #13#10 +
    '    if ($list -contains $Path) {' + #13#10 +
    '      Remove-MpPreference -ControlledFolderAccessAllowedApplications $Path -ErrorAction Stop' + #13#10 +
    '    }' + #13#10 +
    '  } elseif ($list -notcontains $Path) {' + #13#10 +
    '    Add-MpPreference -ControlledFolderAccessAllowedApplications $Path -ErrorAction Stop' + #13#10 +
    '  }' + #13#10 +
    '  exit 0' + #13#10 +
    '} catch {' + #13#10 +
    '  exit 3' + #13#10 +
    '}' + #13#10;
end;

// Add the app to the allow list, or take it out when Remove is True. Both calls keep
// every other program's entry: Add and Remove append and delete one path, they never
// replace the list. A refused call is logged and never fails the setup or the uninstall.
procedure UpdateFolderAccess(const Exe: String; Remove: Boolean);
var
  Script, Args, Mode: String;
  Code: Integer;
begin
  if not Remove and not ControlledFolderAccessOn then
  begin
    Log('Controlled folder access is off: no allow entry is needed');
    Exit;
  end;

  Script := ExpandConstant('{tmp}\wmpdark-folder-access.ps1');
  if not SaveStringToFile(Script, FolderAccessScript, False) then
  begin
    Log('Controlled folder access: the helper script could not be written');
    Exit;
  end;

  Args := '-NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File "' + Script + '" "' + Exe + '"';
  if Remove then
  begin
    Args := Args + ' -Remove';
    Mode := 'remove';
  end
  else
    Mode := 'add';

  if Exec('powershell.exe', Args, '', SW_HIDE, ewWaitUntilTerminated, Code) then
    Log('Controlled folder access ' + Mode + ' ' + Exe + ': exit ' + IntToStr(Code))
  else
    Log('Controlled folder access: PowerShell could not be started');

  DeleteFile(Script);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    UpdateFolderAccess(ExpandConstant('{app}\WmpDark.exe'), False);
end;

// Both callers use this: the No answer of the dialog and the silent switch.
procedure DeleteDataFiles(const Folder: String);
var
  Names: TArrayOfString;
  I: Integer;
begin
  if not IsAbsolutePath(Folder) then
    Exit;
  Names := DataFiles;
  for I := 0 to GetArrayLength(Names) - 1 do
    DeleteFile(AddBackslash(Folder) + Names[I]);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Target: String;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  // The exe is about to go: its allow entry would point at nothing.
  UpdateFolderAccess(ExpandConstant('{app}\WmpDark.exe'), True);

  // Keep library/settings/models by default (no prompt, no clicks). Music files are
  // never touched. A caller can opt in to deleting the app's own data folder by
  // passing /DELETEAPPDATA=<absolute-profile-folder> (silent or interactive).
  Target := GetParamValue('DELETEAPPDATA');
  if Target <> '' then
    DeleteDataFiles(Target);
end;
