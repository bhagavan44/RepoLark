; The Windows installer, for one user and without an administrator. New-WindowsInstaller in Packages.ps1 compiles
; it and passes AppVersion, Architecture, Publish and FileList.
;
; Program files go in one fixed folder. RepoLark's data is in another, AppData\Local\RepoLark, and nothing here
; reads, writes or removes that or a repository.

#if Ver < EncodeVer(6, 3, 0)
  #error Inno Setup 6.3 or later is required.
#endif

#define Executable "RepoLark.Desktop.exe"
; Never change this: it is how a newer installer finds the version it replaces.
#define Id "D6C1E3B4-7E0B-4C55-9A54-2F6B0C8E5A17"
#define Folder "{localappdata}\Programs\RepoLark"

[Setup]
AppId={{{#Id}}
AppName=RepoLark
AppVersion={#AppVersion}
AppPublisher=RepoLark contributors
AppPublisherURL=https://github.com/bhagavan44/RepoLark
VersionInfoVersion={#AppVersion}
UninstallDisplayName=RepoLark
UninstallDisplayIcon={app}\{#Executable}
SetupIconFile=..\src\RepoLark.Desktop\Assets\RepoLark.ico
PrivilegesRequired=lowest
ArchitecturesAllowed={#Architecture}
ArchitecturesInstallIn64BitMode={#Architecture}
; The first Windows 10 that .NET 10 supports.
MinVersion=10.0.14393
DefaultDirName={#Folder}
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
; Setup looks for a running RepoLark itself, as this would close it without asking in a silent installation.
CloseApplications=no
SetupMutex=RepoLark-Setup-{#Id}
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[Messages]
ConfirmUninstall=Remove %1?%n%nYour repositories stay as they are. So do your settings and commit drafts, in the folder AppData\Local\RepoLark, in case you install it again.

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[Files]
; The list is first, so that whatever an interrupted installation leaves behind is in it.
Source: "{#FileList}"; DestDir: "{app}"; DestName: "program-files.txt"; Flags: ignoreversion
; Without ignoreversion, Setup would keep a file whose version is not lower, and mix two builds.
Source: "{#Publish}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs

[Icons]
Name: "{autoprograms}\RepoLark"; Filename: "{app}\{#Executable}"
Name: "{autodesktop}\RepoLark"; Filename: "{app}\{#Executable}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Executable}"; Description: "Start RepoLark"; Flags: nowait postinstall skipifsilent

[Code]
const
  Running = 'RepoLark is open. Finish what you are doing in it and close its windows, then try again.';

// Windows does not let anyone write to a program that is running, in this session or another.
function IsRunning: Boolean;
var
  Name: String;
begin
  Name := ExpandConstant('{app}\{#Executable}');
  Result := False;
  if FileExists(Name) then
    try
      TFileStream.Create(Name, fmOpenReadWrite or fmShareExclusive).Free;
    except
      Result := True;
    end;
end;

// False when it is still open and the user, or a silent run, gave up. RepoLark is never closed from here.
function WaitUntilClosed(Silent: Boolean): Boolean;
begin
  Result := not IsRunning;
  while not Result and not Silent do
  begin
    if SuppressibleMsgBox(Running, mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
      Exit;
    Result := not IsRunning;
  end;
end;

function IsOlder: Boolean;
var
  Installed: String;
  Current, This: Int64;
begin
  Result := RegQueryStringValue(HKEY_CURRENT_USER,
      'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#Id}}_is1', 'DisplayVersion', Installed)
    and StrToVersion(Installed, Current) and StrToVersion('{#AppVersion}', This)
    and (ComparePackedVersion(This, Current) < 0);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  // Files of an earlier version are removed from this folder, so it cannot be one that /DIR names.
  if CompareText(ExpandConstant('{app}'), ExpandConstant('{#Folder}')) <> 0 then
    Result := 'RepoLark is always installed in ' + ExpandConstant('{#Folder}') + '. Run Setup without /DIR.'
  else if IsOlder then
    Result := 'A newer RepoLark is installed. To go back to {#AppVersion}, uninstall that one first. ' +
      'Your repositories and settings stay, but {#AppVersion} may not be able to open settings the newer one saved.'
  else if not WaitUntilClosed(WizardSilent) then
    Result := Running;
end;

// Removes what the installed version had and this one does not. Only files that Setup itself listed are looked at.
procedure RemoveOldFiles;
var
  Old, New: TArrayOfString;
  Known: TStringList;
  Name, Directory: String;
  I: Integer;
begin
  if not LoadStringsFromFile(ExpandConstant('{app}\program-files.txt'), Old) then
    Exit;
  ExtractTemporaryFile('program-files.txt');
  if not LoadStringsFromFile(ExpandConstant('{tmp}\program-files.txt'), New) then
    RaiseException('Setup cannot read its list of files.');
  Known := TStringList.Create;
  try
    for I := 0 to GetArrayLength(New) - 1 do
      Known.Add(New[I]);
    for I := 0 to GetArrayLength(Old) - 1 do
    begin
      Name := Old[I];
      if (Name = '') or (Known.IndexOf(Name) >= 0) or (Pos('..', Name) > 0) or (Pos(':', Name) > 0) then
        Continue;
      Name := ExpandConstant('{app}\') + Name;
      if FileExists(Name) and not DeleteFile(Name) then
        RaiseException('Setup cannot remove ' + Name + '. Close the program that uses it and run Setup again.');
      // Fails, as it should, for a folder that still has something in it.
      Directory := ExtractFileDir(Name);
      while (CompareText(Directory, ExpandConstant('{app}')) <> 0) and RemoveDir(Directory) do
        Directory := ExtractFileDir(Directory);
    end;
  finally
    Known.Free;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
    RemoveOldFiles;
end;

function InitializeUninstall: Boolean;
begin
  Result := WaitUntilClosed(UninstallSilent);
end;
