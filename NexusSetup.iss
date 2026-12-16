#ifndef Payload
  #error Specify /DPayload=<published app directory>.
#endif
#define AppVersion "3.0.0"

[Setup]
AppId=NexusDNS.Nexus
AppName=Aven
AppVersion=3.0.0-beta.1
AppPublisher=Aven
DefaultDirName={localappdata}\Programs\Nexus DNS
DefaultGroupName=Aven
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19045
OutputBaseFilename=Aven-Setup-x64
Compression=lzma2
SolidCompression=yes
SetupIconFile=Split.ico
UninstallDisplayIcon={app}\Aven.Dns.exe
WizardStyle=modern dynamic
WizardImageFile=SplitWizard.png
WizardSmallImageFile=SplitMark.png
WizardImageStretch=yes
DisableWelcomePage=no
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Aven for Windows

[Messages]
WelcomeLabel1=Set up Aven 3.0 Beta 1
WelcomeLabel2=Choose Aven DNS for network tools or Aven Gaming to discover games, launch your library and practice in 3D.%n%nSetup installs Aven and its local runtime. Open the app when you're ready to configure DNS.
FinishedHeadingLabel=Aven is ready
FinishedLabel=Aven and its local runtime are installed.%n%nChoose a space to get started. Use Menu to switch between DNS and Gaming.

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"; GroupDescription: "Shortcuts"

[Files]
Source: "{#Payload}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[InstallDelete]
Type: files; Name: "{autoprograms}\Aven DNS.lnk"
Type: files; Name: "{autodesktop}\Aven DNS.lnk"; Tasks: desktopicon
Type: files; Name: "{app}\Nexus.Dns.exe"
Type: files; Name: "{autodesktop}\Nexus DNS.lnk"
Type: files; Name: "{autoprograms}\Nexus DNS.lnk"

[Icons]
Name: "{autoprograms}\Aven"; Filename: "{app}\Aven.Dns.exe"; WorkingDir: "{app}"
Name: "{autodesktop}\Aven"; Filename: "{app}\Aven.Dns.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Aven.Dns.exe"; Description: "Open Aven"; Flags: nowait postinstall skipifsilent unchecked

[Code]
var
  Explain: TWizardPage;

procedure AddLine(Top: Integer; S: String);
var
  Line: TNewStaticText;
begin
  Line := TNewStaticText.Create(Explain);
  Line.Parent := Explain.Surface;
  Line.Left := ScaleX(0);
  Line.Top := ScaleY(Top);
  Line.Width := Explain.SurfaceWidth;
  Line.AutoSize := False;
  Line.WordWrap := True;
  Line.Height := ScaleY(39);
  Line.Caption := S;
end;

procedure InitializeWizard;
begin
  Explain := CreateCustomPage(wpWelcome, 'Two spaces in one app',
    'Switch between Aven DNS and Aven Gaming with Menu.');
  AddLine(4, 'Aven Gaming lets you find games, launch installed titles and practice in the 3D trainer.');
  AddLine(53, 'Aven DNS compares DNS providers and monitors your connection. Installing Aven does not change DNS.');
  AddLine(102, 'Windows asks for administrator approval. Aven saves the original settings so you can restore them later.');
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  PreviousCommand: String;
begin
  if CurStep = ssPostInstall then
  begin
    if RegQueryStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Nexus DNS', PreviousCommand) then
    begin
      RegWriteStringValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Aven DNS',
        '"' + ExpandConstant('{app}\Aven.Dns.exe') + '"');
      RegDeleteValue(HKCU, 'Software\Microsoft\Windows\CurrentVersion\Run', 'Nexus DNS');
    end;
  end;
end;

function InitializeUninstall(): Boolean;
var
  Journal: TFindRec;
begin
  Result := True;
  if FindFirst(ExpandConstant('{localappdata}\Nexus DNS\recovery\*.json'), Journal) then
  begin
    FindClose(Journal);
    if not UninstallSilent then
      Result := MsgBox('A DNS recovery journal is present. Use Restore Original Settings in Aven before removing the app. Continue with uninstall anyway?', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES;
  end;
end;
