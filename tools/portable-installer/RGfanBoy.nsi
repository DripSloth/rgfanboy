Unicode true
!include "MUI2.nsh"
!include "WinVer.nsh"
!include "x64.nsh"

Name "RGfanboy ${RELEASE_VERSION}"
OutFile "${INSTALLER_PATH}"
InstallDir "$LOCALAPPDATA\Programs\RGfanboy\${RELEASE_VERSION}"
RequestExecutionLevel user
SetCompressor /SOLID lzma
SetCompressorDictSize 16
SetOverwrite off
ShowInstDetails show

VIProductVersion "${RELEASE_VERSION}.0"
VIAddVersionKey "ProductName" "RGfanboy"
VIAddVersionKey "ProductVersion" "${RELEASE_VERSION}"
VIAddVersionKey "FileVersion" "${RELEASE_VERSION}"
VIAddVersionKey "FileDescription" "RGfanboy portable setup"
VIAddVersionKey "LegalCopyright" "Copyright RGfanboy contributors"

!define MUI_ICON "${PUBLISH_DIR}\Assets\AppIcon.ico"
!define MUI_DIRECTORYPAGE_TEXT_TOP "Choose an empty folder for the portable app. You can move the entire folder after setup."
!define MUI_FINISHPAGE_TEXT "RGfanboy is ready. Open RGfanboy.exe from the folder you selected. Windows requests administrator access when you launch the app."
!define MUI_FINISHPAGE_SHOWREADME "$INSTDIR"
!define MUI_FINISHPAGE_SHOWREADME_TEXT "Open the RGfanboy folder"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_LANGUAGE "English"

Function .onInit
    ${IfNot} ${AtLeastWin11}
    ${OrIfNot} ${IsNativeAMD64}
        MessageBox MB_OK|MB_ICONSTOP "RGfanboy requires Windows 11 on an x64 PC." /SD IDOK
        SetErrorLevel 2
        Abort
    ${EndIf}
FunctionEnd

Section "RGfanboy"
    ClearErrors
    FindFirst $0 $1 "$INSTDIR\*"
    ${Unless} ${Errors}
        ${DoWhile} $1 != ""
            ${If} $1 != "."
            ${AndIf} $1 != ".."
                FindClose $0
                MessageBox MB_OK|MB_ICONSTOP "This folder contains files. Choose a new or empty folder for RGfanboy." /SD IDOK
                SetErrorLevel 2
                Abort
            ${EndIf}
            FindNext $0 $1
        ${Loop}
        FindClose $0
    ${EndUnless}

    ClearErrors
    SetOutPath "$INSTDIR"
    File /r "${PUBLISH_DIR}\*"
    ${If} ${Errors}
        SetErrorLevel 3
        MessageBox MB_OK|MB_ICONSTOP "RGfanboy could not be fully extracted. Check the destination and available disk space, then retry in an empty folder." /SD IDOK
        Abort
    ${EndIf}
SectionEnd
