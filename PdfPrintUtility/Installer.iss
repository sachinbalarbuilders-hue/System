[Setup]
AppName=DocuFlow Studio
AppVersion=2.0
AppPublisher=Balar Builders
DefaultDirName={autopf}\PdfPrintUtility
DefaultGroupName=DocuFlow Studio
UninstallDisplayIcon={app}\PdfPrintUtility.exe
Compression=lzma2
SolidCompression=yes
OutputDir=Output
OutputBaseFilename=PdfPrintUtilitySetup
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
SetupIconFile=PdfPrintUtility\icon.ico

[Files]
Source: "PdfPrintUtility\bin\Release\net9.0-windows\win-x64\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "PdfPrintUtility\icon.ico"; DestDir: "{app}"; DestName: "DocuFlowStudio.ico"; Flags: ignoreversion

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[InstallDelete]
Type: files; Name: "{autodesktop}\PDF Print Utility Settings.lnk"
Type: files; Name: "{group}\PDF Print Utility Settings.lnk"
Type: files; Name: "{autoprograms}\PDF Print Utility\PDF Print Utility Settings.lnk"
Type: files; Name: "{autoprograms}\PDF Print Utility\Uninstall PDF Print Utility.lnk"
Type: dirifempty; Name: "{autoprograms}\PDF Print Utility"

[Icons]
Name: "{group}\DocuFlow Studio"; Filename: "{app}\PdfPrintUtility.exe"; IconFilename: "{app}\DocuFlowStudio.ico"
Name: "{group}\Uninstall DocuFlow Studio"; Filename: "{uninstallexe}"
Name: "{autodesktop}\DocuFlow Studio"; Filename: "{app}\PdfPrintUtility.exe"; IconFilename: "{app}\DocuFlowStudio.ico"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pdf\shell\PdfPrintUtility"; ValueType: string; ValueName: "MUIVerb"; ValueData: "Print All PDFs"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pdf\shell\PdfPrintUtility"; ValueType: string; ValueName: "MultiSelectModel"; ValueData: "Player"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\SystemFileAssociations\.pdf\shell\PdfPrintUtility\command"; ValueType: string; ValueName: ""; ValueData: """{app}\PdfPrintUtility.exe"" -print ""%1"""; Flags: uninsdeletekey

[Run]
Filename: "{app}\PdfPrintUtility.exe"; Description: "Launch DocuFlow Studio"; Flags: postinstall nowait skipifsilent runasoriginaluser