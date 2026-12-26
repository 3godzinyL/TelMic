; TelMic — mikrofon z telefonu. Skrypt Inno Setup 6.
; Budowanie: scripts\build-windows.ps1 (najpierw publikuje aplikację do ..\publish).

#define MyAppName "TelMic — mikrofon z telefonu"
#define MyAppVersion "1.0.0"
#define MyAppExeName "TelMic.exe"

[Setup]
AppId={{8E7B4A1C-3F2D-4E5B-9A6C-1A2B3C4D5E6F}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppPublisher=TelMic (projekt otwarty)
DefaultDirName={autopf}\TelMic
DefaultGroupName=TelMic
DisableProgramGroupPage=yes
LicenseFile=LICENSE.txt
OutputDir=..\output
OutputBaseFilename=TelMic-Setup-{#MyAppVersion}
Compression=lzma2/ultra64
SolidCompression=yes
PrivilegesRequired=admin
MinVersion=10.0.19041
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#MyAppExeName}

[Languages]
Name: "polish"; MessagesFile: "compiler:Languages\Polish.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Components]
Name: "app"; Description: "TelMic — aplikacja mikrofonu (zalecane)"; Types: full compact custom; Flags: fixed
Name: "vbcable"; Description: "Zainstaluj sterownik VB-CABLE firmy VB-Audio (jeśli plik jest dołączony — patrz README_PL)"; Types: full

[Files]
; Wynik publikacji self-contained (scripts\build-windows.ps1 → ..\publish)
Source: "..\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs; Components: app
; Opcjonalnie dołączony instalator VB-CABLE (scripts\fetch-vbcable.ps1). Bez pliku składnik po prostu nic nie robi.
Source: "vbcable\VBCABLE_Setup_x64.exe"; DestDir: "{tmp}"; Flags: onlyifexists deleteafterinstall; Components: vbcable

[Icons]
Name: "{group}\TelMic"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\TelMic"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
; Reguły zapory — tylko sieci prywatne (instalator działa jako administrator).
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TelMic — mikrofon sterowanie (TCP)"" dir=in action=allow protocol=TCP localport=52341 profile=private,domainauthenticated enable=yes"; Flags: runhidden waituntilterminated; Components: app; StatusMsg: "Dodaję regułę zapory (TCP)…"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TelMic — mikrofon dźwięk (UDP)"" dir=in action=allow protocol=UDP localport=52342 profile=private,domainauthenticated enable=yes"; Flags: runhidden waituntilterminated; Components: app; StatusMsg: "Dodaję regułę zapory (UDP)…"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TelMic — pobieranie APK (TCP)"" dir=in action=allow protocol=TCP localport=52343 profile=private,domainauthenticated enable=yes"; Flags: runhidden waituntilterminated; Components: app; StatusMsg: "Dodaję regułę zapory (APK)…"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""TelMic — mDNS (UDP)"" dir=in action=allow protocol=UDP localport=5353 profile=private,domainauthenticated enable=yes"; Flags: runhidden waituntilterminated; Components: app; StatusMsg: "Dodaję regułę zapory (mDNS)…"
; Sterownik VB-CABLE: uruchamiamy jego własny, podpisany instalator (widocznie) — tylko gdy plik dołączono.
Filename: "{tmp}\VBCABLE_Setup_x64.exe"; Parameters: "-i -s"; Flags: waituntilterminated; Components: vbcable; Check: VBCableAvailable; StatusMsg: "Instaluję sterownik VB-CABLE (VB-Audio)…"
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,TelMic — mikrofon z telefonu}"; Flags: nowait postinstall skipifsilent; Components: app

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TelMic — mikrofon sterowanie (TCP)"""; Flags: runhidden waituntilterminated; RunOnceId: "DelTcpRule"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TelMic — mikrofon dźwięk (UDP)"""; Flags: runhidden waituntilterminated; RunOnceId: "DelUdpRule"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TelMic — pobieranie APK (TCP)"""; Flags: runhidden waituntilterminated; RunOnceId: "DelApkRule"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""TelMic — mDNS (UDP)"""; Flags: runhidden waituntilterminated; RunOnceId: "DelMdnsRule"

[Code]
function VBCableAvailable: Boolean;
begin
  Result := FileExists(ExpandConstant('{tmp}\VBCABLE_Setup_x64.exe'));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if WizardIsComponentSelected('vbcable') and VBCableAvailable then
    begin
      MsgBox('Sterownik VB-CABLE (VB-Audio) został uruchomiony.' + #13#10#13#10 +
             'Po instalacji sterownika może być wymagany restart komputera. ' +
             'Urządzenia „CABLE Input” i „CABLE Output” pojawią się na liście urządzeń audio. ' +
             'Twój domyślny mikrofon i głośniki się nie zmienią.', mbInformation, MB_OK);
    end;
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  DataDir: String;
  Answer: Integer;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    DataDir := ExpandConstant('{localappdata}\TelMic');
    if DirExists(DataDir) then
    begin
      Answer := MsgBox('Usunąć także ustawienia TelMic, klucz parowania telefonu i certyfikat?' + #13#10#13#10 +
                       'Folder: ' + DataDir + #13#10#13#10 +
                       'Po usunięciu trzeba będzie sparować telefon od nowa.', mbConfirmation, MB_YESNO);
      if Answer = IDYES then
      begin
        DelTree(DataDir, True, True, True);
      end;
    end;
  end;
end;
