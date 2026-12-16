#ifndef Payload
  #error Specify /DPayload=<published app directory>.
#endif
#define AppVersion "2.7.3"

[Setup]
AppId=NexusDNS.Nexus
AppName=Aven
AppVersion={#AppVersion}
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
WizardImageFile=Wizard.png
WizardSmallImageFile=BrandMark.png
WizardImageStretch=yes
DisableWelcomePage=no
CloseApplications=yes
RestartApplications=no
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Aven for Windows

[Messages]
WelcomeLabel1=Set up Aven
WelcomeLabel2=Test and compare complete IPv4 DNS pairs, then apply a verified pair from the Dashboard.%n%nSetup installs Aven and its local runtime. Open the app when you're ready to configure DNS.
FinishedHeadingLabel=Aven is ready
FinishedLabel=Aven and its local runtime are installed.%n%nOpen the Dashboard and select Optimize IPv4 to test a pair.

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
  Explain := CreateCustomPage(wpWelcome, 'How Optimize works',
    'A complete pass on both IPv4 servers is required before Aven applies a pair.');
  AddLine(4, 'Choose the filter to compare. The Dashboard explains what the provider blocks.');
  AddLine(53, 'Aven verifies the primary and secondary in two rounds, then ranks stable pairs using their slower round.');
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
