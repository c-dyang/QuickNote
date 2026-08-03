; getsel.ahk — 获取当前窗口选中文本 + 浏览器 URL，输出到 stdout
; 基于 ayagmar (备份恢复模式) + jvr-ks (Console 输出) +
;      anonymous1184/GetUrl.ahk (浏览器 URL 提取，零依赖 COM 直调 UIA)
#Requires AutoHotkey v2.0
;@Ahk2Exe-ConsoleApp

STD_OUTPUT_HANDLE := -11
ATTACH_PARENT_PROCESS := -1

; 附加到父进程控制台（被 subprocess.run 调用时不弹窗）
allocated := 0
if (!DllCall("GetStdHandle", "UInt", STD_OUTPUT_HANDLE, "Ptr")) {
    if (!DllCall("AttachConsole", "UInt", ATTACH_PARENT_PROCESS, "Ptr")) {
        DllCall("AllocConsole")
        allocated := 1
    }
}

; 等待修饰键全部松开（防止脏键污染 Send ^c）
for vk in [0x11, 0x12, 0x10, 0x5B, 0x5C] {
    loop {
        if !GetKeyState(Format("vk{:x}", vk))
            break
        Sleep 10
    }
}

; 备份 → 清空 → 模拟 Ctrl+C → 等剪贴板出现 → 等传输完毕
oldClip := ClipboardAll()
A_Clipboard := ""
SendMode "Input"
Send "^c"
if !ClipWait(1) {
    A_Clipboard := oldClip
    if allocated
        DllCall("FreeConsole")
    ExitApp 1
}

; 剪贴板大小稳定检测：连续两次相同 → 传输完毕
Sleep 20
sz1 := ClipboardAll().Size
loop 10 {
    Sleep 20
    sz2 := ClipboardAll().Size
    if sz1 = sz2
        break
    sz1 := sz2
}

text := A_Clipboard
A_Clipboard := oldClip

; 输出选中文本
FileAppend text, "*"

; ── 浏览器 URL 提取（匿名 geturl.ahk 改编，零依赖 COM 直调 UIA）──
try {
    hWnd := WinGetID("A")
    if !hWnd || !WinExist("ahk_id " hWnd)
        throw Error("hwnd invalid")
    winClass := WinGetClass("A")
    isBrowser := (winClass ~= "Chrome_WidgetWin|MozillaWindowClass|MozillaDialogClass")
    ; 部分应用（微信/QQ内置浏览器）也用 Chrome_WidgetWin，排除
    ; 用 WinGetPID + ProcessGetName 替代 WinGetProcessName（Chrome 沙箱窗口触发 AHK 内核级
    ; Invalid memory read/write，官方已知问题）；ProcessGetName 对失效 PID 返回空串不崩溃
    pid := WinGetPID("A")
    procName := pid ? ProcessGetName(pid) : ""
    if isBrowser && procName && !(procName ~= "i)^(WeChat|QQ|TIM|Feishu|DingTalk|Teams)")
        url := _GetBrowserUrl(hWnd, winClass)
} catch {
    url := ""
}

if IsSet(url) && url {
    FileAppend "`n---URL---`n" url, "*"
}

DetectHiddenWindows false  ; 恢复默认
if allocated
    DllCall("FreeConsole")
ExitApp 0


; ────── 浏览器 URL 提取（完整版 — 2023.10.05.1）──────
; 来源: anonymous1184/GetUrl.ahk，零依赖 COM 直调 UIA
; 三个分支：Firefox(Edit) / Chromium活跃(Document) / Chromium非活跃(ToolBar→Edit)
_GetBrowserUrl(hWnd, winClass) {
    S_OK := 0
    TreeScope_Descendants := 4
    UIA_ControlTypePropertyId := 30003
    UIA_DocumentControlTypeId := 50030
    UIA_EditControlTypeId := 50004
    UIA_ToolBarControlTypeId := 50021
    UIA_ValueValuePropertyId := 30045

    IUIAutomation := ComObject("{FF48DBA4-60EF-4201-AA87-54103EEF594E}", "{30CBE57D-D9D0-452A-AB13-7AC5AC4825EE}")
    ; 用整数变量接收 Ptr* 输出，再 ComValue 包装（官方推荐：包装器自动释放，避免
    ; 手动 ObjRelease 与包装器析构造成双重释放）
    pRoot := 0
    HRESULT := ComCall(6, IUIAutomation, "Ptr", hWnd, "Ptr*", &pRoot)
    if (HRESULT != S_OK)
        throw Error("IUIAutomation::ElementFromHandle()", -1, HRESULT)
    eRoot := ComValue(13, pRoot)

    url := ""

    ; ---- Firefox: 直接找 Edit 控件 ----
    if (winClass ~= "Mozilla") {
        cond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_EditControlTypeId)
        pFirst := 0
        HRESULT := ComCall(5, eRoot, "UInt", TreeScope_Descendants, "Ptr", cond, "Ptr*", &pFirst)
        if (HRESULT == S_OK && pFirst) {
            eFirst := ComValue(13, pFirst)
            url := _GetValueFromElem(eFirst)
        }
    } else {
        ; ---- Chromium(Chrome/Edge): 先试 Document（活跃窗口）----
        dCond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_DocumentControlTypeId)
        pDoc := 0
        HR := ComCall(5, eRoot, "UInt", TreeScope_Descendants, "Ptr", dCond, "Ptr*", &pDoc)
        if (HR == S_OK && pDoc) {
            eDoc := ComValue(13, pDoc)
            url := _GetValueFromElem(eDoc)
        }
        ; ---- 兜底: ToolBar → Edit（Edge 常见、Chrome 非活跃窗口也走这）----
        if (!url || !(url ~= "^\w+://")) {
            tbCond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_ToolBarControlTypeId)
            pTB := 0
            HR := ComCall(5, eRoot, "UInt", TreeScope_Descendants, "Ptr", tbCond, "Ptr*", &pTB)
            if (HR == S_OK && pTB) {
                eTB := ComValue(13, pTB)
                editCond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_EditControlTypeId)
                pEdit := 0
                HR := ComCall(5, eTB, "UInt", TreeScope_Descendants, "Ptr", editCond, "Ptr*", &pEdit)
                if (HR == S_OK && pEdit) {
                    eEdit := ComValue(13, pEdit)
                    tbUrl := _GetValueFromElem(eEdit)
                    if (tbUrl && tbUrl ~= "^\w+://")
                        url := tbUrl
                }
            }
        }
        ; ---- Edge URL 修复：部分场景少了 http://  ----
        if (url && !(url ~= "^\w+://")) {
            wTitle := WinGetTitle("A")
            if (InStr(wTitle, "- Microsoft" Chr(0x200b) " Edge")
                || InStr(wTitle, " - Microsoft Edge"))
                url := "https://" url
        }
    }

    return url
}

; 辅助：创建 ControlType 属性条件（整数接收 + ComValue 包装，自动释放）
_MakeCtrlCond(IUIAutomation, propId, ctrlTypeId) {
    S_OK := 0
    value := Buffer(8 + 2 * A_PtrSize, 0)
    NumPut("UShort", 3, value, 0)
    NumPut("Ptr", ctrlTypeId, value, 8)
    pCond := 0
    if (A_PtrSize = 8) {
        HR := ComCall(23, IUIAutomation, "UInt", propId, "Ptr", value, "Ptr*", &pCond)
    } else {
        HR := ComCall(23, IUIAutomation, "UInt", propId, "UInt64", NumGet(value, 0, "UInt64"), "UInt64", NumGet(value, 8, "UInt64"), "Ptr*", &pCond)
    }
    if (HR != S_OK)
        throw Error("CreatePropertyCondition()", -1, HR)
    return ComValue(13, pCond)
}

; 辅助：从 UIA 元素读取 Value 属性
_GetValueFromElem(elem) {
    propertyValue := Buffer(8 + 2 * A_PtrSize)
    HR := ComCall(10, elem, "UInt", 30045, "Ptr", propertyValue)
    if (HR != 0)
        return ""
    pProperty := NumGet(propertyValue, 8, "Ptr")
    return pProperty ? StrGet(pProperty, "UTF-16") : ""
}

