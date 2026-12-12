#ifndef AppVersion
  #define AppVersion "1.0.30.0"
#endif
#ifndef PublishDir
  #error PublishDir must point to the self-contained Windows x64 publish folder
#endif
#ifndef OutputDir
  #define OutputDir "output"
#endif

[Setup]
AppId={{E2E1796A-588B-4FBD-9F34-1D8FCE536C34}
AppName=Win115
AppVersion={#AppVersion}
AppPublisher=Win115
AppPublisherURL=https://github.com/yagay/Win115
AppSupportURL=https://github.com/yagay/Win115/issues
DefaultDirName={localappdata}\Programs\Win115
DefaultGroupName=Win115
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir={#OutputDir}
OutputBaseFilename=Win115-Setup-x64
SetupIconFile=..\Win115\Assets\favicon.ico
UninstallDisplayIcon={app}\Win115.exe
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
CloseApplications=yes
RestartApplications=no
UsePreviousAppDir=yes

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Win115"; Filename: "{app}\Win115.exe"; WorkingDir: "{app}"
Name: "{group}\{cm:UninstallProgram,Win115}"; Filename: "{uninstallexe}"
Name: "{autodesktop}\Win115"; Filename: "{app}\Win115.exe"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\Win115.exe"; Description: "{cm:LaunchProgram,Win115}"; WorkingDir: "{app}"; Flags: nowait postinstall skipifsilent
