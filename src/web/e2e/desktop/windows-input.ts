import { execFileSync } from "node:child_process";

function gesture(pid: number, action: string): void {
  const script = `
$ErrorActionPreference = 'Stop'
Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class Input {
  public struct Rect { public int Left, Top, Right, Bottom; }
  [DllImport("user32")] public static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
  [DllImport("user32")] public static extern bool SetCursorPos(int x, int y);
  [DllImport("user32")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32")] public static extern void mouse_event(uint flags, int x, int y, int data, UIntPtr extra);
  [DllImport("user32")] public static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
}
'@
$window = (Get-Process -Id ${pid}).MainWindowHandle
$shell = New-Object -ComObject WScript.Shell
if ([Input]::GetForegroundWindow() -ne $window) { [void]$shell.AppActivate(${pid}) }
if ([Input]::GetForegroundWindow() -ne $window) { throw 'Weavie is not the foreground window' }
${action}
        `;
  execFileSync("powershell.exe", ["-NoProfile", "-Command", script], { windowsHide: true });
}

export function clickWindowCenter(pid: number): void {
  gesture(
    pid,
    `$r = New-Object Input+Rect
if (-not [Input]::GetWindowRect($window,[ref]$r)) { throw 'Cannot locate Weavie' }
if (-not [Input]::SetCursorPos(($r.Left+$r.Right)/2, ($r.Top+$r.Bottom)/2)) { throw 'Cannot point at the preview' }
[Input]::mouse_event(2,0,0,0,[UIntPtr]::Zero)
[Input]::mouse_event(4,0,0,0,[UIntPtr]::Zero)`,
  );
}

export const sendControlChord = (pid: number, key: number): void =>
  gesture(
    pid,
    `[Input]::keybd_event(17,0,0,[UIntPtr]::Zero)
[Input]::keybd_event(${key},0,0,[UIntPtr]::Zero)
[Input]::keybd_event(${key},0,2,[UIntPtr]::Zero)
[Input]::keybd_event(17,0,2,[UIntPtr]::Zero)`,
  );
