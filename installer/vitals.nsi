Unicode true
!include "MUI2.nsh"
!include "x64.nsh"
!include "LogicLib.nsh"

!define APPNAME "Vitals"
!ifndef VERSION
  !define VERSION "1.0.0"
!endif
!define PUBLISHER "Vitals"
!define UNINSTKEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\Vitals"

Name "${APPNAME}"
OutFile "Vitals-Instalador-${VERSION}.exe"
InstallDir "$PROGRAMFILES64\Vitals"
InstallDirRegKey HKLM "Software\Vitals" "InstallDir"
RequestExecutionLevel admin
SetCompressor /SOLID lzma
BrandingText "Vitals ${VERSION}"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "Vitals"
VIAddVersionKey "FileDescription" "Instalador do Vitals"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "CompanyName" "${PUBLISHER}"
VIAddVersionKey "LegalCopyright" "Vitals"

!define MUI_ICON "vitals.ico"
!define MUI_UNICON "vitals.ico"
!define MUI_ABORTWARNING
!define MUI_FINISHPAGE_RUN
!define MUI_FINISHPAGE_RUN_FUNCTION LaunchVitals
!define MUI_FINISHPAGE_RUN_TEXT "Abrir o Vitals agora"

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "PortugueseBR"

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_ICONSTOP "O Vitals precisa do Windows 64 bits."
    Abort
  ${EndIf}
  SetRegView 64
FunctionEnd

; abre pelo explorer (como usuário normal); o próprio Vitals chama a tarefa agendada de administrador
Function LaunchVitals
  Exec '"$WINDIR\explorer.exe" "$INSTDIR\Vitals.exe"'
FunctionEnd

Function un.onInit
  SetRegView 64
FunctionEnd

Section "Vitals" SecMain
  SectionIn RO
  nsExec::Exec 'taskkill /F /IM Vitals.exe'
  Sleep 800

  InitPluginsDir   ; pasta temporária própria do instalador, com nome aleatório

  ; .NET 10 Desktop Runtime
  FindFirst $0 $1 "$PROGRAMFILES64\dotnet\shared\Microsoft.WindowsDesktop.App\10.*"
  FindClose $0
  ${If} $1 == ""
    DetailPrint "Baixando o .NET 10 Desktop Runtime da Microsoft (cerca de 55 MB)..."
    ; o arquivo só fica se tiver a assinatura válida da Microsoft (senão é apagado e não roda)
    nsExec::ExecToLog `powershell -NoProfile -ExecutionPolicy Bypass -Command "[Net.ServicePointManager]::SecurityProtocol=3072; $$ProgressPreference='SilentlyContinue'; $$f='$PLUGINSDIR\vitals-dotnet10.exe'; Invoke-WebRequest -UseBasicParsing -Uri 'https://aka.ms/dotnet/10.0/windowsdesktop-runtime-win-x64.exe' -OutFile $$f; $$s=Get-AuthenticodeSignature $$f; if ($$s.Status -ne 'Valid' -or $$s.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') { Write-Output ('assinatura recusada: ' + $$s.Status + ' ' + $$s.SignerCertificate.Subject); Remove-Item $$f -Force; exit 1 }"`
    Pop $2
    ${If} ${FileExists} "$PLUGINSDIR\vitals-dotnet10.exe"
      DetailPrint "Instalando o .NET 10 Desktop Runtime..."
      ExecWait '"$PLUGINSDIR\vitals-dotnet10.exe" /install /quiet /norestart' $3
      Delete "$PLUGINSDIR\vitals-dotnet10.exe"
    ${Else}
      MessageBox MB_ICONEXCLAMATION "Não consegui baixar o .NET 10 Desktop Runtime (ou o arquivo não tinha a assinatura da Microsoft). Verifique a internet ou instale manualmente em: https://dotnet.microsoft.com/download/dotnet/10.0 (opção .NET Desktop Runtime x64)."
    ${EndIf}
  ${EndIf}

  ; PawnIO: driver usado para ler a temperatura do processador e os fans da placa-mãe
  ClearErrors
  ReadRegStr $4 HKLM "Software\Microsoft\Windows\CurrentVersion\Uninstall\PawnIO" "DisplayVersion"
  ${If} ${Errors}
    DetailPrint "Baixando o driver PawnIO (temperatura do processador e fans)..."
    ; só roda com a assinatura válida do autor do PawnIO (namazso)
    nsExec::ExecToLog `powershell -NoProfile -ExecutionPolicy Bypass -Command "[Net.ServicePointManager]::SecurityProtocol=3072; $$ProgressPreference='SilentlyContinue'; $$f='$PLUGINSDIR\PawnIO_setup.exe'; Invoke-WebRequest -UseBasicParsing -Uri 'https://github.com/namazso/PawnIO.Setup/releases/latest/download/PawnIO_setup.exe' -OutFile $$f; $$s=Get-AuthenticodeSignature $$f; if ($$s.Status -ne 'Valid' -or $$s.SignerCertificate.Subject -notmatch 'namazso') { Write-Output ('assinatura recusada: ' + $$s.Status + ' ' + $$s.SignerCertificate.Subject); Remove-Item $$f -Force; exit 1 }"`
    Pop $2
    ${If} ${FileExists} "$PLUGINSDIR\PawnIO_setup.exe"
      DetailPrint "Instalando o driver PawnIO..."
      ExecWait '"$PLUGINSDIR\PawnIO_setup.exe" -install -silent' $3
      Delete "$PLUGINSDIR\PawnIO_setup.exe"
    ${Else}
      DetailPrint "Não consegui baixar o PawnIO. O Vitals funciona, mas sem a temperatura do processador e os fans."
    ${EndIf}
  ${EndIf}

  SetOutPath "$INSTDIR"
  File "..\publish\Vitals.exe"
  File "vitals.ico"
  File "vitals-task.ps1"
  WriteUninstaller "$INSTDIR\Desinstalar Vitals.exe"

  DetailPrint "Configurando o Vitals para abrir junto com o Windows..."
  nsExec::ExecToLog 'powershell -NoProfile -ExecutionPolicy Bypass -File "$INSTDIR\vitals-task.ps1" -Exe "$INSTDIR\Vitals.exe"'
  Pop $2

  SetShellVarContext all
  CreateShortcut "$SMPROGRAMS\Vitals.lnk" "$INSTDIR\Vitals.exe" "" "$INSTDIR\Vitals.exe" 0

  WriteRegStr HKLM "Software\Vitals" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayName" "Vitals"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKLM "${UNINSTKEY}" "Publisher" "${PUBLISHER}"
  WriteRegStr HKLM "${UNINSTKEY}" "DisplayIcon" "$INSTDIR\Vitals.exe"
  WriteRegStr HKLM "${UNINSTKEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTKEY}" "UninstallString" '"$INSTDIR\Desinstalar Vitals.exe"'
  WriteRegStr HKLM "${UNINSTKEY}" "QuietUninstallString" '"$INSTDIR\Desinstalar Vitals.exe" /S'
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTKEY}" "NoRepair" 1
  WriteRegStr HKLM "${UNINSTKEY}" "URLInfoAbout" "https://github.com/KevinCaldini/vitals"
  WriteRegDWORD HKLM "${UNINSTKEY}" "EstimatedSize" 6000

  ; atualização automática (modo silencioso): abre o Vitals de novo no final
  ${If} ${Silent}
    nsExec::Exec 'schtasks /run /tn "Vitals"'
    Pop $2
    ${If} $2 != 0
      Exec '"$INSTDIR\Vitals.exe" --startup'
    ${EndIf}
  ${EndIf}
SectionEnd

Section "Uninstall"
  nsExec::Exec 'taskkill /F /IM Vitals.exe'
  nsExec::Exec 'schtasks /delete /tn "Vitals" /f'
  Sleep 800
  SetShellVarContext all
  Delete "$SMPROGRAMS\Vitals.lnk"
  Delete "$INSTDIR\Vitals.exe"
  Delete "$INSTDIR\vitals.ico"
  Delete "$INSTDIR\vitals-task.ps1"
  Delete "$INSTDIR\Desinstalar Vitals.exe"
  RMDir "$INSTDIR"
  DeleteRegKey HKLM "${UNINSTKEY}"
  DeleteRegKey HKLM "Software\Vitals"
  SetShellVarContext current
  RMDir /r "$APPDATA\Vitals"
SectionEnd
