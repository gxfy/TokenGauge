; TokenGauge Windows x64 用户级安装脚本（独立实现，NSIS 3 Unicode MUI2）
Unicode true
SetCompressor /SOLID lzma
RequestExecutionLevel user
ManifestDPIAware true
ManifestSupportedOS all

!ifndef APP_VERSION
  !error "必须通过 /DAPP_VERSION=<version> 指定版本号。"
!endif
!ifndef APP_VI_VERSION
  !define APP_VI_VERSION "${APP_VERSION}.0"
!endif
!ifndef SOURCE_DIR
  !error "必须通过 /DSOURCE_DIR=<dir> 指定待打包目录。"
!endif
!ifndef ICON_FILE
  !error "必须通过 /DICON_FILE=<path> 指定应用图标。"
!endif
!ifndef OUTPUT_FILE
  !error "必须通过 /DOUTPUT_FILE=<path> 指定输出安装包路径。"
!endif

!define APP_NAME "TokenGauge"
!define APP_PUBLISHER "TokenGauge"
!define APP_EXE "TokenGauge.exe"
!define APP_REG_KEY "Software\TokenGauge"
!define UNINSTALL_REG_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\TokenGauge"
!define AUTOSTART_REG_KEY "Software\Microsoft\Windows\CurrentVersion\Run"
!define PROFILE_MUTEX "Local\TokenGauge.Profile"

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "x64.nsh"
!include "FileFunc.nsh"

Name "${APP_NAME} ${APP_VERSION}"
OutFile "${OUTPUT_FILE}"
InstallDir "$LOCALAPPDATA\Programs\${APP_NAME}"
InstallDirRegKey HKCU "${APP_REG_KEY}" "InstallDir"
BrandingText "${APP_NAME} ${APP_VERSION}"
ShowInstDetails show
ShowUninstDetails show

!define MUI_ICON "${ICON_FILE}"
!define MUI_UNICON "${ICON_FILE}"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TITLE "欢迎安装 ${APP_NAME} ${APP_VERSION}"
!define MUI_WELCOMEPAGE_TEXT "本向导将在当前 Windows 用户下安装或覆盖更新 ${APP_NAME}（无需管理员权限）。$\r$\n$\r$\n覆盖更新会自动保留本机配置、登录状态、AI Key 与每日领取记录。$\r$\n$\r$\n点击「下一步」继续。"
!define MUI_DIRECTORYPAGE_TEXT_TOP "请选择 ${APP_NAME} 的安装目录。推荐使用默认的用户目录，升级时将自动沿用上次安装位置。"
!define MUI_FINISHPAGE_TITLE "${APP_NAME} ${APP_VERSION} 安装完成"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "立即启动 ${APP_NAME}"

!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_CUSTOMFUNCTION_PRE SkipPortableDirectoryPage
!define MUI_PAGE_CUSTOMFUNCTION_LEAVE VerifyInstallDirectory
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES

!insertmacro MUI_LANGUAGE "SimpChinese"

VIProductVersion "${APP_VI_VERSION}"
VIFileVersion "${APP_VI_VERSION}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "ProductName" "${APP_NAME}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "FileDescription" "${APP_NAME} Windows x64 安装程序"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "FileVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "ProductVersion" "${APP_VERSION}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "CompanyName" "${APP_PUBLISHER}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "LegalCopyright" "${APP_PUBLISHER}"
VIAddVersionKey /LANG=${LANG_SIMPCHINESE} "OriginalFilename" "${APP_NAME}-${APP_VERSION}-windows-x64-setup.exe"

Var IsUpgrade
Var HadDesktopShortcut
Var IsPortable
Var StagedExecutable

Function .onInit
  ${IfNot} ${RunningX64}
    MessageBox MB_OK|MB_ICONSTOP "${APP_NAME} 仅支持 64 位 Windows（x64）系统。" /SD IDOK
    Abort
  ${EndIf}

  StrCpy $IsPortable "0"
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/PORTABLE=" $1
  ${IfNot} ${Errors}
  ${AndIf} $1 == "1"
    ${IfNot} ${FileExists} "$INSTDIR\${APP_EXE}"
      MessageBox MB_OK|MB_ICONSTOP "未在当前目录找到便携版 TokenGauge。" /SD IDOK
      SetErrorLevel 2
      Abort
    ${EndIf}
    StrCpy $IsPortable "1"
    Return
  ${EndIf}

  StrCpy $IsUpgrade "0"
  ReadRegStr $0 HKCU "${APP_REG_KEY}" "InstallDir"
  ${If} $0 != ""
    StrCpy $IsUpgrade "1"
  ${ElseIf} ${FileExists} "$INSTDIR\${APP_EXE}"
    StrCpy $IsUpgrade "1"
  ${EndIf}

  StrCpy $HadDesktopShortcut "0"
  ${If} ${FileExists} "$DESKTOP\${APP_NAME}.lnk"
    StrCpy $HadDesktopShortcut "1"
  ${EndIf}
FunctionEnd

Function SkipPortableDirectoryPage
  ${If} $IsPortable == "1"
    Abort
  ${EndIf}
FunctionEnd

Function VerifyInstallDirectory
  Push $0
  Push $1
  Push $2

  ; 检测是否误选 Program Files / Program Files (x86) 且当前并非管理员权限
  StrLen $1 "$PROGRAMFILES"
  StrCpy $2 "$INSTDIR" $1
  StrCmp $2 "$PROGRAMFILES" check_admin 0

  StrLen $1 "$PROGRAMFILES64"
  StrCpy $2 "$INSTDIR" $1
  StrCmp $2 "$PROGRAMFILES64" check_admin done_dir_check

check_admin:
  UserInfo::GetAccountType
  Pop $0
  StrCmp $0 "Admin" done_dir_check 0
  MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 \
    "当前安装程序以普通用户权限运行，直接安装到 Program Files 目录可能因权限不足导致写入失败。$\r$\n$\r$\n建议使用默认用户目录（$LOCALAPPDATA\Programs\${APP_NAME}）。是否仍要继续使用当前目录？" \
    /SD IDNO IDYES done_dir_check
  Pop $2
  Pop $1
  Pop $0
  Abort

done_dir_check:
  Pop $2
  Pop $1
  Pop $0
FunctionEnd

; 轮询单实例互斥锁等待旧版优雅退出，不强杀主程序进程
Function WaitForTokenGaugeExit
  Push $0
  Push $1

retry_mutex_wait:
  StrCpy $1 0
mutex_loop:
  System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "${PROFILE_MUTEX}") p .r0'
  ${If} $0 == 0
    ; 互斥锁已释放，缓冲 600ms 等待主进程彻底结束并释放 EXE 文件句柄
    ${If} $1 > 0
      Sleep 600
    ${EndIf}
    Goto done_wait
  ${EndIf}

  System::Call 'kernel32::CloseHandle(p r0)'
  ${If} $1 == 0
    DetailPrint "正在等待正在运行的 ${APP_NAME} 优雅退出..."
  ${EndIf}
  IntOp $1 $1 + 1
  ${If} $1 <= 30
    Sleep 500
    Goto mutex_loop
  ${EndIf}

  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION \
    "检测到 ${APP_NAME} 仍在运行。请先从任务栏托盘菜单选择「退出 ${APP_NAME}」，再点击「重试」。" \
    /SD IDCANCEL IDRETRY retry_mutex_wait
  Pop $1
  Pop $0
  Abort

done_wait:
  Pop $1
  Pop $0
FunctionEnd

; 如果用户此前自行在 HKCU\...\Run 配置了 TokenGauge 自启动，升级/换目录时同步更新路径，不擅自新增自启动
Function MigrateExistingAutostart
  Push $0
  Push $1
  Push $2
  Push $3
  Push $4

  ReadRegStr $0 HKCU "${AUTOSTART_REG_KEY}" "${APP_NAME}"
  ${If} $0 == ""
    Goto done_migrate
  ${EndIf}

  ; 只迁移原安装目录中程序的启动项，保留可执行文件后的所有参数。
  ReadRegStr $1 HKCU "${APP_REG_KEY}" "InstallDir"
  ${If} $1 == ""
  ${OrIf} $1 == $INSTDIR
    Goto done_migrate
  ${EndIf}

  StrCpy $2 0
autostart_skip_spaces:
  StrCpy $3 $0 1 $2
  ${If} $3 == " "
  ${OrIf} $3 == "$\t"
    IntOp $2 $2 + 1
    Goto autostart_skip_spaces
  ${EndIf}
  StrCpy $0 $0 "" $2
  StrCpy $4 0
  ${If} $3 == '"'
    StrCpy $4 1
    StrCpy $0 $0 "" 1
  ${EndIf}

  StrCpy $2 0
autostart_find_end:
  StrCpy $3 $0 1 $2
  ${If} $4 == 1
    StrCmp $3 '"' autostart_found_end
    StrCmp $3 "" done_migrate
  ${Else}
    StrCmp $3 " " autostart_found_end
    StrCmp $3 "$\t" autostart_found_end
    StrCmp $3 "" autostart_found_end
  ${EndIf}
  IntOp $2 $2 + 1
  Goto autostart_find_end

autostart_found_end:
  StrCpy $3 $0 $2
  StrCmp $3 "$1\${APP_EXE}" 0 done_migrate
  IntOp $2 $2 + $4
  StrCpy $3 $0 "" $2
  StrCpy $4 $3 1
  ${If} $4 == ""
  ${OrIf} $4 == " "
  ${OrIf} $4 == "$\t"
    WriteRegStr HKCU "${AUTOSTART_REG_KEY}" "${APP_NAME}" '"$INSTDIR\${APP_EXE}"$3'
  ${EndIf}

done_migrate:
  Pop $4
  Pop $3
  Pop $2
  Pop $1
  Pop $0
FunctionEnd

Section "Install"
  Call WaitForTokenGaugeExit

  ClearErrors
  SetOutPath "$INSTDIR"
  IfErrors install_failed

  ; 在同一目录先写完整的新程序，最后用一次同卷替换提交。
  GetTempFileName $StagedExecutable "$INSTDIR"
  IfErrors install_failed
  SetOverwrite on
  File /oname=$StagedExecutable "${SOURCE_DIR}\${APP_EXE}"
  IfErrors install_failed

  File "${SOURCE_DIR}\使用说明.md"
  IfErrors install_failed
  File "${SOURCE_DIR}\THIRD_PARTY_NOTICES.md"
  IfErrors install_failed
  File "${SOURCE_DIR}\LICENSE"
  IfErrors install_failed
  SetOutPath "$INSTDIR\licenses"
  IfErrors install_failed
  File /r "${SOURCE_DIR}\licenses\*.*"
  IfErrors install_failed
  SetOutPath "$INSTDIR"
  IfErrors install_failed

  ${If} $IsPortable != "1"
    WriteUninstaller "$INSTDIR\Uninstall.exe"
    IfErrors install_failed
  ${EndIf}

replace_executable:
  System::Call 'kernel32::MoveFileExW(w "$StagedExecutable", w "$INSTDIR\${APP_EXE}", i 0x9) i .r0'
  ${If} $0 == 0
    MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "无法替换 TokenGauge.exe。请从托盘退出 TokenGauge，然后点击「重试」。" /SD IDCANCEL IDRETRY replace_executable
    Goto install_failed
  ${EndIf}
  StrCpy $StagedExecutable ""
  ${If} $IsPortable == "1"
    Goto install_done
  ${EndIf}

  ; 开始菜单快捷方式
  CreateDirectory "$SMPROGRAMS\${APP_NAME}"
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
  CreateShortCut "$SMPROGRAMS\${APP_NAME}\卸载 ${APP_NAME}.lnk" "$INSTDIR\Uninstall.exe" "" "$INSTDIR\Uninstall.exe" 0

  ; 桌面快捷方式：首次安装创建；覆盖升级时仅当用户保留了原有桌面图标才更新，不重建用户删除的图标
  ${If} $IsUpgrade == "0"
  ${OrIf} $HadDesktopShortcut == "1"
    CreateShortCut "$DESKTOP\${APP_NAME}.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0
  ${EndIf}

  Call MigrateExistingAutostart

  ; 写入安装位置与系统“应用与功能”卸载信息（当前用户范围 HKCU）
  WriteRegStr HKCU "${APP_REG_KEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKCU "${APP_REG_KEY}" "Version" "${APP_VERSION}"

  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayName" "${APP_NAME}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayVersion" "${APP_VERSION}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "Publisher" "${APP_PUBLISHER}"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "DisplayIcon" '"$INSTDIR\${APP_EXE}"'
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_REG_KEY}" "QuietUninstallString" '"$INSTDIR\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "NoRepair" 1

  ${GetSize} "$INSTDIR" "/S=0K" $0 $1 $2
  IntFmt $0 "0x%08X" $0
  WriteRegDWORD HKCU "${UNINSTALL_REG_KEY}" "EstimatedSize" "$0"

  Goto install_done

install_failed:
  MessageBox MB_OK|MB_ICONSTOP "更新未完成。请确认安装目录可写、磁盘空间充足，再重试。" /SD IDOK
  SetErrorLevel 2
  Abort
install_done:
SectionEnd

Function .onInstFailed
  ${If} $StagedExecutable != ""
    Delete "$StagedExecutable"
  ${EndIf}
FunctionEnd

Function un.WaitForTokenGaugeExit
  Push $0
  Push $1

un_retry_mutex:
  StrCpy $1 0
un_mutex_loop:
  System::Call 'kernel32::OpenMutexW(i 0x00100000, i 0, w "${PROFILE_MUTEX}") p .r0'
  ${If} $0 == 0
    ${If} $1 > 0
      Sleep 600
    ${EndIf}
    Goto un_done_wait
  ${EndIf}

  System::Call 'kernel32::CloseHandle(p r0)'
  IntOp $1 $1 + 1
  ${If} $1 <= 10
    Sleep 400
    Goto un_mutex_loop
  ${EndIf}

  MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION \
    "检测到 ${APP_NAME} 正在运行。请先从任务栏托盘菜单选择「退出 ${APP_NAME}」，再点击「重试」。" \
    /SD IDCANCEL IDRETRY un_retry_mutex
  Pop $1
  Pop $0
  Abort

un_done_wait:
  Pop $1
  Pop $0
FunctionEnd

Section "Uninstall"
  Call un.WaitForTokenGaugeExit

  ; 仅删除已知安装文件，不对 $INSTDIR 执行递归强删，防止误删用户目录中其他文件
  Delete "$INSTDIR\${APP_EXE}"
  Delete "$INSTDIR\使用说明.md"
  Delete "$INSTDIR\THIRD_PARTY_NOTICES.md"
  Delete "$INSTDIR\LICENSE"
  Delete "$INSTDIR\Uninstall.exe"

  Delete "$INSTDIR\licenses\Dotnet-LICENSE.txt"
  Delete "$INSTDIR\licenses\Dotnet-ThirdPartyNotices.txt"
  Delete "$INSTDIR\licenses\Interop.UIAutomationClient-LICENSE.txt"
  Delete "$INSTDIR\licenses\WebView2-LICENSE.txt"
  Delete "$INSTDIR\licenses\WebView2-NOTICE.txt"
  RMDir "$INSTDIR\licenses"
  RMDir "$INSTDIR"

  Delete "$SMPROGRAMS\${APP_NAME}\${APP_NAME}.lnk"
  Delete "$SMPROGRAMS\${APP_NAME}\卸载 ${APP_NAME}.lnk"
  RMDir "$SMPROGRAMS\${APP_NAME}"
  Delete "$DESKTOP\${APP_NAME}.lnk"

  DeleteRegKey HKCU "${UNINSTALL_REG_KEY}"
  DeleteRegKey HKCU "${APP_REG_KEY}"
  DeleteRegValue HKCU "${AUTOSTART_REG_KEY}" "${APP_NAME}"

  ; 默认保留 %LOCALAPPDATA%\TokenGauge\ 下的本机配置、DPAPI 凭据和日账；静默卸载不删除用户数据
  IfSilent skip_remove_userdata
  ${If} ${FileExists} "$LOCALAPPDATA\${APP_NAME}\*.*"
    MessageBox MB_YESNO|MB_ICONQUESTION|MB_DEFBUTTON2 \
      "是否同时删除本机配置、已保存的登录状态和更新缓存？$\r$\n（目录：$LOCALAPPDATA\${APP_NAME}）$\r$\n$\r$\n建议选择「否」保留数据，以后重新安装可直接沿用。" \
      /SD IDNO IDNO skip_remove_userdata
    RMDir /r "$LOCALAPPDATA\${APP_NAME}"
  ${EndIf}
skip_remove_userdata:
SectionEnd
