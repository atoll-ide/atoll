; The installer of Atoll IDE (Inno Setup 7). Built by tools/release.ps1:
;   ISCC.exe /DAppVersion=0.1.1 /DArch=x64 /DSourceDir=<publish folder> /DOutputDir=<folder> installer\atoll.iss
; For the current user by default (no administrator rights, %LOCALAPPDATA%\Programs\Atoll), or for all users.
; The user's settings and plugins (%APPDATA%\Atoll) are never touched, also not on uninstall.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif
#ifndef Arch
  #define Arch "x64"
#endif
#ifndef SourceDir
  #error Pass /DSourceDir=<the published user build>
#endif
#ifndef OutputDir
  #define OutputDir "."
#endif

[Setup]
AppId={{6B1F3C2E-7A4D-4E5B-9C61-2F8A0D5E7B43}
AppName=Atoll IDE
AppVersion={#AppVersion}
AppVerName=Atoll IDE {#AppVersion}
AppPublisher=Atoll IDE
AppPublisherURL=https://github.com/atoll-ide/atoll
AppSupportURL=https://github.com/atoll-ide/atoll/issues
AppUpdatesURL=https://github.com/atoll-ide/atoll/releases
DefaultDirName={autopf}\Atoll
DefaultGroupName=Atoll IDE
DisableProgramGroupPage=auto
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog
LicenseFile=..\LICENSE
SetupIconFile=..\src\Atoll.App\Assets\atoll.ico
UninstallDisplayIcon={app}\Atoll.exe
UninstallDisplayName=Atoll IDE
OutputDir={#OutputDir}
OutputBaseFilename=Atoll-{#AppVersion}-Setup-{#Arch}
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
ChangesEnvironment=yes
ChangesAssociations=yes
CloseApplications=yes
#if Arch == "arm64"
ArchitecturesAllowed=arm64
ArchitecturesInstallIn64BitMode=arm64
#else
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
#endif

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[CustomMessages]
english.OpenFile=Open in Atoll
russian.OpenFile=Открыть в Atoll
english.OpenFolder=Open Folder in Atoll
russian.OpenFolder=Открыть папку в Atoll
english.TaskContextFile=Add "Open in Atoll" to the context menu of files
russian.TaskContextFile=Добавить «Открыть в Atoll» в контекстное меню файлов
english.TaskContextFolder=Add "Open Folder in Atoll" to the context menu of folders
russian.TaskContextFolder=Добавить «Открыть папку в Atoll» в контекстное меню папок
english.TaskOpenWith=Add Atoll to "Open with" for code files
russian.TaskOpenWith=Добавить Atoll в «Открыть с помощью» для файлов кода
english.FileType=Code File
russian.FileType=Файл кода
english.TaskPath=Add Atoll to PATH (the "atoll" command in terminals; takes effect in new terminals)
russian.TaskPath=Добавить Atoll в PATH (команда «atoll» в терминале; работает в новых терминалах)
english.GroupOther=Other:
russian.GroupOther=Дополнительно:

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "contextfile"; Description: "{cm:TaskContextFile}"; GroupDescription: "{cm:GroupOther}"
Name: "contextfolder"; Description: "{cm:TaskContextFolder}"; GroupDescription: "{cm:GroupOther}"
Name: "openwith"; Description: "{cm:TaskOpenWith}"; GroupDescription: "{cm:GroupOther}"
Name: "addtopath"; Description: "{cm:TaskPath}"; GroupDescription: "{cm:GroupOther}"

[Files]
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "atoll.cmd"; DestDir: "{app}\bin"; Flags: ignoreversion
Source: "atoll"; DestDir: "{app}\bin"; Flags: ignoreversion

[InstallDelete]
; Files of the previous version that are gone in this one (an update installs over the old folder).
Type: filesandordirs; Name: "{app}\plugins"

[Icons]
Name: "{group}\Atoll IDE"; Filename: "{app}\Atoll.exe"
Name: "{autodesktop}\Atoll IDE"; Filename: "{app}\Atoll.exe"; Tasks: desktopicon

[Registry]
; Right click on a file.
Root: HKA; Subkey: "Software\Classes\*\shell\Atoll"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenFile}"; Tasks: contextfile; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\*\shell\Atoll"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Atoll.exe"""; Tasks: contextfile
Root: HKA; Subkey: "Software\Classes\*\shell\Atoll\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Atoll.exe"" ""%1"""; Tasks: contextfile
; Right click on a folder, and on the empty space inside a folder.
Root: HKA; Subkey: "Software\Classes\Directory\shell\Atoll"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenFolder}"; Tasks: contextfolder; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\shell\Atoll"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Atoll.exe"""; Tasks: contextfolder
Root: HKA; Subkey: "Software\Classes\Directory\shell\Atoll\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Atoll.exe"" ""%1"""; Tasks: contextfolder
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\Atoll"; ValueType: string; ValueName: ""; ValueData: "{cm:OpenFolder}"; Tasks: contextfolder; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\Atoll"; ValueType: string; ValueName: "Icon"; ValueData: """{app}\Atoll.exe"""; Tasks: contextfolder
Root: HKA; Subkey: "Software\Classes\Directory\Background\shell\Atoll\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Atoll.exe"" ""%V"""; Tasks: contextfolder
; "Open with": the application and the types it is offered for. It does not become the default program.
Root: HKA; Subkey: "Software\Classes\Applications\Atoll.exe"; ValueType: string; ValueName: "FriendlyAppName"; ValueData: "Atoll IDE"; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Applications\Atoll.exe\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\Atoll.exe"",0"
Root: HKA; Subkey: "Software\Classes\Applications\Atoll.exe\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Atoll.exe"" ""%1"""
; The submenu "Open with" of Explorer is built from OpenWithProgids; SupportedTypes alone only puts Atoll into the full list behind it.
Root: HKA; Subkey: "Software\Classes\Atoll.File"; ValueType: string; ValueName: ""; ValueData: "{cm:FileType}"; Tasks: openwith; Flags: uninsdeletekey
Root: HKA; Subkey: "Software\Classes\Atoll.File\DefaultIcon"; ValueType: string; ValueName: ""; ValueData: """{app}\Atoll.exe"",0"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Atoll.File\Application"; ValueType: string; ValueName: "ApplicationName"; ValueData: "Atoll IDE"; Tasks: openwith
Root: HKA; Subkey: "Software\Classes\Atoll.File\shell\open\command"; ValueType: string; ValueName: ""; ValueData: """{app}\Atoll.exe"" ""%1"""; Tasks: openwith
#define OpenWith(ext) "Root: HKA; Subkey: ""Software\Classes\Applications\Atoll.exe\SupportedTypes""; ValueType: string; ValueName: """ + ext + """; ValueData: """"; Tasks: openwith" + NewLine + \
  "Root: HKA; Subkey: ""Software\Classes\" + ext + "\OpenWithProgids""; ValueType: string; ValueName: ""Atoll.File""; ValueData: """"; Tasks: openwith; Flags: uninsdeletevalue"
#emit OpenWith(".txt")
#emit OpenWith(".md")
#emit OpenWith(".json")
#emit OpenWith(".jsonc")
#emit OpenWith(".yaml")
#emit OpenWith(".yml")
#emit OpenWith(".toml")
#emit OpenWith(".xml")
#emit OpenWith(".csv")
#emit OpenWith(".log")
#emit OpenWith(".ini")
#emit OpenWith(".cfg")
#emit OpenWith(".env")
#emit OpenWith(".cs")
#emit OpenWith(".csproj")
#emit OpenWith(".sln")
#emit OpenWith(".slnx")
#emit OpenWith(".props")
#emit OpenWith(".targets")
#emit OpenWith(".axaml")
#emit OpenWith(".xaml")
#emit OpenWith(".c")
#emit OpenWith(".h")
#emit OpenWith(".cpp")
#emit OpenWith(".hpp")
#emit OpenWith(".cc")
#emit OpenWith(".py")
#emit OpenWith(".js")
#emit OpenWith(".mjs")
#emit OpenWith(".cjs")
#emit OpenWith(".ts")
#emit OpenWith(".tsx")
#emit OpenWith(".jsx")
#emit OpenWith(".html")
#emit OpenWith(".htm")
#emit OpenWith(".css")
#emit OpenWith(".scss")
#emit OpenWith(".less")
#emit OpenWith(".php")
#emit OpenWith(".ps1")
#emit OpenWith(".psm1")
#emit OpenWith(".sh")
#emit OpenWith(".bat")
#emit OpenWith(".cmd")
#emit OpenWith(".sql")
#emit OpenWith(".hlsl")
#emit OpenWith(".glsl")
#emit OpenWith(".shader")
#emit OpenWith(".wgsl")
; PATH: the bin folder with the "atoll" command (atoll.cmd for cmd/PowerShell, atoll for Git Bash).
Root: HKCU; Subkey: "Environment"; ValueType: expandsz; ValueName: "Path"; ValueData: "{olddata};{app}\bin"; Tasks: addtopath; Check: not IsAdminInstallMode and NeedsAddPath(ExpandConstant('{app}\bin'))
Root: HKLM; Subkey: "SYSTEM\CurrentControlSet\Control\Session Manager\Environment"; ValueType: expandsz; ValueName: "Path"; ValueData: "{olddata};{app}\bin"; Tasks: addtopath; Check: IsAdminInstallMode and NeedsAddPath(ExpandConstant('{app}\bin'))

[Run]
Filename: "{app}\Atoll.exe"; Description: "{cm:LaunchProgram,Atoll IDE}"; Flags: nowait postinstall skipifsilent

[Code]
function PathKey(var Root: Integer; var Key: String): Boolean;
begin
  if IsAdminInstallMode then
  begin
    Root := HKEY_LOCAL_MACHINE;
    Key := 'SYSTEM\CurrentControlSet\Control\Session Manager\Environment';
  end
  else
  begin
    Root := HKEY_CURRENT_USER;
    Key := 'Environment';
  end;
  Result := True;
end;

function NeedsAddPath(Dir: String): Boolean;
var
  Root: Integer;
  Key, Path: String;
begin
  PathKey(Root, Key);
  if not RegQueryStringValue(Root, Key, 'Path', Path) then
    Result := True
  else
    Result := Pos(';' + Uppercase(Dir) + ';', ';' + Uppercase(Path) + ';') = 0;
end;

procedure RemoveFromPath(Dir: String);
var
  Root: Integer;
  Key, Path: String;
  P: Integer;
begin
  PathKey(Root, Key);
  if not RegQueryStringValue(Root, Key, 'Path', Path) then
    exit;
  Path := ';' + Path + ';';
  P := Pos(';' + Uppercase(Dir) + ';', Uppercase(Path));
  if P = 0 then
    exit;
  Delete(Path, P, Length(Dir) + 1);
  Path := Copy(Path, 2, Length(Path) - 2);
  RegWriteExpandStringValue(Root, Key, 'Path', Path);
end;

{ An update from inside the IDE (/RELAUNCH=<Atoll.exe>): the IDE is started again however the setup ends, as the
  user who started it and not as administrator. }
procedure DeinitializeSetup();
var
  Relaunch: String;
  Code: Integer;
begin
  Relaunch := ExpandConstant('{param:relaunch|}');
  if (Relaunch <> '') and FileExists(Relaunch) then
    ExecAsOriginalUser(Relaunch, '', ExtractFileDir(Relaunch), SW_SHOWNORMAL, ewNoWait, Code);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
    RemoveFromPath(ExpandConstant('{app}\bin'));
end;
