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
    winClass := WinGetClass("A")
    isBrowser := (winClass ~= "Chrome_WidgetWin|MozillaWindowClass|MozillaDialogClass")
    ; 部分应用（微信/QQ内置浏览器）也用 Chrome_WidgetWin，排除
    procName := WinGetProcessName("A")
    if isBrowser && !(procName ~= "i)^(WeChat|QQ|TIM|Feishu|DingTalk|Teams)")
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
    eRoot := ComValue(13, 0)
    HRESULT := ComCall(6, IUIAutomation, "Ptr", hWnd, "Ptr*", eRoot)
    if (HRESULT != S_OK)
        throw Error("IUIAutomation::ElementFromHandle()", -1, HRESULT)

    url := ""

    ; ---- Firefox: 直接找 Edit 控件 ----
    if (winClass ~= "Mozilla") {
        cond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_EditControlTypeId)
        eFirst := ComValue(13, 0)
        HRESULT := ComCall(5, eRoot, "UInt", TreeScope_Descendants, "Ptr", cond, "Ptr*", eFirst)
        if (HRESULT == S_OK) {
            url := _GetValueFromElem(eFirst)
            ObjRelease(eFirst.Ptr)
        }
    } else {
        ; ---- Chromium(Chrome/Edge): 先试 Document（活跃窗口）----
        dCond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_DocumentControlTypeId)
        eDoc := ComValue(13, 0)
        HR := ComCall(5, eRoot, "UInt", TreeScope_Descendants, "Ptr", dCond, "Ptr*", eDoc)
        if (HR == S_OK) {
            url := _GetValueFromElem(eDoc)
            ObjRelease(eDoc.Ptr)
        }
        ; ---- 兜底: ToolBar → Edit（Edge 常见、Chrome 非活跃窗口也走这）----
        if (!url || !(url ~= "^\w+://")) {
            tbCond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_ToolBarControlTypeId)
            eTB := ComValue(13, 0)
            HR := ComCall(5, eRoot, "UInt", TreeScope_Descendants, "Ptr", tbCond, "Ptr*", eTB)
            if (HR == S_OK) {
                editCond := _MakeCtrlCond(IUIAutomation, UIA_ControlTypePropertyId, UIA_EditControlTypeId)
                eEdit := ComValue(13, 0)
                HR := ComCall(5, eTB, "UInt", TreeScope_Descendants, "Ptr", editCond, "Ptr*", eEdit)
                if (HR == S_OK) {
                    tbUrl := _GetValueFromElem(eEdit)
                    if (tbUrl && tbUrl ~= "^\w+://")
                        url := tbUrl
                    ObjRelease(eEdit.Ptr)
                }
                ObjRelease(eTB.Ptr)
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

    ObjRelease(eRoot.Ptr)
    return url
}

; 辅助：创建 ControlType 属性条件
_MakeCtrlCond(IUIAutomation, propId, ctrlTypeId) {
    S_OK := 0
    value := Buffer(8 + 2 * A_PtrSize, 0)
    NumPut("UShort", 3, value, 0)
    NumPut("Ptr", ctrlTypeId, value, 8)
    condition := ComValue(13, 0)
    if (A_PtrSize = 8) {
        HR := ComCall(23, IUIAutomation, "UInt", propId, "Ptr", value, "Ptr*", condition)
    } else {
        HR := ComCall(23, IUIAutomation, "UInt", propId, "UInt64", NumGet(value, 0, "UInt64"), "UInt64", NumGet(value, 8, "UInt64"), "Ptr*", condition)
    }
    if (HR != S_OK)
        throw Error("CreatePropertyCondition()", -1, HR)
    return condition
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

