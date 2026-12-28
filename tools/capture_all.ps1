<#
.SYNOPSIS
    Captures ALL PadForge screenshots for wiki and README.
.DESCRIPTION
    1. Backs up PadForge.xml and records the backup in a marker file under
       %TEMP%\PadForge_Capture
    2. Injects test data (4 slot types, macros with mouse/AppVolume, sensitivity curves, profiles)
    3. Kills and restarts PadForge
    4. Runs full UIA-based capture (~30 screenshots)
    5. Restores PadForge.xml backup and removes the marker
    Must run elevated (the app runs elevated for HIDMaestro and HidHide).

    Before the run overwrites or deletes a settings file it copies the file to
    %TEMP%\PadForge_Capture under a name that carries the UTC time. Twenty copies
    are kept at most: the newest fourteen of files a run found and the newest
    six of files a run wrote itself.

    A backup found beside the settings file goes back by itself when a marker
    no older than twelve hours names it, because a killed run left it. So does
    one with the same bytes as the settings file. Any other backup stops the
    run before it changes anything: it prints both files with their last
    write times and sizes and ends with exit code 1, and the owner runs again
    with -KeepSettingsFrom File or -KeepSettingsFrom Backup to say which of
    the two holds the settings to keep.

    Exit code 1 when a shot was refused, a state check failed, or the run
    stopped on an error or over a settings backup, and 0 otherwise. An -Only
    run ends the same way. A run stopped with CTRL+C still puts the settings
    back, and Windows PowerShell 5.1 then ends it with exit code 0.

    The Pair a Device window (Automation, Answer From Another Device) asks
    Windows to leave it out of every screen capture (SetWindowDisplayAffinity
    with WDA_EXCLUDEFROMCAPTURE), so a shot of it renders black. The run
    takes none: its look is the Assistants-Web board's.
#>

param(
    # The GitHub wiki was RETIRED to pointer pages on 2026-07-30; the live
    # documentation is Material for MkDocs in the padforge.org repo, source
    # under wiki/ and the built site committed to docs/. Capturing into the
    # old PadForge.wiki\images ships nothing, so this points at the docs
    # source that is actually published.
    [string]$OutputDir = "C:\Users\sonic\OneDrive\Documents\GitHub\padforge.org\wiki\images",
    [string]$PadForgeExe = "C:\PadForge\PadForge.exe",
    [string]$PadForgeXml = "C:\PadForge\PadForge.xml",
    # The owner's answer to a run that stopped over a settings backup lying
    # beside the settings file (see "The owner's settings file" below). Ask,
    # the default, is that stop: the run changes nothing and prints both
    # files. File says the settings file holds the settings to keep, so the
    # backup is set aside. Backup says the backup holds them, so it goes back
    # over the settings file. The file that gives way is copied to
    # %TEMP%\PadForge_Capture first, whichever is chosen. A run with nothing
    # to ask refuses File and Backup, so neither can be left on a command
    # line to wave the next stop through.
    [ValidateSet('Ask', 'File', 'Backup')]
    [string]$KeepSettingsFrom = 'Ask',
    # Tail mode: reuse the capture-configured PadForge.xml an aborted full
    # run left behind (slots + dummies + assignments intact, owner backup
    # still in .bak) and jump straight to the STEP 3b tail on a FRESH app
    # process. Exists because the WPF UIA tree degrades over a marathon
    # run and late-run device FindAlls hang (2026-07-30, twice). The file
    # counts as staged only while that run's marker names the backup beside
    # it. When no such file is left, STEP 0 runs first and the per-page
    # passes are still skipped.
    [switch]$SkipToTail,
    # Capture ONLY these shots (by Cap name), e.g.
    #   -Only midi-input,devices-nfc
    # An -Only run ends at the focused pass, which holds a recipe for each
    # shot it can take alone, so a handful of stale images can be refreshed
    # without re-photographing the rest. The per-page passes and the tail do
    # not run after it, and a name it has no recipe for is reported and not
    # taken. nfc-register is such a name: the tail takes it, and the shortest
    # run that reaches the tail is a -SkipToTail run with no -Only.
    # -SkipToTail adds no shot to an -Only run. There it only keeps the run
    # off the staging snapshot, on the file an interrupted run left or on a
    # fresh STEP 0. An -Only run ends with exit code 1 when a shot was refused
    # or a state check failed, as every run does.
    [string[]]$Only = @(),
    # With -Only, run the full run's device staging before the focused pass.
    # A focused pass skips it to save minutes, so its frames show idle slots
    # and a 0 Hz engine where the full run's show lit slots and 1000 Hz. A
    # retake of shots the full run took needs the full run's state, or the
    # new frames do not match the ones beside them.
    [switch]$StageAll,
    # UI-settle scale. Every Start-Sleep -Milliseconds in this script is a
    # guess at how long WPF needs to finish a transition, and the guesses were
    # made one at a time and always upward: 225 call sites totalling 145
    # seconds of dead wait, on top of an 800ms delay after EVERY click. A full
    # run spent more time asleep than working.
    #
    # Scaling happens in ONE place (the Start-Sleep proxy below) rather than by
    # editing 225 literals, so the ratios between waits are preserved and the
    # whole harness can be tuned or reverted with one number. Process-lifecycle
    # waits (-Seconds: app kill, restart, driver settle) are NOT scaled: those
    # are waiting on real work, not on a repaint.
    [double]$SettleScale = 0.45,
    # Floor, so a scaled wait never collapses to nothing on a fast machine.
    [int]$SettleFloorMs = 150
)

Set-StrictMode -Version Latest

# How long PadForge takes to finish what a click started, measured instead of
# guessed. A wait after an action ends once PadForge's UI thread has run less
# than a third of the last 48 ms, which is when WPF has done the input, the
# bindings and the layout it set off, and one frame later, when the render
# thread has drawn them. That takes tens of milliseconds where the fixed waits
# took up to seconds. The thread's own CPU cycle count is the measure
# (QueryThreadCycleTime): a thread waiting for its next message uses none.
# WaitForInputIdle cannot do it, since it waits only once in a process's life
# and returns at once every time after.
#
# WaitStable is for what the UI thread does not do: an image or a model that
# arrives from another thread. It ends once the window's pixels have not
# changed for quietMs.
Add-Type -ReferencedAssemblies System.Drawing @'
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
public static class UiSettle {
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool QueryThreadCycleTime(IntPtr h, out ulong cycles);
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentThread();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] static extern int GetWindowLong(IntPtr h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    const uint THREAD_QUERY_LIMITED_INFORMATION = 0x0800;
    const int Frame = 20;
    static double s_cyclesPerMs;
    static IntPtr s_hwnd = IntPtr.Zero, s_thread = IntPtr.Zero;

    // Cycles this CPU runs in a millisecond, from 20 ms of a busy thread.
    static double CyclesPerMs() {
        if (s_cyclesPerMs > 0) return s_cyclesPerMs;
        IntPtr me = GetCurrentThread();
        ulong c0, c1;
        QueryThreadCycleTime(me, out c0);
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalMilliseconds < 20) { }
        QueryThreadCycleTime(me, out c1);
        s_cyclesPerMs = (c1 - c0) / sw.Elapsed.TotalMilliseconds;
        if (s_cyclesPerMs <= 0) s_cyclesPerMs = 3e6;
        return s_cyclesPerMs;
    }

    static IntPtr ThreadOf(IntPtr hwnd) {
        if (hwnd == s_hwnd && s_thread != IntPtr.Zero) return s_thread;
        if (s_thread != IntPtr.Zero) { CloseHandle(s_thread); s_thread = IntPtr.Zero; }
        s_hwnd = hwnd;
        uint pid;
        uint tid = GetWindowThreadProcessId(hwnd, out pid);
        if (tid == 0) return IntPtr.Zero;
        s_thread = OpenThread(THREAD_QUERY_LIMITED_INFORMATION, false, tid);
        return s_thread;
    }

    // Waits until the UI thread that owns hwnd has run less than busyFraction
    // of the last quietMs, no sooner than minMs, then one frame more. Gives up
    // at ceilingMs. Returns the milliseconds waited. A window whose thread
    // cannot be read gets the whole ceiling, as the fixed waits did.
    public static int Wait(IntPtr hwnd, int ceilingMs, int minMs, int quietMs, double busyFraction) {
        if (ceilingMs <= 0) return 0;
        var sw = Stopwatch.StartNew();
        IntPtr t = hwnd == IntPtr.Zero ? IntPtr.Zero : ThreadOf(hwnd);
        ulong c;
        if (t == IntPtr.Zero || !QueryThreadCycleTime(t, out c)) { Thread.Sleep(ceilingMs); return ceilingMs; }
        double perMs = CyclesPerMs();
        var at = new List<double>(); var cy = new List<ulong>();
        at.Add(0); cy.Add(c);
        timeBeginPeriod(1);
        try {
            while (true) {
                Thread.Sleep(4);
                double now = sw.Elapsed.TotalMilliseconds;
                if (!QueryThreadCycleTime(t, out c)) break;
                at.Add(now); cy.Add(c);
                while (at.Count > 2 && at[1] <= now - quietMs) { at.RemoveAt(0); cy.RemoveAt(0); }
                double span = now - at[0];
                if (now >= minMs && span >= quietMs && (c - cy[0]) < busyFraction * span * perMs) {
                    int left = ceilingMs - (int)now;
                    if (left > 0) Thread.Sleep(Math.Min(Frame, left));
                    break;
                }
                if (now >= ceilingMs) break;
            }
        } finally { timeEndPeriod(1); }
        return (int)sw.ElapsedMilliseconds;
    }

    // A hash of every eighth pixel of part of the window, in both
    // directions. The part is given as fractions of the window's width and
    // height: left, top, width, height.
    public static long HashPart(IntPtr hwnd, double fx, double fy, double fw, double fh) {
        RECT wr;
        if (!GetWindowRect(hwnd, out wr)) return 0;
        int ww = wr.Right - wr.Left, wh = wr.Bottom - wr.Top;
        var r = new RECT();
        r.Left = wr.Left + (int)(ww * fx);
        r.Top = wr.Top + (int)(wh * fy);
        r.Right = r.Left + (int)(ww * fw);
        r.Bottom = r.Top + (int)(wh * fh);
        return HashRect(r, 8);
    }

    // A hash of every step-th pixel of a box of the screen, in both directions.
    static long HashRect(RECT r, int step) {
        int w = r.Right - r.Left, h = r.Bottom - r.Top;
        if (w <= 0 || h <= 0) return 0;
        using (var bmp = new Bitmap(w, h, PixelFormat.Format32bppRgb)) {
            using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(w, h));
            var d = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadOnly, PixelFormat.Format32bppRgb);
            try {
                long hash = unchecked((long)14695981039346656037UL);
                for (int y = 0; y < h; y += step)
                    for (int x = 0; x < w; x += step)
                        hash = unchecked((hash ^ Marshal.ReadInt32(d.Scan0, y * d.Stride + x * 4)) * 1099511628211L);
                return hash;
            } finally { bmp.UnlockBits(d); }
        }
    }

    // The dialog that holds the pointer while main is disabled: the topmost
    // visible, enabled window of main's process, other than main, that can
    // be activated. WPF's popups (dropdowns, flyouts, the icon picker) carry
    // WS_EX_NOACTIVATE and are passed over. Zero when there is none.
    public static IntPtr ActiveDialog(IntPtr main) {
        uint pid;
        GetWindowThreadProcessId(main, out pid);
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) => {
            uint p;
            GetWindowThreadProcessId(h, out p);
            if (p != pid || h == main || !IsWindowVisible(h) || !IsWindowEnabled(h)) return true;
            if ((GetWindowLong(h, -20) & 0x08000000) != 0) return true;  // GWL_EXSTYLE, WS_EX_NOACTIVATE
            found = h;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    // The window of an Edge started at or after sinceUtc, and its process
    // id: a visible, unowned top-level Chromium window (Chrome_WidgetWin_1)
    // of an msedge.exe process that started then. Zero while there is none.
    public static IntPtr NewEdgeWindow(DateTime sinceUtc, out int pid) {
        IntPtr found = IntPtr.Zero;
        int foundPid = 0;
        EnumWindows((h, l) => {
            if (!IsWindowVisible(h) || GetWindow(h, 4) != IntPtr.Zero) return true;  // GW_OWNER
            var cls = new System.Text.StringBuilder(64);
            GetClassName(h, cls, cls.Capacity);
            if (cls.ToString() != "Chrome_WidgetWin_1") return true;
            uint p;
            GetWindowThreadProcessId(h, out p);
            try {
                using (var proc = Process.GetProcessById((int)p)) {
                    if (!string.Equals(proc.ProcessName, "msedge", StringComparison.OrdinalIgnoreCase)) return true;
                    if (proc.StartTime.ToUniversalTime() < sinceUtc) return true;
                }
            } catch { return true; }
            found = h;
            foundPid = (int)p;
            return false;
        }, IntPtr.Zero);
        pid = foundPid;
        return found;
    }

    // The pointer's position on the screen, as x and y.
    public static int[] Cursor() {
        POINT p;
        if (!GetCursorPos(out p)) return new int[] { int.MinValue, int.MinValue };
        return new int[] { p.X, p.Y };
    }

    // Waits until a box of the screen, in screen pixels, has held still for
    // quietMs, up to ceilingMs. Every pixel is read, since a hover can change
    // no more than a one-pixel border. Returns the milliseconds waited.
    public static int WaitStableBox(int left, int top, int width, int height, int ceilingMs, int quietMs) {
        var r = new RECT();
        r.Left = left; r.Top = top; r.Right = left + width; r.Bottom = top + height;
        var sw = Stopwatch.StartNew();
        long last = HashRect(r, 1);
        double since = 0;
        while (sw.Elapsed.TotalMilliseconds < ceilingMs) {
            Thread.Sleep(40);
            long now = HashRect(r, 1);
            double t = sw.Elapsed.TotalMilliseconds;
            if (now != last) { last = now; since = t; continue; }
            if (t - since >= quietMs) break;
        }
        return (int)sw.ElapsedMilliseconds;
    }

    // Waits until the window's pixels have held still for quietMs, up to
    // ceilingMs. Returns the milliseconds waited.
    public static int WaitStable(IntPtr hwnd, int ceilingMs, int quietMs) {
        return WaitStableIn(hwnd, ceilingMs, quietMs, 0, 0, 1, 1);
    }

    // The same over part of the window (fractions, as HashPart takes them).
    public static int WaitStableIn(IntPtr hwnd, int ceilingMs, int quietMs, double fx, double fy, double fw, double fh) {
        var sw = Stopwatch.StartNew();
        long last = HashPart(hwnd, fx, fy, fw, fh);
        double since = 0;
        while (sw.Elapsed.TotalMilliseconds < ceilingMs) {
            Thread.Sleep(40);
            long now = HashPart(hwnd, fx, fy, fw, fh);
            double t = sw.Elapsed.TotalMilliseconds;
            if (now != last) { last = now; since = t; continue; }
            if (t - since >= quietMs) break;
        }
        return (int)sw.ElapsedMilliseconds;
    }
}
'@

# Every Start-Sleep that sits in a for, while or do loop of this script, by
# line. Those are polls: the loop checks for what it waits on and sleeps only
# while it is not there yet, and its count of sleeps is its timeout, so they
# keep real time. A foreach walks a list and does not count.
$script:LoopSleepLines = New-Object 'System.Collections.Generic.HashSet[int]'
try {
    $selfTokens = $null; $selfErrors = $null
    $selfAst = [System.Management.Automation.Language.Parser]::ParseFile($PSCommandPath, [ref]$selfTokens, [ref]$selfErrors)
    $sleepCalls = $selfAst.FindAll({ param($n)
        $n -is [System.Management.Automation.Language.CommandAst] -and $n.GetCommandName() -eq 'Start-Sleep' }, $true)
    foreach ($call in $sleepCalls) {
        for ($up = $call.Parent; $up -and -not ($up -is [System.Management.Automation.Language.FunctionDefinitionAst]); $up = $up.Parent) {
            if ($up -is [System.Management.Automation.Language.LoopStatementAst] -and
                -not ($up -is [System.Management.Automation.Language.ForEachStatementAst])) {
                [void]$script:LoopSleepLines.Add($call.Extent.StartLineNumber)
                break
            }
        }
    }
} catch { }

# Proxy that shadows the cmdlet for the whole script. A -Milliseconds wait
# after an action lasts until PadForge has finished it (UiSettle.Wait), with
# the scaled time as its ceiling. One in a polling loop sleeps the scaled time.
# -Seconds waits pass through untouched.
$script:SettleScaleValue = $SettleScale
# How many slots the staged sidebar holds: set once STEP 2b has made one of
# each type, or from the snapshot a targeted run loads. Cap refuses a
# PadForge frame whose sidebar shows any other number. Zero until known.
$script:ExpectedSlots = 0
$script:RunClock = [System.Diagnostics.Stopwatch]::StartNew()
# Where the pointer was when Park-Pointer last moved it off the content, and
# the run clock's milliseconds then.
$script:PointerLeft = $null
$script:SettleFloorValue = $SettleFloorMs
function Start-Sleep {
    [CmdletBinding()]
    param(
        [Parameter(Position = 0)][int]$Seconds,
        [int]$Milliseconds
    )
    if ($PSBoundParameters.ContainsKey('Milliseconds')) {
        $scaled = [int]($Milliseconds * $script:SettleScaleValue)
        if ($Milliseconds -gt 0 -and $scaled -lt $script:SettleFloorValue) {
            $scaled = [math]::Min($Milliseconds, $script:SettleFloorValue)
        }
        if ($scaled -le 0) { return }
        $h = [IntPtr]::Zero
        try { if ($script:hwnd) { $h = [IntPtr]$script:hwnd } } catch { }
        if ($h -ne [IntPtr]::Zero -and -not $script:LoopSleepLines.Contains($MyInvocation.ScriptLineNumber)) {
            [void][UiSettle]::Wait($h, $scaled, 30, 48, 0.35)
            return
        }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds $scaled
        return
    }
    if ($PSBoundParameters.ContainsKey('Seconds') -and $Seconds -gt 0) {
        Microsoft.PowerShell.Utility\Start-Sleep -Seconds $Seconds
    }
}

# Waits for the controller page's picture to hold still for 300 ms, up to
# CeilingMs: a model or its colorway textures load off the UI thread. The
# wait reads the picture's own rectangle (Get-PictureRect). The sidebar's
# flames and its polling rate move while the engine forges, so a stillness
# wait over the whole window never ends before its ceiling.
function Wait-ModelStill {
    param([int]$CeilingMs = 4000)
    $p = Get-PictureRect
    if ($null -eq $p) {
        Write-Host "  .. no picture on the page to wait for" -ForegroundColor DarkGray
        return
    }
    [void][UiSettle]::WaitStableBox([int]$p.X, [int]$p.Y, [int]$p.Width, [int]$p.Height, $CeilingMs, 300)
}

# PadForge's restarts, timed by what they wait on: a process that exits, then
# a window whose sidebar UI Automation can read, then a UI thread gone quiet.
# The fixed waits they replace were 2 to 3 s after a kill, and up to 25 s for
# the window and then 6 s more.
function Wait-PadForgeGone {
    param([int]$TimeoutMs = 8000)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    foreach ($gone in @(Get-Process PadForge -EA SilentlyContinue)) {
        $left = [math]::Max(0, $TimeoutMs - [int]$sw.ElapsedMilliseconds)
        try { [void]$gone.WaitForExit($left) } catch { }
    }
}
# Returns once a file has not been written for QuietMs, or at TimeoutMs. A
# file that does not exist counts as quiet.
function Wait-FileQuiet {
    param([string]$Path, [int]$QuietMs = 1000, [int]$TimeoutMs = 6000)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $TimeoutMs) {
        $item = Get-Item $Path -EA SilentlyContinue
        if (-not $item) { return }
        if (([DateTime]::UtcNow - $item.LastWriteTimeUtc).TotalMilliseconds -ge $QuietMs) { return }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
    }
}
# Returns once the settings file has been written after Since, PadForge's
# save 2 s after its last change, or at TimeoutMs.
function Wait-SettingsSaved {
    param([DateTime]$Since, [int]$TimeoutMs = 5000)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $TimeoutMs) {
        $item = Get-Item $PadForgeXml -EA SilentlyContinue
        if ($item -and $item.LastWriteTimeUtc -gt $Since.ToUniversalTime()) { return $true }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
    }
    return $false
}
function Wait-PadForgeReady {
    param([int]$TimeoutSec = 31)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    $up = $null
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        $up = Get-Process PadForge -EA SilentlyContinue | Where-Object { $_.MainWindowHandle -ne 0 } | Select-Object -First 1
        if ($up) { break }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
    }
    if (-not $up) { return $null }
    # Open the process's handle now, so its exit code can be read if it
    # ends while the run is using it.
    try { [void]$up.Handle } catch { }
    $navCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "Nav_Dashboard")
    while ($sw.Elapsed.TotalSeconds -lt $TimeoutSec) {
        $seen = $null
        try { $seen = [System.Windows.Automation.AutomationElement]::FromHandle($up.MainWindowHandle).FindFirst(
                [System.Windows.Automation.TreeScope]::Descendants, $navCond) } catch { }
        if ($seen) { break }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
    }
    # Startup works in bursts (devices, the engine, the slots), so the quiet
    # span asked for is longer than an action's. Seven slots forging keep the
    # thread busy past any useful wait, and every step after this one waits
    # for its own target, so 3 s is the most this waits.
    [void][UiSettle]::Wait($up.MainWindowHandle, 3000, 200, 250, 0.35)
    # A fresh process opens on Home, where a wheel is safe (Test-WheelSafe),
    # with no control picked on any slot (Drop-RowPick).
    $script:WheelUnsafe = $null
    $script:RowPicked = $false
    $script:RowPickedTag = $null
    return $up
}
$ErrorActionPreference = "Stop"

# NOT beside the exe. The standing bar is that only PadForge.xml and crash.log
# may ever sit in the deploy directory, and this transcript was breaking it on
# every run: the 2026-08-09 release prep found six stray log files there, all
# written by this harness and its siblings. TEMP keeps them out of the way and
# out of the hygiene sweep.
$logDir = Join-Path $env:TEMP "PadForge_Capture"
if (-not (Test-Path $logDir)) { New-Item -ItemType Directory -Path $logDir | Out-Null }
$logPath = Join-Path $logDir "capture_log.txt"
$script:CaptureRunStart = Get-Date

# --- Single instance ---------------------------------------------------------
# Two capture runs at once fight over the settings file, the foreground window
# and this transcript, and the second one silently inherits the first one's
# half-finished state. On 2026-08-09 a run launched before a script edit was
# still going when the next was launched, so the "fixed" run was actually the
# old script and its log looked like the fix had failed. Refuse to start.
$lockPath = Join-Path $logDir "capture.lock"
# A lock that names this very process is no second run. A run in this console
# stopped on an exit inside its try, on an error or on CTRL+C, where the lines
# that free the lock and stop the transcript do not run. Such a run prints
# what to run next, so the next run may not be refused for it.
$endedHere = $false
if (Test-Path $lockPath) {
    $otherPid = (Get-Content $lockPath -EA SilentlyContinue | Select-Object -First 1)
    $alive = $false
    if ($otherPid) { $alive = [bool](Get-Process -Id ([int]$otherPid) -EA SilentlyContinue) }
    $endedHere = $alive -and ([int]$otherPid -eq $PID)
    if ($alive -and -not $endedHere) {
        Write-Host "!! A capture is ALREADY RUNNING (pid $otherPid). Refusing to start a second." -ForegroundColor Red
        Write-Host "!! Wait for it, or stop it, then run again." -ForegroundColor Red
        exit 1
    }
    Remove-Item $lockPath -Force -EA SilentlyContinue
}
Set-Content -Path $lockPath -Value $PID -Encoding ascii
# That run's transcript is still running, and Windows PowerShell 5.1 starts no
# second one on the same file while it is.
if ($endedHere) { try { Stop-Transcript | Out-Null } catch { } }
Start-Transcript -Path $logPath -Force | Out-Null

# --- The owner's settings file ------------------------------------------------
# The marker, the copies, and the loader and saver that every script under
# tools shares. settings_guard.ps1 says what each one does.
. (Join-Path $PSScriptRoot 'settings_guard.ps1')

# --- Assemblies ---------------------------------------------------------------
Add-Type -AssemblyName UIAutomationClient
Add-Type -AssemblyName UIAutomationTypes
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.Windows.Forms

# --- P/Invoke -----------------------------------------------------------------
Add-Type @"
using System;
using System.Runtime.InteropServices;

public class Win32 {
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int n);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("kernel32.dll")] public static extern IntPtr GetConsoleWindow();
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool f);
    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint n, INPUT[] inp, int sz);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] public static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetDpiForWindow(IntPtr h);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int a, out RECT r, int s);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);

    // Top-level windows belonging to a PID (workshop/pair FluentWindow modals are
    // UIA-shy from RootElement; EnumWindows + FromHandle is the proven discovery,
    // same mechanic as tools/diag-sweep.ps1).
    public static System.Collections.Generic.List<IntPtr> WindowsForPid(uint want) {
        var r = new System.Collections.Generic.List<IntPtr>();
        EnumWindows((h, l) => { uint p; GetWindowThreadProcessId(h, out p); if (p == want) r.Add(h); return true; }, IntPtr.Zero);
        return r;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT {
        public int dx, dy;
        public uint mouseData, dwFlags, time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    public struct INPUT {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi;
    }

    public static void ClickAt(int px, int py) {
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        int nx = (int)(((long)px * 65535) / (sw - 1));
        int ny = (int)(((long)py * 65535) / (sh - 1));
        INPUT[] i = new INPUT[3];
        i[0].type = 0; i[0].mi.dx = nx; i[0].mi.dy = ny; i[0].mi.dwFlags = 0x8001;
        i[1].type = 0; i[1].mi.dx = nx; i[1].mi.dy = ny; i[1].mi.dwFlags = 0x8002;
        i[2].type = 0; i[2].mi.dx = nx; i[2].mi.dy = ny; i[2].mi.dwFlags = 0x8004;
        SendInput(3, i, Marshal.SizeOf(typeof(INPUT)));
    }

    public static void MoveTo(int px, int py) {
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        int nx = (int)(((long)px * 65535) / (sw - 1));
        int ny = (int)(((long)py * 65535) / (sh - 1));
        INPUT[] i = new INPUT[1];
        i[0].type = 0; i[0].mi.dx = nx; i[0].mi.dy = ny; i[0].mi.dwFlags = 0x8001;
        SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
    }

    public static void ScrollAt(int px, int py, int clicks) {
        int sw = GetSystemMetrics(0), sh = GetSystemMetrics(1);
        INPUT[] i = new INPUT[1];
        i[0].type = 0;
        i[0].mi.dx = (int)(((long)px * 65535) / (sw - 1));
        i[0].mi.dy = (int)(((long)py * 65535) / (sh - 1));
        i[0].mi.mouseData = unchecked((uint)(clicks * 120));
        i[0].mi.dwFlags = 0x8001 | 0x0800;
        SendInput(1, i, Marshal.SizeOf(typeof(INPUT)));
    }

    public static void ForceFG(IntPtr hwnd) {
        IntPtr fg = GetForegroundWindow();
        uint fgTid, myTid = GetCurrentThreadId();
        GetWindowThreadProcessId(fg, out fgTid);
        if (fgTid != myTid) AttachThreadInput(myTid, fgTid, true);
        ShowWindow(hwnd, 5);  // SW_SHOW (not SW_RESTORE=9 which un-maximizes)
        SetForegroundWindow(hwnd);
        if (fgTid != myTid) AttachThreadInput(myTid, fgTid, false);
    }
}
"@

[Win32]::SetProcessDPIAware() | Out-Null

# --- UIA helpers --------------------------------------------------------------
$TC = [System.Windows.Automation.TreeScope]::Children
$TD = [System.Windows.Automation.TreeScope]::Descendants

# A search of the window, in the order that reads the fewest elements. While
# the engine runs, PadForge answers UI Automation at about 10 ms an element,
# and a plain descendants search walks the title bar, the sidebar's ninety
# elements and only then the page: 2 to 5 s to find the page view, a direct
# child of the window. The page view a recipe last found comes first while
# it is shown, since most lookups are for something on it. Then the window's
# children, read once with their ids, names and types and matched here, then
# any other page view, the rest of the children, and the sidebar last. No
# subtree is read twice, so a search that finds nothing reads the window
# once, as before.
$script:KeptViews = @{}
function Search-Window {
    param($Cond, [string]$Name, [string]$Aid, $CT)
    $win = $script:uiaWin
    # The page view a recipe last found, while it is shown: most lookups are
    # for something on it.
    $shownPage = $null
    foreach ($key in @($script:KeptViews.Keys)) {
        if (-not $key.StartsWith("$([IntPtr]$script:hwnd)|")) { continue }
        $v = $script:KeptViews[$key]
        try { if (-not $v.Current.IsOffscreen) { $shownPage = $v; break } } catch { $script:KeptViews.Remove($key) }
    }
    if ($shownPage) {
        $hit = $shownPage.FindFirst($TD, $Cond)
        if ($hit) { return $hit }
    }
    # The window's children, with the properties the condition asks about,
    # in one read, matched here.
    $cr = New-Object System.Windows.Automation.CacheRequest
    $cr.Add([System.Windows.Automation.AutomationElement]::AutomationIdProperty)
    $cr.Add([System.Windows.Automation.AutomationElement]::NameProperty)
    $cr.Add([System.Windows.Automation.AutomationElement]::ControlTypeProperty)
    $cr.AutomationElementMode = [System.Windows.Automation.AutomationElementMode]::Full
    $act = $cr.Activate()
    try { $kids = @($win.FindAll($TC, [System.Windows.Automation.Condition]::TrueCondition)) }
    finally { $act.Dispose() }
    $page = @(); $side = @(); $rest = @()
    foreach ($k in $kids) {
        $kAid = ""; $kName = ""; $kCT = $null
        try { $kAid = $k.Cached.AutomationId; $kName = $k.Cached.Name; $kCT = $k.Cached.ControlType } catch { }
        if ((-not $Name -or $kName -eq $Name) -and (-not $Aid -or $kAid -eq $Aid) -and (-not $CT -or $kCT -eq $CT)) { return $k }
        if ($shownPage -and $kAid -like "*PageView" -and $kAid -eq $shownPage.Current.AutomationId) { continue }
        if ($kAid -like "*PageView") { $page += $k }
        elseif ($kAid -eq "NavigationItems" -or $kAid -eq "NavigationFooterItems") { $side += $k }
        else { $rest += $k }
    }
    foreach ($k in ($page + $rest + $side)) {
        $hit = $k.FindFirst($TD, $Cond)
        if ($hit) { return $hit }
    }
    return $null
}

function Find-UIA {
    param(
        [System.Windows.Automation.AutomationElement]$Parent = $script:uiaWin,
        [string]$Name,
        [string]$Aid,
        [System.Windows.Automation.ControlType]$CT
    )
    $conds = @()
    if ($Name) {
        $conds += New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    }
    if ($Aid) {
        $conds += New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Aid)
    }
    if ($CT) {
        $conds += New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty, $CT)
    }
    if ($conds.Count -eq 0) { return $null }
    $c = if ($conds.Count -eq 1) { $conds[0] }
         else { New-Object System.Windows.Automation.AndCondition($conds) }
    # A descendants search can fail with UIA_E_TIMEOUT (0x80131505). Run 5
    # of the 5.0.0 capture lost everything after the Sticks tab to one such
    # failure, about a minute into a search for PadPageView. Search once
    # more after a pause, then report not found, which every caller already
    # handles. Process.Responding asks the window with WM_NULL, so the log
    # tells a hung UI thread from a slow tree walk.
    $what = "Name='$Name' Aid='$Aid'"
    $wholeWindow = -not $PSBoundParameters.ContainsKey('Parent')
    # A page view found once is kept while it is shown: in Buttons' picture
    # one read of the window's children costs 1.5 s, and the recipes ask for
    # PadPageView again and again. A kept view that no longer answers, or
    # that a navigation has hidden, is looked up afresh.
    $keepKey = $null
    if ($wholeWindow -and $Aid -like "*PageView" -and -not $Name -and -not $CT) {
        $keepKey = "$([IntPtr]$script:hwnd)|$Aid"
        $kept = $script:KeptViews[$keepKey]
        if ($kept) {
            try { if (-not $kept.Current.IsOffscreen) { return $kept } } catch { }
            $script:KeptViews.Remove($keepKey)
        }
    }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        try {
            $found = if ($wholeWindow) { Search-Window -Cond $c -Name $Name -Aid $Aid -CT $CT } else { $Parent.FindFirst($TD, $c) }
            if ($found -and $keepKey) { $script:KeptViews[$keepKey] = $found }
            if ($sw.ElapsedMilliseconds -gt 250) {
                Write-Host ("  .. slow UIA search for {0}: {1:N2} s" -f $what, ($sw.ElapsedMilliseconds / 1000)) -ForegroundColor DarkGray
            }
            return $found
        } catch {
            $resp = try { (Get-Process -Id $script:proc.Id -EA Stop).Responding } catch { "unknown" }
            Write-Host ("  !! UIA search for {0} failed after {1:N1} s (attempt {2}), PadForge responding: {3}. {4}" -f $what, ($sw.ElapsedMilliseconds / 1000), $attempt, $resp, $_.Exception.Message) -ForegroundColor Yellow
            Microsoft.PowerShell.Utility\Start-Sleep -Seconds 3
            $sw.Restart()
        }
    }
    return $null
}

function Reset-PadForgeUia {
    # The WPF UIA tree degrades over a long capture run: late FindAlls come back
    # empty for elements that are plainly on screen. The script header has noted
    # this since 2026-07-30 and -SkipToTail exists because of it. The KBM block
    # sits near the end and hit exactly that, scanning 0 slot cards four times
    # over, which cost pad-kbm-preview, pad-kbm-socd and pad-mouse-gestures.
    # A fresh process gets a fresh tree. Settings are already on disk, so this
    # costs a restart and nothing else.
    param([string]$ExePath)
    Write-Host "  restarting PadForge for a fresh UIA tree" -ForegroundColor Cyan
    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone
    Start-Process $ExePath
    $pr = Wait-PadForgeReady
    if (-not $pr) { Write-Host "  !! PadForge did not come back" -ForegroundColor Red; return $false }
    # REBIND THE PROCESS TOO, not just the window. Every modal helper keys
    # on $script:proc.Id: Close-AnyModal filters candidate windows by it,
    # and Get-ForegroundDialogHwnd / Find-DialogHwndByEnum enumerate by it.
    # Leaving it pointed at the process this restart just KILLED makes all
    # three silently find nothing, because no live window carries a dead
    # PID. That is how the Voice Macros modal survived every close attempt
    # across two full runs, disabled the main window, and shipped as six
    # later screenshots while the log read "hwnd not found by enum" and the
    # leak counter read zero. All three restart helpers had it.
    $script:proc = $pr
    $script:hwnd = $pr.MainWindowHandle
    Reset-KnownState
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd)
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 800
    return $true
}

function Get-Count {
    # Set-StrictMode -Version Latest makes a .Count read on anything that is not
    # a collection a TERMINATING error, and UIA hands back such values routinely.
    # This exact trap has now killed three separate runs: at $r.IsEmpty, at
    # (Get-Count $cds), and at (Get-Count $cards) in the KBM block, where the "fix" for the
    # second one was not applied to the third. Count through here, always.
    param($Value)
    if ($null -eq $Value) { return 0 }
    try { return ([object[]]$Value).Length } catch { }
    try { return $Value.Count } catch { }
    return 0
}

function Get-Rect {
    # UIA can hand back a BoundingRectangle that is not a System.Windows.Rect:
    # a stale element, or a virtualized row that scrolled out between the
    # FindFirst and the read. Under Set-StrictMode -Version Latest, reading
    # .IsEmpty off that object is a TERMINATING error, and on 2026-08-09 one
    # stale device card killed a whole capture run at the Logitech G29, taking
    # the last six shots AND the settings restore with it. Every rect read goes
    # through here now. It returns $null rather than throwing, and callers
    # treat $null as "skip this element" instead of dying.
    param($El)
    if (-not $El) { return $null }
    try { $r = $El.Current.BoundingRectangle } catch { return $null }
    if ($null -eq $r) { return $null }
    if ($r -isnot [System.Windows.Rect]) { return $null }
    try { if ($r.IsEmpty) { return $null } } catch { return $null }
    if ($r.Width -le 0 -or $r.Height -le 0) { return $null }
    return $r
}

# The x of the spot in the main window's title bar where the pointer rests
# and the warm-up click lands. PadForge 6 (#574) put the search box at the
# bar's middle, where that spot was: a pointer resting there showed the
# box's hover in every frame, and a click there opens Search. Only the box
# takes the pointer, and the bar between it and the profile pill is empty
# caption (MainWindow.xaml, TitleBar.CenterContent and TrailingContent), so
# the spot is halfway between the two. Both are the window's own children.
# They are found once for each window and their rectangles are read each
# time, since a right-to-left language mirrors the bar. With either one
# unread, the spot is 0.70 of the window's width, where the gap lies on a
# maximized window 2582 pixels wide in a left-to-right language (measured
# 2026-11-13: the box ends at 1527 and the pill starts at 2094).
$script:TitleRestParts = $null
function Get-TitleRestX {
    param($WindowRect)
    $main = [IntPtr]$script:hwnd
    $parts = $script:TitleRestParts
    if (-not $parts -or $parts.Hwnd -ne $main) {
        $parts = @{ Hwnd = $main; Box = $null; Pill = $null }
        try {
            $win = [System.Windows.Automation.AutomationElement]::FromHandle($main)
            $parts.Box = $win.FindFirst($TC, (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "TitleSearchBox")))
            $parts.Pill = $win.FindFirst($TC, (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "ProfilePillStatusBar")))
        } catch { }
        if ($parts.Box -and $parts.Pill) { $script:TitleRestParts = $parts }
    }
    $box = Get-Rect $parts.Box
    $pill = Get-Rect $parts.Pill
    if ($null -ne $box -and $null -ne $pill) {
        # The gap between the two, whichever of them comes first.
        $from = [math]::Min($box.X + $box.Width, $pill.X + $pill.Width)
        $to = [math]::Max($box.X, $pill.X)
        if (($to - $from) -gt 40) { return [int](($from + $to) / 2) }
    }
    return [int]($WindowRect.Left + 0.70 * ($WindowRect.Right - $WindowRect.Left))
}

# Moves the pointer to a spot where it hovers over nothing, after every
# Click-El click and before every frame. Whatever sits under the pointer
# shows it: a button or a tab takes its hover color, a type icon on a card or
# in the sidebar glows and fades back over 1.2 s, and a controller preview
# lights the button or trigger under it (the previews are interactive). On
# 2026-10-23 frames showed a lit trigger: a slot opened then from a click on
# its Home card, and its page put the controller model under that spot.
#
# The spot is in the main window's title bar, on the empty caption between
# the search box and the profile pill (Get-TitleRestX; wpf-ui's TitleBar
# answers WM_NCHITTEST there with HTCAPTION). The pointer
# leaving for its own window's caption sends WM_MOUSELEAVE, and WPF then
# drops the hover (HwndMouseInputProvider.PossiblyDeactivate). A modal
# dialog disables the main window, and a pointer that leaves a dialog for
# its owner keeps the dialog's hover, since WPF expects the owner to take
# the pointer next. With a dialog open, the pointer rests in the dialog's
# own head instead, 20 px down, inside the head's padding and above its
# title: plain client area with nothing under it. A dropdown or popup open
# in the dialog is not the dialog (UiSettle.ActiveDialog).
#
# -Settle is for frames. A hover fades out in up to 1.2 s, so a frame taken
# within 1.4 s of the pointer leaving the content first waits for the box
# around the spot it left to hold still for 120 ms, as long as that is.
function Park-Pointer {
    param([switch]$Settle)
    $main = [IntPtr]$script:hwnd
    if ($main -eq [IntPtr]::Zero) { return }
    $target = $main
    if (-not [Win32]::IsWindowEnabled($main)) {
        $dlg = [UiSettle]::ActiveDialog($main)
        if ($dlg -ne [IntPtr]::Zero) { $target = $dlg }
    }
    $tr = New-Object Win32+RECT
    if (-not [Win32]::GetWindowRect($target, [ref]$tr)) { return }
    $px = [int](($tr.Left + $tr.Right) / 2); $py = $tr.Top + 20
    # The main window's title bar holds the search box at its middle.
    if ($target -eq $main) { $px = Get-TitleRestX $tr }
    $at = [UiSettle]::Cursor()
    if ([math]::Abs($at[0] - $px) -gt 3 -or [math]::Abs($at[1] - $py) -gt 3) {
        $script:PointerLeft = @{ X = $at[0]; Y = $at[1]; Ms = $script:RunClock.ElapsedMilliseconds }
        [Win32]::MoveTo($px, $py)
    }
    if (-not $Settle -or -not $script:PointerLeft) { return }
    $left = 1400 - ($script:RunClock.ElapsedMilliseconds - $script:PointerLeft.Ms)
    if ($left -le 0) { return }
    # The UI thread takes the move in first, so the box is not read before
    # the hover has gone.
    [void][UiSettle]::Wait($main, [math]::Min(300, $left), 20, 48, 0.35)
    $mr = New-Object Win32+RECT
    if (-not [Win32]::GetWindowRect($main, [ref]$mr)) { return }
    $bx = [math]::Max($mr.Left, $script:PointerLeft.X - 150)
    $by = [math]::Max($mr.Top, $script:PointerLeft.Y - 150)
    $bw = [math]::Min($mr.Right, $script:PointerLeft.X + 150) - $bx
    $bh = [math]::Min($mr.Bottom, $script:PointerLeft.Y + 150) - $by
    $left = 1400 - ($script:RunClock.ElapsedMilliseconds - $script:PointerLeft.Ms)
    if ($bw -gt 0 -and $bh -gt 0 -and $left -gt 0) {
        $waited = [UiSettle]::WaitStableBox($bx, $by, $bw, $bh, $left, 120)
        # Something there kept moving: an animation, or a fade that ran to
        # the 1.4 s mark. Logged so a slow spot can be found.
        if ($waited -ge 500) {
            Write-Host ("  .. waited {0} ms for the spot the pointer left ({1},{2}) to hold still" -f $waited, $script:PointerLeft.X, $script:PointerLeft.Y) -ForegroundColor DarkGray
        }
    }
}

# Clicks a point of the screen, then parks the pointer (Park-Pointer) so
# nothing stays lit under it. The press and the release are queued ahead of
# the park's move, and WPF reads a click's position from its own message, so
# the click lands where it was aimed. Every click of this script goes through
# here, Click-El's included.
function Click-At {
    param([int]$X, [int]$Y)
    # A click while another program's window is in front goes to that window.
    $own = [uint32]0
    $front = [uint32]0
    [void][Win32]::GetWindowThreadProcessId([IntPtr]$script:hwnd, [ref]$own)
    [void][Win32]::GetWindowThreadProcessId([Win32]::GetForegroundWindow(), [ref]$front)
    if ($front -ne $own) {
        Write-Host "  !! ANOTHER WINDOW IN FRONT, no click at ($X,$Y)" -ForegroundColor Red
        return
    }
    [Win32]::ClickAt($X, $Y)
    Park-Pointer
}
function Click-El {
    param(
        [System.Windows.Automation.AutomationElement]$El,
        # Was 800. A click needs long enough for the target to react, not
        # long enough to be sure, and several hundred clicks a run made this
        # the single largest line item in the harness's wall clock. Callers
        # that genuinely need longer already pass -Delay explicitly.
        [int]$Delay = 400,
        [string]$Label
    )
    if (-not $El) { Write-Host "  !! NOT FOUND: $Label" -ForegroundColor Red; return $false }
    # Height is checked alongside Width inside Get-Rect. IsEmpty alone does not
    # catch a rect with width but no height, and such an element passed the old
    # guard and got clicked at its top edge, landing on whatever sat above it.
    $r = Get-Rect $El
    if ($null -eq $r) {
        Write-Host "  !! EMPTY BOUNDS: $Label" -ForegroundColor Red; return $false
    }
    $cx = [int]($r.X + $r.Width / 2); $cy = [int]($r.Y + $r.Height / 2)
    $n = if ($Label) { $Label } else { $El.Current.Name }
    Write-Host ("  Click '{0}' at ({1},{2}) [{3}x{4}]" -f $n, $cx, $cy, [int]$r.Width, [int]$r.Height)
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 100
    Click-At ($cx) ($cy)
    Start-Sleep -Milliseconds $Delay
    return $true
}

function Ensure-DeviceAssigned {
    # Driving the Devices page to assign a device is the flakiest chain in this
    # script: scroll the device list, wait for the device's panel to realize,
    # find the chip, click it. The Xbox GIP dummy lost
    # that fight run after run, and pad-impulse-triggers plus
    # pad-lighting-guide-led stayed weeks stale because the tabs they need only
    # appear when that device is selectable in the pad page's Driven by line.
    #
    # An assignment is nothing but UserSetting.MapTo, so write it. The comment
    # further down this script has said to do exactly this since 2026-07-30.
    # MapTo is the ZERO-BASED pad index (InputManager filters on
    # `us.MapTo == slot`), not the UI slot number.
    #
    # Runs with PadForge closed and restarts it, which is the state proven to
    # load settings cleanly.
    # SlotType resolves the pad index by VirtualControllerType instead of
    # trusting a hardcoded number. Home CARD order is type-group order
    # (Xbox, PlayStation, Nintendo, Extended, KBM, MIDI, VR) while PAD INDEX is
    # creation order, and they are not the same: on 2026-08-10 the slots came
    # out 0,1,5,4,2,2, so the KBM slot was pad 3 while its card sat fifth. A
    # mouse mapped to "pad 4" landed on an Extended slot and the Mouse group
    # never appeared. Pass the type and let the file say where it is.
    #
    # PeripheralOutputs, when given, is written into the device's own row in
    # the same save: the record of the lighting and rumble PadForge found on
    # a mouse or keyboard (UserDevice.PeripheralOutputs, #494), which keeps
    # its Lighting and Force Feedback groups up while it is offline.
    param([string]$DeviceNamePart, [int]$PadIndex, [int]$SlotType = -1,
          [string]$XmlPath, [string]$ExePath, [int]$PeripheralOutputs = -1)

    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone

    try {
        $ax = Read-SettingsXml $XmlPath
        $root = $ax.PadForgeSettings

        if ($SlotType -ge 0) {
            # The slot arrays live under AppSettings (SettingsService reads
            # appSettings.SlotControllerTypes). Older files kept them at the
            # root, so look in both. At the root alone this lookup found
            # nothing and fell back to the passed pad index without a word.
            $typesNode = $root.SelectSingleNode("AppSettings/SlotControllerTypes")
            if (-not $typesNode) { $typesNode = $root.SelectSingleNode("SlotControllerTypes") }
            if ($typesNode) {
                $i = 0; $resolved = -1
                foreach ($t in $typesNode.ChildNodes) {
                    if ("$($t.InnerText)".Trim() -eq "$SlotType") { $resolved = $i; break }
                    $i++
                }
                if ($resolved -ge 0) {
                    if ($resolved -ne $PadIndex) {
                        Write-Host "  slot type $SlotType is pad $resolved (not $PadIndex); using $resolved" -ForegroundColor DarkGray
                    }
                    $PadIndex = $resolved
                } else {
                    Write-Host "  !! no slot of type $SlotType in SlotControllerTypes" -ForegroundColor Yellow
                }
            }
        }

        $devsNode = $root.SelectSingleNode("Devices")
        if (-not $devsNode) { Write-Host "  !! no <Devices> node" -ForegroundColor Red; Start-Process $ExePath; return $false }
        $dev = $null
        foreach ($d in $devsNode.ChildNodes) {
            $nameNode = $d.SelectSingleNode("InstanceName")
            if ($nameNode -and $nameNode.InnerText -like "*$DeviceNamePart*") { $dev = $d; break }
        }
        if (-not $dev) { Write-Host "  !! device '$DeviceNamePart' not in <Devices>" -ForegroundColor Red; Start-Process $ExePath; return $false }

        $guid = $dev.SelectSingleNode("InstanceGuid").InnerText
        $pguidNode = $dev.SelectSingleNode("ProductGuid")
        $pguid = if ($pguidNode) { $pguidNode.InnerText } else { $guid }
        $iname = $dev.SelectSingleNode("InstanceName").InnerText

        $outputsChanged = $false
        if ($PeripheralOutputs -ge 0) {
            # Every row PadForge writes carries the element, an int it always
            # serializes, so a row without one is not a row this can trust.
            $po = $dev.SelectSingleNode("PeripheralOutputs")
            if (-not $po) { Write-Host "  !! '$iname' has no <PeripheralOutputs>" -ForegroundColor Red; Start-Process $ExePath; return $false }
            if ($po.InnerText -ne "$PeripheralOutputs") { $po.InnerText = "$PeripheralOutputs"; $outputsChanged = $true }
        }

        $usNode = $root.SelectSingleNode("UserSettings")
        if (-not $usNode) { $usNode = $ax.CreateElement("UserSettings"); $root.AppendChild($usNode) | Out-Null }

        # Already mapped to this pad? Nothing to do but the outputs record.
        foreach ($st in $usNode.ChildNodes) {
            $g = $st.SelectSingleNode("InstanceGuid"); $mt = $st.SelectSingleNode("MapTo")
            if ($g -and $mt -and $g.InnerText -eq $guid -and [int]$mt.InnerText -eq $PadIndex) {
                Write-Host "  '$iname' already mapped to pad $PadIndex"
                if ($outputsChanged) {
                    $kept = Save-SettingsXml $ax $XmlPath
                    Write-Host "  wrote the outputs record of '$iname' (the file before that write: $kept)" -ForegroundColor Green
                }
                # The app was killed above, so this is a restart like any
                # other and the handles must follow it. Returning with the old
                # hwnd left every later UIA call on a dead window, and the next
                # FromHandle threw "Unrecognized error" (2026-09-22).
                return (Reset-PadForgeUia -ExePath $ExePath)
            }
        }

        # Clone an existing row so every field the serializer expects is present.
        $template = $usNode.FirstChild
        if (-not $template) {
            # A focused run skips the UI assignment block, so the regenerated
            # file can have NO rows to clone and the hand-built branch below
            # is all that is left. That branch produced a row the pad page's
            # device dropdown never listed, while the same call in a full run
            # (where a row existed to clone) worked. Rather than keep guessing
            # which field the loader wants, borrow a real row from the
            # OWNER'S BACKUP, which is a file the app itself wrote.
            try {
                $bakPath = "$XmlPath.bak"
                if (Test-Path $bakPath) {
                    $bx = Read-SettingsXml $bakPath
                    $bTpl = $bx.PadForgeSettings.SelectSingleNode("UserSettings/Setting")
                    if ($bTpl) {
                        $template = $ax.ImportNode($bTpl, $true)
                        Write-Host "  (no row to clone; borrowed the shape of one from the backup)" -ForegroundColor DarkGray
                    }
                }
            } catch { }
        }
        if ($template) {
            $row = $template.CloneNode($true)
            foreach ($pair in @(@("InstanceGuid", $guid), @("ProductGuid", $pguid),
                                @("InstanceName", $iname), @("ProductName", $iname),
                                @("MapTo", "$PadIndex"))) {
                $n = $row.SelectSingleNode($pair[0])
                if ($n) { $n.InnerText = $pair[1] }
            }
        } else {
            # DECLARED ORDER, NOT A CONVENIENT ONE. UserSetting.cs declares
            # InstanceGuid, InstanceName, ProductGuid, ProductName, MapTo, and
            # XmlSerializer reads a sequence in declared order: the old list
            # put ProductGuid second, so a hand-built row deserialized wrong
            # and the assignment vanished on load. It only ever showed up in a
            # focused run, because a full run has existing rows to clone and
            # never reaches this branch. That is how "mapped X to pad N by
            # XML" printed while the pad page's device dropdown came back
            # empty.
            $row = $ax.CreateElement("Setting")
            foreach ($pair in @(@("InstanceGuid", $guid), @("InstanceName", $iname),
                                @("ProductGuid", $pguid), @("ProductName", $iname),
                                @("MapTo", "$PadIndex"), @("IsEnabled", "true"))) {
                $e = $ax.CreateElement($pair[0]); $e.InnerText = $pair[1]; $row.AppendChild($e) | Out-Null
            }
            Write-Host "  (no existing <Setting> to clone; built one in declared order)" -ForegroundColor DarkGray
        }
        $usNode.AppendChild($row) | Out-Null
        $kept = Save-SettingsXml $ax $XmlPath
        Write-Host "  mapped '$iname' to pad $PadIndex by XML (the file before that write: $kept)" -ForegroundColor Green
    } catch {
        Write-Host "  !! assignment write failed: $($_.Exception.Message)" -ForegroundColor Red
        Start-Process $ExePath
        return $false
    }

    Start-Process $ExePath
    $pr = Wait-PadForgeReady
    if (-not $pr) { Write-Host "  !! PadForge did not come back up" -ForegroundColor Red; return $false }
    # REBIND THE PROCESS TOO, not just the window. Every modal helper keys
    # on $script:proc.Id: Close-AnyModal filters candidate windows by it,
    # and Get-ForegroundDialogHwnd / Find-DialogHwndByEnum enumerate by it.
    # Leaving it pointed at the process this restart just KILLED makes all
    # three silently find nothing, because no live window carries a dead
    # PID. That is how the Voice Macros modal survived every close attempt
    # across two full runs, disabled the main window, and shipped as six
    # later screenshots while the log read "hwnd not found by enum" and the
    # leak counter read zero. All three restart helpers had it.
    $script:proc = $pr
    $script:hwnd = $pr.MainWindowHandle
    Reset-KnownState
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd)
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 800
    return $true
}

# The 4.3.2 audio DSP chain (#347) renders on the DualSense's Audio group below
# Output Path, and the EQ rows and curve render only while the EQ is ON with
# bands authored. A scroll-down shot of the stock tab would show an empty
# curve and no rows, which is the "captured whatever was on screen" failure
# this harness is built to refuse. Per-device settings are one <Config>
# attribute row keyed by SlotIndex + DeviceGuid, so write the EQ the way the
# assignments are written: with the app closed, then restart. The synthetic
# DualSense carries a fixed guid. Jan Meier crossfeed (level 7) plus a
# four-band correction in AutoEq's own shape, and the limiter at its default.
function Seed-AudioDsp {
    param([string]$DeviceGuid, [string]$DeviceNamePart, [int]$PadIndex, [string]$XmlPath, [string]$ExePath)
    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone
    try {
        $ax = Read-SettingsXml $XmlPath
        $root = $ax.PadForgeSettings
        # Resolve the guid from the device list by NAME when asked. The
        # synthetic DualSense carries a fixed guid, but on a machine where the
        # owner's real pad is already cached the injector skips the synthetic
        # one ("already enumerated, synthetic skipped") and the slot holds the
        # REAL pad's guid instead. A seed keyed to the synthetic guid then
        # lands on a device that is not on the slot and the shot shows the
        # chain switched off, which is what the first three attempts did.
        if ($DeviceNamePart) {
            $devsNode = $root.SelectSingleNode("Devices")
            if ($devsNode) {
                foreach ($d in $devsNode.ChildNodes) {
                    $nameNode = $d.SelectSingleNode("InstanceName")
                    if ($nameNode -and $nameNode.InnerText -like "*$DeviceNamePart*") {
                        $DeviceGuid = $d.SelectSingleNode("InstanceGuid").InnerText
                        Write-Host "  DSP seed: resolved '$DeviceNamePart' to $($DeviceGuid.Substring(0,8))" -ForegroundColor DarkGray
                        break
                    }
                }
            }
        }
        # The regenerated capture file has no <DeviceSlotConfigs> at all until
        # some per-device card is touched (the first full run bailed here with
        # "no <DeviceSlotConfigs> node" and photographed an empty chain). Create
        # the container and the row. Every attribute the serializer reads has
        # a default, so a row carrying only the keys and the DSP attributes
        # loads as a stock config plus the EQ.
        # DeviceSlotConfigs is a child of <AppSettings>, not of the root.
        # The serializer's AppSettingsData owns the bag ([XmlArray
        # "DeviceSlotConfigs"] on AppSettingsData, reached through
        # PadForgeSettings/AppSettings). Writing it at the root created a
        # node the loader never reads, so the seed landed in the file and
        # the app came up with the chain off, twice, while the log reported
        # success. The 1u rule in reverse: the artifact LOOKED right.
        $appNode = $root.SelectSingleNode("AppSettings")
        if (-not $appNode) { Write-Host "  !! no <AppSettings> node" -ForegroundColor Red; Start-Process $ExePath; Wait-PadForgeReady | Out-Null; return $false }
        $cfgs = $appNode.SelectSingleNode("DeviceSlotConfigs")
        if (-not $cfgs) {
            $cfgs = $ax.CreateElement("DeviceSlotConfigs")
            $appNode.AppendChild($cfgs) | Out-Null
            Write-Host "  created <AppSettings>/<DeviceSlotConfigs>" -ForegroundColor DarkGray
        }
        $row = $null
        foreach ($c in $cfgs.ChildNodes) {
            if ($c.GetAttribute("DeviceGuid") -eq $DeviceGuid -and $c.GetAttribute("SlotIndex") -eq "$PadIndex") { $row = $c; break }
        }
        if (-not $row) {
            $tpl = $cfgs.FirstChild
            if ($tpl) {
                # Clone an existing row so every attribute is present.
                $row = $tpl.CloneNode($true)
            } else {
                $row = $ax.CreateElement("Config")
            }
            $row.SetAttribute("SlotIndex", "$PadIndex")
            $row.SetAttribute("DeviceGuid", $DeviceGuid)
            $cfgs.AppendChild($row) | Out-Null
        }
        $row.SetAttribute("AudioCrossfeedLevel", "7")
        $row.SetAttribute("AudioEqEnabled", "true")
        $row.SetAttribute("AudioEqPreampDb", "-4.5")
        $row.SetAttribute("AudioEqBands", "LSC:105:5.5:0.7:1|PK:1050:-3.5:1.2:1|PK:3200:2.5:2:1|HSC:8000:-2:0.7:1")
        $row.SetAttribute("AudioLimiterEnabled", "true")
        $kept = Save-SettingsXml $ax $XmlPath
        Write-Host "  seeded audio DSP (crossfeed + 4-band EQ) on pad $PadIndex / $($DeviceGuid.Substring(0,8)) (the file before that write: $kept)" -ForegroundColor Green
    } catch {
        Write-Host "  !! audio DSP seed failed: $($_.Exception.Message)" -ForegroundColor Red
        Start-Process $ExePath; Wait-PadForgeReady | Out-Null
        return $false
    }
    Start-Process $ExePath
    $pr = Wait-PadForgeReady
    if (-not $pr) { Write-Host "  !! PadForge did not come back up" -ForegroundColor Red; return $false }
    # Rebind process + window + UIA root, exactly as Ensure-DeviceAssigned
    # does and for the same reason: every modal helper keys on $script:proc.Id.
    $script:proc = $pr
    $script:hwnd = $pr.MainWindowHandle
    Reset-KnownState
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd)
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 800
    return $true
}

# Author the two SLOT-scoped structures the 4.4.0 shots need, into an
# already-open settings document, for the Xbox slot (pad index 0, the slot
# every injected macro rides).
#
#   1. A shift layer. macro-switch-layer photographs the SwitchLayer action's
#      layer dropdown, and that dropdown lists the layers the slot DECLARES.
#      Without an activator the slot declares none, so the shot would be an
#      action editor offering only Base, which is not what the page documents.
#   2. A radial menu whose second cell is bound to a macro by name
#      (MenuItemDefinition.MacroName), for menu-macro-cell.
#
# Both live on the MappingSet, and SlotMappingSets is indexed by PAD INDEX,
# so element 0 is the Xbox slot. Both DTOs are all-attribute
# (ShiftActivator.cs, MenuDefinitionEntry.cs), and XmlSerializer matches
# attributes by NAME rather than by position, so unlike the macro elements
# these carry no ordering hazard. Idempotent: a second call finds them and
# leaves them alone.
#
# Set-MouseSteeringRow, above it, holds one row more that is staged for one
# frame alone. Slot 0's Left Stick X reads the merged mouse's Mouse Travel X
# with Centering on Spring while $script:MouseSteering is set
# (Capture-MouseSteering). The first write after that gives the row its own
# sources back.
$script:MouseSteering = $false
$script:SteeredRowBefore = $null
function Set-MouseSteeringRow {
    param([xml]$Doc, $Set)
    $row = $Set.SelectSingleNode("Row[@Target='LeftThumbAxisX' and @LayerMask='Base']")
    if (-not $script:MouseSteering) {
        if ($row -and $null -ne $script:SteeredRowBefore) {
            $row.InnerXml = $script:SteeredRowBefore
            Write-Host "  slot 0 Left Stick X: its own sources are back"
        }
        $script:SteeredRowBefore = $null
        return
    }
    $mouse = $null
    foreach ($d in $Doc.PadForgeSettings.SelectNodes("Devices/Device")) {
        $n = $d.SelectSingleNode("InstanceName")
        if ($n -and $n.InnerText -like "*All Mice (Merged)*") { $mouse = $d.SelectSingleNode("InstanceGuid").InnerText; break }
    }
    if (-not $row -or -not $mouse) {
        Write-Host "  !! slot 0 has no Left Stick X row, or the list has no merged mouse -- pad-mouse-steering has no row to show" -ForegroundColor Red
        return
    }
    if ($null -eq $script:SteeredRowBefore) { $script:SteeredRowBefore = $row.InnerXml }
    $row.InnerXml = ""
    $src = $Doc.CreateElement("Source")
    $src.SetAttribute("DeviceGuid", $mouse)
    $src.SetAttribute("Kind", "Direct")
    $src.SetAttribute("Descriptor", "Mouse Travel X")
    $src.SetAttribute("ParamTravelCentering", "Spring")
    $row.AppendChild($src) | Out-Null
    Write-Host "  slot 0 Left Stick X: Mouse Travel X, Centering on Spring" -ForegroundColor Green
}
function Write-SlotStructures {
    param([xml]$Doc)
    $setsNode = $Doc.PadForgeSettings.SelectSingleNode("SlotMappingSets")
    if (-not $setsNode) {
        Write-Host "  !! no <SlotMappingSets> node -- SKIPPING the Aim shift layer AND the macro-cell menu" -ForegroundColor Red
        Write-Host "  !! macro-switch-layer and menu-macro-cell cannot be captured without them" -ForegroundColor Red
        return $false
    }
    $sets = @($setsNode.SelectNodes("MappingSet"))
    if ((Get-Count $sets) -lt 1) {
        Write-Host "  !! <SlotMappingSets> is empty -- SKIPPING the Aim shift layer AND the macro-cell menu" -ForegroundColor Red
        Write-Host "  !! macro-switch-layer and menu-macro-cell cannot be captured without them" -ForegroundColor Red
        return $false
    }
    $set = $sets[0]

    if ($set.SelectSingleNode("ShiftActivator[@LayerMask='Aim']")) {
        Write-Host "  Aim shift layer already on slot 0"
    } else {
        $sa = $Doc.CreateDocumentFragment()
        # Hold on the left shoulder, overlaying Base rather than replacing it,
        # which is the shape a scoped macro is documented against.
        $sa.InnerXml = '<ShiftActivator DeviceGuid="" Descriptor="Button 4" Mode="Hold" LayerMask="Aim" LayerName="Aim" InheritUnmapped="true" Color="#F2792B" />'
        $set.AppendChild($sa) | Out-Null
        Write-Host "  wrote the Aim shift layer onto slot 0" -ForegroundColor Green
    }

    if ($set.SelectSingleNode("Menu")) {
        Write-Host "  slot 0 already carries a menu"
    } else {
        # Radial, four ring cells, no center (HasCenter false, so index 0 is
        # unused and the ring is 1..4). Cell 2 is the macro cell: it names
        # "Quick Combo", which is macro 1 above, so the picker resolves it
        # instead of showing the "(no such macro)" stale form.
        $menuXml = @'
<Menu DeviceGuid="" MenuId="1" Name="Combat Wheel" Kind="Radial" HostDescriptor="Gamepad RightStick" HostHalf="0" CustomXDescriptor="" CustomYDescriptor="" ClickDescriptor="" LayerMask="" FireType="Click" CellCount="4" HasCenter="false" ShowLabels="true" PosXPercent="50" PosYPercent="50" ScalePercent="100" OpacityPercent="90" EngageDeadzonePercent="25" SensitivityPercent="100" Enabled="true">
  <Item Index="1" Label="Reload" VirtualKey="82" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
  <Item Index="2" Label="Quick Combo" VirtualKey="0" XboxButtons="0" ExtendedButton="0" MacroName="Quick Combo" Icon="" />
  <Item Index="3" Label="Crouch" VirtualKey="0" XboxButtons="64" ExtendedButton="0" MacroName="" Icon="" />
  <Item Index="4" Label="Map" VirtualKey="77" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
</Menu>
'@
        $mf = $Doc.CreateDocumentFragment()
        $mf.InnerXml = $menuXml.Trim()
        $set.AppendChild($mf) | Out-Null
        Write-Host "  wrote the Combat Wheel menu (cell 2 bound to the Quick Combo macro) onto slot 0" -ForegroundColor Green
    }

    # The two 5.3.0 menu styles, after the Combat Wheel, so the menu editor
    # lists three menus and pad-menus-keyboard and pad-menus-hotbar each open
    # their own (Capture-MenuShots). Neither can open during the run:
    # the keyboard (#566) has no Opens With input, and the hotbar's controls
    # fall back to the D-pad of devices that send nothing. Hotbar cells
    # number from 0 (MenuHotbar.Step).
    if ($set.SelectSingleNode("Menu[@Name='Text Chat']")) {
        Write-Host "  slot 0 already carries the Text Chat keyboard"
    } else {
        $kf = $Doc.CreateDocumentFragment()
        $kf.InnerXml = '<Menu DeviceGuid="" MenuId="2" Name="Text Chat" Kind="Keyboard" KeyboardLayout="Grid" HostDescriptor="Gamepad LeftStick" LayerMask="" FireType="Click" PosXPercent="50" PosYPercent="70" ScalePercent="100" OpacityPercent="90" Suggestions="true" FunctionRow="false" Enabled="true" />'
        $set.AppendChild($kf) | Out-Null
        Write-Host "  wrote the Text Chat keyboard menu onto slot 0" -ForegroundColor Green
    }
    if ($set.SelectSingleNode("Menu[@Name='Ability Bar']")) {
        Write-Host "  slot 0 already carries the Ability Bar hotbar"
    } else {
        $hotbarXml = @'
<Menu DeviceGuid="" MenuId="3" Name="Ability Bar" Kind="Hotbar" HostDescriptor="Gamepad DPad" LayerMask="" FireType="Click" CellCount="6" ShowLabels="true" PosXPercent="50" PosYPercent="85" ScalePercent="100" OpacityPercent="90" HotbarWrap="false" HotbarDismissOnFire="true" HotbarRecenter="true" Enabled="true">
  <Item Index="0" Label="Potion" VirtualKey="49" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
  <Item Index="1" Label="Shield" VirtualKey="50" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
  <Item Index="2" Label="Dash" VirtualKey="51" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
  <Item Index="3" Label="Fireball" VirtualKey="52" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
  <Item Index="4" Label="Mount" VirtualKey="53" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
  <Item Index="5" Label="Map" VirtualKey="77" XboxButtons="0" ExtendedButton="0" MacroName="" Icon="" />
</Menu>
'@
        $hf = $Doc.CreateDocumentFragment()
        $hf.InnerXml = $hotbarXml.Trim()
        $set.AppendChild($hf) | Out-Null
        Write-Host "  wrote the Ability Bar hotbar onto slot 0" -ForegroundColor Green
    }

    # A cell that opens another menu (#630): the Combat Wheel's fourth cell
    # opens the Ability Bar, menu 3, for menu-open-menu-cell. Set on every
    # pass, since a staged file made before #630 holds the wheel without it.
    $openCell = $set.SelectSingleNode("Menu[@Name='Combat Wheel']/Item[@Index='4']")
    if ($openCell) {
        $openCell.SetAttribute("Label", "Abilities")
        $openCell.SetAttribute("VirtualKey", "0")
        $openCell.SetAttribute("OpenMenuId", "3")
        Write-Host "  slot 0 Combat Wheel: the Abilities cell opens the Ability Bar" -ForegroundColor Green
    }

    # Opens With (#603): the Combat Wheel opens with the right shoulder and Y
    # held together, and the Ability Bar's Show or Hide is View and Menu held
    # together, so pad-menus and pad-menus-hotbar show a two-input Opens With
    # row. Set on every pass, since a staged file made before #603 already
    # holds both menus without them. Button 5 is the right shoulder, 3 is Y,
    # 6 is View and 7 is Menu (SourceCoercion's gamepad names). Every device
    # on slot 0 is offline, so neither menu opens during the run.
    foreach ($open in @(@("Combat Wheel", "Button 5", "Button 3"), @("Ability Bar", "Button 7", "Button 6"))) {
        $menu = $set.SelectSingleNode("Menu[@Name='$($open[0])']")
        if (-not $menu) { continue }
        $menu.SetAttribute("OpenDescriptor", $open[1])
        $menu.SetAttribute("OpenAndDescriptor", $open[2])
        Write-Host "  slot 0 $($open[0]): Opens With $($open[1]) and $($open[2])" -ForegroundColor Green
    }

    # Three mapping editors, written as data so each shot opens on a row
    # that already holds its setting. The editors' combos sit in the pad
    # page tab body, which this harness cannot drive (the 4.4.0 Stick Trim
    # shot typed into the wrong row's combo). Descriptors are the auto-map's
    # own: Axis 2 and Axis 5 are the triggers, Axis 4 is Right Stick Y,
    # Button 4 and Button 5 are the shoulders.
    #   Slot 0, Left Trigger: Stick Trim. The last source is the trim
    #   stick (features/mappings.md), so it becomes the first device's
    #   Right Stick Y.
    $lt = $set.SelectSingleNode("Row[@Target='LeftTrigger' and @LayerMask='Base']")
    $ltSrc = if ($lt) { @($lt.SelectNodes("Source")) } else { @() }
    # The auto-map gives the row one source for each device assigned through
    # the Devices page. A staging that put one such device on the slot leaves
    # one source, so the trim stick's source is made from it: the same
    # device's, on the row's second line.
    if ((Get-Count $ltSrc) -eq 1) {
        $lt.AppendChild($ltSrc[0].CloneNode($true)) | Out-Null
        $ltSrc = @($lt.SelectNodes("Source"))
        Write-Host "  slot 0 Left Trigger had one source, so a second was made from it for the trim stick"
    }
    if ((Get-Count $ltSrc) -ge 2) {
        $ltSrc[-1].SetAttribute("DeviceGuid", $ltSrc[0].GetAttribute("DeviceGuid"))
        $ltSrc[-1].SetAttribute("Descriptor", "Axis 4")
        $lt.SetAttribute("CombineMode", "StickTrim")
        Write-Host "  slot 0 Left Trigger: Stick Trim, trimmed by Right Stick Y" -ForegroundColor Green
    } else {
        Write-Host "  !! slot 0 Left Trigger has $(Get-Count $ltSrc) source(s), Stick Trim needs two -- pad-stick-trim shows no strip" -ForegroundColor Red
    }
    #   Slot 0, Right Trigger: the primary source reads as Rapid Trigger.
    $rt = $set.SelectSingleNode("Row[@Target='RightTrigger' and @LayerMask='Base']")
    $rtSrc = if ($rt) { $rt.SelectSingleNode("Source") } else { $null }
    if ($rtSrc) {
        $rtSrc.SetAttribute("Kind", "RapidTrigger")
        Write-Host "  slot 0 Right Trigger: Rapid Trigger" -ForegroundColor Green
    } else {
        Write-Host "  !! no slot 0 Right Trigger source -- mapping-rapid-trigger shows Direct" -ForegroundColor Red
    }
    #   Slot 0, Right Stick X: the first source holds what an import writes
    #   on a source (features/mappings.md, Source shaping): a curve, an outer
    #   range, an anti-deadzone, a round deadzone with an inner radius, and
    #   two inputs it waits on, Button 5 (the right shoulder) and Button 8.
    #   Its line then shows Only While, And While and the five shaping rows
    #   for mapping-source-shaping.
    $rx = $set.SelectSingleNode("Row[@Target='RightThumbAxisX' and @LayerMask='Base']")
    $rxSrc = if ($rx) { $rx.SelectSingleNode("Source") } else { $null }
    if ($rxSrc) {
        $rxSrc.SetAttribute("ParamCurveExponent", "1.5")
        $rxSrc.SetAttribute("ParamRangeOuter", "0.9")
        $rxSrc.SetAttribute("ParamAntiDeadzone", "0.08")
        $rxSrc.SetAttribute("ParamStickDeadZoneShape", "2")
        $rxSrc.SetAttribute("ParamStickDeadZoneInner", "0.12")
        $rxSrc.SetAttribute("GateDescriptor", "Button 5")
        $rxSrc.SetAttribute("Gate2Descriptor", "Button 8")
        Write-Host "  slot 0 Right Stick X: a source with shaping and two gates" -ForegroundColor Green
    } else {
        Write-Host "  !! no slot 0 Right Stick X source -- mapping-source-shaping shows no shaping rows" -ForegroundColor Red
    }
    Set-MouseSteeringRow -Doc $Doc -Set $set
    #   Slot 1 (PlayStation), Motion Roll: R1 rolls right and L1, inverted,
    #   rolls left, the pair "+ Opposite Direction" builds. Two sources
    #   keep the row out of the compact trivial rendering, so selecting it
    #   from the keyboard opens its editor. A new Row goes after the last
    #   Row: XmlSerializer reads MappingSet's elements in declared order.
    if ((Get-Count $sets) -ge 2) {
        $ps = $sets[1]
        # The app saves a PlayStation slot's Motion rows even while they are
        # empty, so the row is usually there already with no Source in it:
        # fill it rather than skip it, which is what the first 5.0.0 run did.
        $roll = $ps.SelectSingleNode("Row[@Target='MotionRoll' and @LayerMask='Base']")
        if ($roll -and $roll.SelectSingleNode("Source")) {
            Write-Host "  slot 1 Motion Roll already has sources"
        } else {
            $l1 = $ps.SelectSingleNode("Row[@Target='LeftShoulder' and @LayerMask='Base']")
            $r1 = $ps.SelectSingleNode("Row[@Target='RightShoulder' and @LayerMask='Base']")
            $l1s = if ($l1) { $l1.SelectSingleNode("Source") } else { $null }
            $r1s = if ($r1) { $r1.SelectSingleNode("Source") } else { $null }
            if ($l1s -and $r1s) {
                if (-not $roll) {
                    $roll = $l1.CloneNode($false)
                    $roll.SetAttribute("Target", "MotionRoll")
                    $ps.InsertAfter($roll, @($ps.SelectNodes("Row"))[-1]) | Out-Null
                }
                $roll.AppendChild($r1s.CloneNode($true)) | Out-Null
                $opp = $l1s.CloneNode($true)
                $opp.SetAttribute("Invert", "true")
                $roll.AppendChild($opp) | Out-Null
                Write-Host "  slot 1 Motion Roll: R1, and L1 inverted" -ForegroundColor Green
            } else {
                Write-Host "  !! slot 1 has no shoulder rows to build Motion Roll from -- mapping-motion-rows shows an empty row" -ForegroundColor Red
            }
        }
    }
    return $true
}

# Clear the assignment-prompt banner (#the Settings card of the same name).
# It appears under the device bar whenever a device connects while a slot's
# page is open, which is exactly what happens seconds after every restart
# this harness makes, and it sits ACROSS THE TOP of the pad page. One
# shipped in the 4.4.0 Valve frames reading "Microphone Array (Realtek(R)
# Audio) just connected". Not Now dismisses that device for that slot for
# the rest of the session and assigns nothing.
function Dismiss-AssignBanner {
    # The offer banner is a row of the controller page itself, and its Not
    # Now button is one of the page's own children in the UI Automation
    # tree. A search of every element of the page for a button the run
    # seldom shows read the whole page twice, about a second each on the
    # mapping list, ten times a run.
    $notNow = New-Object System.Windows.Automation.AndCondition(@(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, "Not Now")),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button))))
    $btn = $null
    $pageView = $null
    try { $pageView = $script:uiaWin.FindFirst([System.Windows.Automation.TreeScope]::Children,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "PadPageView"))) } catch { }
    if ($pageView) {
        try { $btn = $pageView.FindFirst([System.Windows.Automation.TreeScope]::Children, $notNow) } catch { }
    }
    if ($btn) {
        Click-El $btn -Label "Not Now (assignment prompt)" -Delay 700 | Out-Null
        Start-Sleep -Milliseconds 400
        return $true
    }
    return $false
}

# The run seeds the three assignment prompts OFF (see the AppSettings
# seeding). Three Settings frames, all in the Input group, show the card that
# governs them, and those frames have to show the defaults, which are on.
# Cap sets the three boxes
# for each of those frames and back after it. No pad page and no Home is
# open on Settings, so turning them on shows no offer, and Home's offer is
# withdrawn when its box goes off again. Every box is found before any is
# toggled: a change autosaves after 2 s of quiet and writes "Settings saved"
# on the message line, so the frame has to be taken inside that window.
# Returns $false unless every box reached the wanted state.
$script:AssignOfferFrames = @("settings-input-engine", "settings-assignment-prompts",
                              "settings-battery-alerts")
$script:AssignBoxes = @()
$script:AssignBoxesHwnd = [IntPtr]::Zero
function Set-AssignOfferBoxes {
    param([bool]$On)
    $want = if ($On) { [System.Windows.Automation.ToggleState]::On } else { [System.Windows.Automation.ToggleState]::Off }
    # The three boxes are found once for each window and kept: three frames
    # set them and set them back, and each search by name costs about 2 s on
    # the Settings page while the engine runs. A kept box that no longer
    # answers is looked up again.
    $boxes = @()
    if ($script:AssignBoxesHwnd -eq [IntPtr]$script:hwnd -and (Get-Count $script:AssignBoxes) -eq 3) {
        try { foreach ($cb in $script:AssignBoxes) { [void]$cb.Current.Name }; $boxes = $script:AssignBoxes } catch { $boxes = @() }
    }
    if ((Get-Count $boxes) -ne 3) {
        $boxes = @()
        foreach ($label in @("Offer New Devices to the Open Virtual Controller",
                             "Offer Any Connecting Device When the Open Virtual Controller Has No Devices",
                             "Offer New Devices on Home")) {
            $cb = Find-UIA -Name $label -CT ([System.Windows.Automation.ControlType]::CheckBox)
            if (-not $cb) {
                Write-Host "  !! assignment prompt box '$label' not found" -ForegroundColor Red
                return $false
            }
            $boxes += $cb
        }
        $script:AssignBoxes = $boxes
        $script:AssignBoxesHwnd = [IntPtr]$script:hwnd
    }
    try {
        foreach ($cb in $boxes) {
            $tp = $cb.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
            if ($tp.Current.ToggleState -ne $want) { $tp.Toggle() }
        }
        Start-Sleep -Milliseconds 300
        foreach ($cb in $boxes) {
            $tp = $cb.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
            if ($tp.Current.ToggleState -ne $want) {
                Write-Host "  !! assignment prompt box '$($cb.Current.Name)' did not reach $want" -ForegroundColor Red
                return $false
            }
        }
    } catch {
        Write-Host "  !! assignment prompt boxes: $($_.Exception.Message)" -ForegroundColor Red
        return $false
    }
    return $true
}

# Wait for the input engine to be FORGING before a preview capture. A
# stopped engine draws an inert schematic and a 0 Hz rate, and the 4.4.0
# Valve frames shipped exactly that. The sidebar's foot carries the word
# as its own Text peer while the pane is open, and so does Home's engine
# card.
function Wait-EngineForging {
    param([int]$TimeoutSec = 25)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    while ((Get-Date) -lt $deadline) {
        if (Find-UIA -Name "Forging") { return $true }
        Start-Sleep -Milliseconds 800
    }
    Write-Host "  !! the engine is not forging; a preview taken now would be inert" -ForegroundColor Red
    return $false
}

# Read the preset the pad page is ACTUALLY showing. Writing the id into the
# settings file and reading the file back proves only what is on disk: the
# 4.4.0 run did exactly that, reported "preset survived the load", and then
# photographed a slot still on the built-in Custom profile with no Valve
# body in it. The control is the only witness that counts.
function Get-PresetText {
    $padPage = Find-UIA -Aid "PadPageView"
    if (-not $padPage) { return $null }
    foreach ($aid in @("HMaestroProfileCombo", "KbmSurfacesCombo")) {
        $cb = Find-UIA -Parent $padPage -Aid $aid
        if (-not $cb) { continue }
        try {
            $v = $cb.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).Current.Value
            if ($v) { return "$v" }
        } catch {}
        try {
            $sel = $cb.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ((Get-Count $sel) -gt 0) { return "$($sel[0].Current.Name)" }
        } catch {}
        # Last resort: the collapsed combo's own Name is the selected text
        # on a WPF ComboBoxAutomationPeer.
        try { if ($cb.Current.Name) { return "$($cb.Current.Name)" } } catch {}
    }
    return $null
}

# Put a HIDMaestro profile on a slot by writing it, not by picking it.
#
# The Extended picker holds the whole Extended catalog, 220-plus entries,
# and a WPF ComboBox VIRTUALIZES that list: only the couple of dozen
# realized rows expose ListItem peers, so a UIA search for an entry deep in
# the alphabet finds nothing and reports "not in the picker" about a profile
# that is plainly in it. Both Valve shots failed that way. The preset is one
# string in the settings file, AppSettings/SlotProfileIds indexed by PAD
# index, so write it with the app closed and restart, the same shape
# Ensure-DeviceAssigned and Seed-AudioDsp use for their state.
function Set-SlotPreset {
    # -ClearCustomize turns the slot's Extended Customize off. A preset
    # change keeps Customize as it was (PadViewModel), and the Extended
    # block's Custom preset turns it on, so a Valve persona picked after it
    # came up customized: a combination the shots must not show.
    param([int]$PadIndex, [string]$ProfileId, [string]$XmlPath, [string]$ExePath, [switch]$ClearCustomize)

    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone
    try {
        $px = Read-SettingsXml $XmlPath
        $appNode = $px.PadForgeSettings.SelectSingleNode("AppSettings")
        if (-not $appNode) { Write-Host "  !! no <AppSettings> node" -ForegroundColor Red; Start-Process $ExePath; Wait-PadForgeReady | Out-Null; return $false }
        $idsNode = $appNode.SelectSingleNode("SlotProfileIds")
        if (-not $idsNode) { Write-Host "  !! no <SlotProfileIds> node" -ForegroundColor Red; Start-Process $ExePath; Wait-PadForgeReady | Out-Null; return $false }
        $ids = @($idsNode.SelectNodes("Id"))
        if ((Get-Count $ids) -le $PadIndex) {
            Write-Host "  !! <SlotProfileIds> has $(Get-Count $ids) entries, need index $PadIndex" -ForegroundColor Red
            Start-Process $ExePath; Wait-PadForgeReady | Out-Null; return $false
        }
        $slot = $ids[$PadIndex]
        # The empty entries are written as xsi:nil, which keeps the element
        # empty however much text is put in it. Drop the attribute first.
        $nil = $slot.Attributes["nil", "http://www.w3.org/2001/XMLSchema-instance"]
        if ($nil) { $slot.Attributes.Remove($nil) | Out-Null }
        $slot.InnerText = $ProfileId
        if ($ClearCustomize) {
            $cfg = $appNode.SelectSingleNode("ExtendedConfigs/Config[@SlotIndex='$PadIndex']")
            if ($cfg) {
                $cfg.SetAttribute("Customize", "false")
                Write-Host "  slot $PadIndex Customize turned off" -ForegroundColor Green
            }
        }
        $kept = Save-SettingsXml $px $XmlPath
        Write-Host "  set slot $PadIndex preset to '$ProfileId' by XML (the file before that write: $kept)" -ForegroundColor Green
    } catch {
        Write-Host "  !! preset write failed: $($_.Exception.Message)" -ForegroundColor Red
        Start-Process $ExePath; Wait-PadForgeReady | Out-Null
        return $false
    }

    Start-Process $ExePath
    $pr = Wait-PadForgeReady
    if (-not $pr) { Write-Host "  !! PadForge did not come back up" -ForegroundColor Red; return $false }
    $script:proc = $pr
    $script:hwnd = $pr.MainWindowHandle
    Reset-KnownState
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd)
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 800

    # VERIFY THE LOAD. A profile id the catalog does not carry is dropped on
    # apply and the slot keeps its old preset, which would ship the wrong
    # controller body under the right file name.
    try {
        $vx = Read-SettingsXml $XmlPath
        $back = @($vx.PadForgeSettings.SelectNodes("AppSettings/SlotProfileIds/Id"))
        $now = if ((Get-Count $back) -gt $PadIndex) { "$($back[$PadIndex].InnerText)".Trim() } else { "" }
        if ($now -ne $ProfileId) {
            Write-Host "  !! slot $PadIndex preset read back as '$now', not '$ProfileId'" -ForegroundColor Red
            return $false
        }
        Write-Host "  slot $PadIndex preset survived the load: $now" -ForegroundColor Green
        if ($ClearCustomize) {
            $cfgBack = $vx.PadForgeSettings.SelectSingleNode("AppSettings/ExtendedConfigs/Config[@SlotIndex='$PadIndex']")
            if ($cfgBack -and $cfgBack.GetAttribute("Customize") -eq "true") {
                Write-Host "  !! slot $PadIndex came back with Customize on" -ForegroundColor Red
                return $false
            }
        }
    } catch {
        Write-Host "  !! could not read the preset back: $($_.Exception.Message)" -ForegroundColor Red
    }
    return $true
}

function Write-SonicLook {
    # The owner's order of 2026-12-02: "When you film or take screenshots,
    # please use the Sonic theme and Sonic Xbox controller." The theme is the
    # Sonic starter, and every slot's Xbox look is the Sonic the Hedgehog
    # Limited Edition (a colorway scene still sets its own slot). Written with
    # PadForge closed and the slots created, the state a slot's look loads from.
    param($Doc)
    $app = $Doc.PadForgeSettings.SelectSingleNode("AppSettings")
    if (-not $app) { Write-Host "  !! no AppSettings for the Sonic look" -ForegroundColor Red; return $false }
    $theme = $app.SelectSingleNode("ThemeId")
    if (-not $theme) { $theme = $Doc.CreateElement("ThemeId"); [void]$app.AppendChild($theme) }
    $theme.InnerText = "Starter:sonic-blue-blur"
    $looks = $app.SelectSingleNode("SlotModel3DAppearances")
    if (-not $looks) { $looks = $Doc.CreateElement("SlotModel3DAppearances"); [void]$app.AppendChild($looks) }
    while ($looks.ChildNodes.Count -lt 16) { [void]$looks.AppendChild($Doc.CreateElement("Appearance")) }
    foreach ($cell in @($looks.ChildNodes)) { $cell.InnerText = "XboxSeries=Sonic" }
    Write-Host "  wrote the Sonic theme and the Sonic Xbox look"
    return $true
}

function Ensure-MacrosLoaded {
    # "Injected the macros" is not the same as "the app is showing macros", and
    # on 2026-08-09 the gap between those two shipped five blank screenshots.
    # The macros survive a load when they are written while PadForge is CLOSED
    # (proven: inject, launch, exit, and the file comes back re-serialized with
    # all five and their actions). During a capture run something between
    # startup and the macro editor empties them. Rather than keep guessing at
    # which step, write them again with the app closed and restart, which is
    # the state that is known to work. Returns $true when macros are present.
    param([string]$XmlPath, [string]$ExePath)

    Write-Host "  Ensuring macros: rewriting them with PadForge closed, then restarting" -ForegroundColor Cyan

    $src = Get-Content $PSCommandPath -Raw
    $frags = [regex]::Matches($src, "(?s)<Macro PadIndex=""0"">.*?</Macro>") | ForEach-Object { $_.Value }
    if (-not $frags -or @($frags).Count -eq 0) {
        Write-Host "  !! no macro fragments found in this script" -ForegroundColor Red
        return $false
    }

    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone

    try {
        $mx = Read-SettingsXml $XmlPath
        $mroot = $mx.PadForgeSettings.SelectSingleNode("Macros")
        if (-not $mroot) {
            $mroot = $mx.CreateElement("Macros")
            $mx.PadForgeSettings.AppendChild($mroot) | Out-Null
        }
        while ($mroot.HasChildNodes) { $mroot.RemoveChild($mroot.FirstChild) | Out-Null }
        foreach ($f in $frags) {
            $fr = $mx.CreateDocumentFragment()
            $fr.InnerXml = $f.Trim()
            $mroot.AppendChild($fr) | Out-Null
        }
        # The shift layer and the macro-cell menu ride the SAME closed-app
        # window. They are slot-scoped rather than macro-scoped, but the state
        # that loads them cleanly is identical (written while PadForge is not
        # running, read on the next launch), and folding them in here spends
        # one restart instead of two.
        Write-SlotStructures -Doc $mx | Out-Null
        # The same closed-app window carries the Sonic theme and the Xbox look.
        Write-SonicLook -Doc $mx | Out-Null
        $kept = Save-SettingsXml $mx $XmlPath
        Write-Host "  wrote $(@($frags).Count) macros into the closed settings file (the file before that write: $kept)"
    } catch {
        Write-Host "  !! could not write macros: $($_.Exception.Message)" -ForegroundColor Red
        Start-Process $ExePath
        return $false
    }

    Start-Process $ExePath
    $pr = Wait-PadForgeReady
    if (-not $pr) { Write-Host "  !! PadForge did not come back up" -ForegroundColor Red; return $false }
    # REBIND THE PROCESS TOO, not just the window. Every modal helper keys
    # on $script:proc.Id: Close-AnyModal filters candidate windows by it,
    # and Get-ForegroundDialogHwnd / Find-DialogHwndByEnum enumerate by it.
    # Leaving it pointed at the process this restart just KILLED makes all
    # three silently find nothing, because no live window carries a dead
    # PID. That is how the Voice Macros modal survived every close attempt
    # across two full runs, disabled the main window, and shipped as six
    # later screenshots while the log read "hwnd not found by enum" and the
    # leak counter read zero. All three restart helpers had it.
    $script:proc = $pr
    $script:hwnd = $pr.MainWindowHandle
    Reset-KnownState
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd)
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 800
    Write-Host "  PadForge restarted for macros (HWND=$($script:hwnd))" -ForegroundColor Green

    # PROVE THE LOAD, do not assume it. XmlSerializer drops a whole array on
    # one malformed element and PadForge re-saves what it has in memory, so
    # "the write succeeded" and "the app is showing them" are different
    # facts and the gap between them has already shipped five blank panes.
    # Read the file BACK after the restart: the app has re-serialized its own
    # state by now, so what survives here is what the UI holds.
    try {
        $vx = Read-SettingsXml $XmlPath
        $vRoot = $vx.PadForgeSettings
        $vMacros = @($vRoot.SelectNodes("Macros/Macro")).Count
        $vLayers = @($vRoot.SelectNodes("SlotMappingSets/MappingSet/ShiftActivator")).Count
        $vMenus  = @($vRoot.SelectNodes("SlotMappingSets/MappingSet/Menu")).Count
        Write-Host "  after restart: $vMacros macro(s), $vLayers shift activator(s), $vMenus menu(s)"
        if ($vMacros -lt (Get-Count $frags)) {
            Write-Host "  !! MACROS WERE DROPPED ON LOAD ($vMacros of $(Get-Count $frags)); check <Macro> element ORDER" -ForegroundColor Red
        }
        if ($vLayers -lt 1) {
            Write-Host "  !! NO SHIFT ACTIVATOR SURVIVED THE LOAD -- macro-switch-layer will show a Base-only dropdown" -ForegroundColor Red
        }
        if ($vMenus -lt 1) {
            Write-Host "  !! NO MENU SURVIVED THE LOAD -- menu-macro-cell and menu-icon-packs cannot be captured" -ForegroundColor Red
        }
    } catch {
        Write-Host "  !! could not read the settings file back to verify the load: $($_.Exception.Message)" -ForegroundColor Red
    }
    return $true
}

# Modal-leak counter, reported by the end-of-run coverage audit. A stuck
# modal is the highest-blast-radius failure this harness has: it disables
# the main window, so EVERY later Cap silently photographs the same frozen
# dialog under the wrong name (2026-08-19: six shots shipped that way).
$script:modalLeaks = 0

# The three shots of the 2D controller preview. When -Only names these and
# nothing else, STEP 0 saves Use2DControllerView=true so every pad page opens
# in 2D and Set-ViewMode has nothing to click. No click decides which view
# gets photographed. $script:Start2D is decided after STEP 0 splits -Only.
$script:TwoDShots = @('pad-controller-2d', '2d-annotation-overlay', '2d-touchpad-finger-dots')
$script:Start2D = $false
# Set when a view toggle, or an annotation toggle, did not do what was asked.
# From then on the state is unknown, and Cap saves nothing until a fresh app
# process makes both known again (Reset-KnownState): a switch left on, or a
# view left in 2D, would put the wrong picture under any later name.
$script:ViewUnknown = $false
$script:AnnotationUnknown = $false
# Shots not saved because of that, because a check on the view or the overlay
# failed, because a frame's subject never came, or because a focused run did
# not write a name it was given, and checks that failed with nothing left to
# refuse. Any of them makes the run end red with exit code 1, an -Only run
# included: the focused pass ends by a flag and not by a return, so the lines
# below the finally that set the exit code run after it too.
$script:RefusedShots = @()
$script:StateFailures = @()

# A staging step that did not do what it asked leaves every later picture of
# PadForge suspect: a device left off its slot, or another left on it. The run
# records it, and Cap saves no more PadForge shots. The two browser shots
# (Cap-Web) go on: they photograph the local web landing page and the Xbox 360
# web controller, which carries no slot lighting, so no slot staging shows in
# them.
$script:StagingFailed = $false

function Assert-Staged {
    param($Result, [string]$What)
    if (@($Result).Count -gt 0 -and @($Result)[-1] -eq $true) { return $true }
    $script:StagingFailed = $true
    $script:StateFailures += "$What failed"
    Write-Host "  !! $What failed. No more PadForge shots are saved." -ForegroundColor Red
    return $false
}

# The InstanceGuid of every device row STEP 0 injects, which is how the check
# below knows a synthetic row from a real one. A run that reuses a staged file
# has no injection to ask, so the GUIDs are written out here. Add-DeviceOnce
# adds any GUID it is handed that the list lacks, and CaptureHarnessSetupTests
# fails when the list and the injection differ.
$script:SyntheticGuids = @(
    "aaaa1111-2222-3333-4444-555566667777",  # Logitech G29
    "bbbb1111-2222-3333-4444-555566667777",  # MIDI Keyboard
    "cccc1111-2222-3333-4444-555566667777",  # Wii Balance Board
    "dddd1111-2222-3333-4444-555566667777",  # Joy-Con (R)
    "eeee1111-2222-3333-4444-555566667777",  # Switch 2 Joy-Con (L)
    "ffff1111-2222-3333-4444-555566667777",  # DualShock 3
    "abab1111-2222-3333-4444-555566667777",  # Steam Controller (2015)
    "abab2026-2222-3333-4444-555566667777",  # Steam Controller (2026)
    "acac1111-2222-3333-4444-555566667777",  # Xbox Series X GIP
    "11110000-2222-3333-4444-555566667777",  # Wii Remote
    "22220000-2222-3333-4444-555566667777",  # NFC Reader
    "bbbb2222-3333-4444-5555-666677778888",  # DualSense
    "bbbb3333-3333-4444-5555-666677778888",  # PlayStation Move
    "bbbb4444-3333-4444-5555-666677778888",  # Microphone
    "cdcd1111-2222-3333-4444-555566667777",  # Razer Huntsman V3 Pro
    "efef1111-2222-3333-4444-555566667777",  # Logitech G502 HERO
    "efef2222-2222-3333-4444-555566667777",  # SteelSeries Rival 710
    "fafa1111-2222-3333-4444-555566667777"   # Novint Falcon
)

# The synthetic rows that carry a serial, by GUID, with the identity STEP 0
# gives them. Each serial is an RFC 7042 documentation address, which belongs
# to no real pad. STEP 0 builds the two rows from here, and a run that
# reuses a staged file (tail mode, the Direct path of an -Only run) gives a
# real row of the same identity the same serial (Set-StandInSerial). The
# DualShock 3's is bare hex, the form PadForge records for one paired
# through BthPS3. The DualSense's is dashed, the form SDL gives its serial
# (SDL_hidapi_ps5.c), and it parses as a Bluetooth address, which the Quick
# Charge row needs (DeviceRowViewModel.ComputeShowQuickCharge).
$script:StandInSerials = @{
    "ffff1111-2222-3333-4444-555566667777" = @{ Name = "DualShock 3"; Vid = "1356"; ProdId = "616"; Serial = "00005e005302" }
    "bbbb2222-3333-4444-5555-666677778888" = @{ Name = "DualSense Wireless Controller"; Vid = "1356"; ProdId = "3302"; Serial = "00-00-5e-00-53-01" }
}

# A real device row stands in the frames its synthetic row was made for when
# STEP 0 keeps the real row in the synthetic's place, and a synthetic row
# that carries a serial is made for a frame that shows it: the Details card
# of devices-dossier showed the owner's DualShock 3 address in the 6.1.0 run.
# So every real row of that identity, any row but the synthetic's own GUID,
# takes the synthetic's documentation serial. It is given the run's copy of
# the settings file only: STEP 0's injection and the reused-file block, both
# after the owner's file went to the backup, which keeps its own. A row
# with no serial, or with this one already, is left as it is, so a second
# pass changes nothing. Returns how many rows took the serial.
function Set-StandInSerial {
    param($DevicesNode, [string]$Vid, [string]$ProdId, [string]$Name, [string]$Serial, [string]$OwnGuid)
    $changed = 0
    if ($null -eq $DevicesNode -or -not $Serial) { return $changed }
    foreach ($realRow in $DevicesNode.SelectNodes("Device")) {
        $rg = $realRow.SelectSingleNode("InstanceGuid")
        $rv = $realRow.SelectSingleNode("VendorId"); $rp = $realRow.SelectSingleNode("ProdId")
        $rn = $realRow.SelectSingleNode("ProductName"); $rs = $realRow.SelectSingleNode("SerialNumber")
        if ($null -eq $rg -or $null -eq $rv -or $null -eq $rp -or $null -eq $rn -or $null -eq $rs) { continue }
        if ($rg.InnerText -eq $OwnGuid) { continue }
        if ($rv.InnerText -ne $Vid -or $rp.InnerText -ne $ProdId -or $rn.InnerText -ne $Name) { continue }
        if (-not $rs.InnerText.Trim() -or $rs.InnerText -eq $Serial) { continue }
        $rs.InnerText = $Serial
        $changed++
        Write-Host ("  (real '{0}' shows the documentation serial in this run's copy)" -f $Name)
    }
    return $changed
}

# Two named NFC tags (#150), so the NFC reader's Test Inputs card lists
# named tags above its Any NFC Tag row (nfc-live-preview), as the docs show
# it, and Register / Manage NFC Tags opens on them. The shape is
# AppSettingsData.NfcTags: a Tag per tag, its Uid, Name and Button as
# attributes, buttons from 1, since 0 is Any NFC Tag (NfcTagRegistry). The
# UIDs are made up, seven bytes as an NTAG's are. The list replaces whatever
# the file held, so no tag of the owner's reaches a frame, and a list that
# already holds just these two is left as it is. STEP 0 and the reused-file
# block call it on the run's copy, after the owner's file went to the
# backup. True when it changed the list.
$script:StagedNfcTags = @(
    @{ Uid = "04A1B2C3D4E580"; Name = "Living Room Card"; Button = "1" },
    @{ Uid = "04C5D6E7F80180"; Name = "Desk Figure"; Button = "2" }
)
function Set-StagedNfcTags {
    param($Doc, $AppSettings)
    if ($null -eq $Doc -or $null -eq $AppSettings) { return $false }
    $list = $AppSettings.SelectSingleNode("NfcTags")
    if ($list) {
        $now = @($list.SelectNodes("Tag") | ForEach-Object { "{0}|{1}|{2}" -f $_.GetAttribute("Uid"), $_.GetAttribute("Name"), $_.GetAttribute("Button") })
        $want = @($script:StagedNfcTags | ForEach-Object { "{0}|{1}|{2}" -f $_.Uid, $_.Name, $_.Button })
        if ($list.ChildNodes.Count -eq $want.Count -and (($now -join "`n") -eq ($want -join "`n"))) { return $false }
    } else {
        $list = $Doc.CreateElement("NfcTags")
        $AppSettings.AppendChild($list) | Out-Null
    }
    $list.RemoveAll()
    foreach ($t in $script:StagedNfcTags) {
        $tagEl = $Doc.CreateElement("Tag")
        $tagEl.SetAttribute("Uid", $t.Uid)
        $tagEl.SetAttribute("Name", $t.Name)
        $tagEl.SetAttribute("Button", $t.Button)
        $list.AppendChild($tagEl) | Out-Null
    }
    Write-Host "  Set two named NFC tags"
    return $true
}

# A pad that a USB test board presented once (vendor 1D6B) is no device
# anybody owns, so its row leaves the run's copy and no frame lists it. STEP 0
# and the reused-file block call it on the run's copy, after the owner's file
# went to the backup.
function Remove-TestBoardPads {
    param($DevicesNode)
    if ($null -eq $DevicesNode) { return }
    foreach ($d in @($DevicesNode.SelectNodes("Device[VendorId='7531']"))) {
        $name = $d.SelectSingleNode("InstanceName")
        [void]$DevicesNode.RemoveChild($d)
        Write-Host ("  Left out '{0}', a USB test board's pad" -f $(if ($name) { $name.InnerText } else { "?" }))
    }
}

# Remote Play for the run (PadForge 7): on, with three devices in its Devices
# card, so its page shows what somebody who uses it sees (extras-remote-play).
# There is one of each permission: a phone that may always watch and may also
# control this PC, a paired PC that is asked about each time, and a phone that
# may never watch. The shape is AppSettingsData.RemotePlayDevices: a Device
# for each, with the hash of its browser's key in KeyHash, or a paired PC's
# fingerprint in Peer. The keys are made up, so no browser and no PC is one of
# these devices. Remote Link's list of paired PCs holds the same made-up PC,
# so the two pages agree. Both lists replace whatever the file held, so every
# run frames the same rows, and the page's own settings stand at their
# defaults: a virtual controller added by itself, the sound of this PC left
# on, and no pause. STEP 0 and the reused-file block call it on the run's
# copy, after the owner's file went to the backup. True when it changed
# something.
$script:StagedPairedPc = @{ PublicKeyBase64 = "TExMTExMTExMTExMTExMTExMTExMTExMTExMTExMTEw="; Name = "Living Room PC"; HostName = "LIVINGROOM"; PairedUtc = "2026-12-20T18:00:00Z"; ReconnectEnabled = "true"; GamepadOnly = "false"; AllowRemoteAssignments = "false" }
$script:StagedRemotePlay = @(
    @{ Id = "capture1"; Name = "Sam (Pixel 8)"; KeyHash = "5a1e00015a1e00015a1e00015a1e00015a1e00015a1e00015a1e00015a1e0001"; Permission = "Always"; Input = "true"; Added = "2026-12-20T18:00:00Z"; LastWatched = "2026-12-24T20:30:00Z" },
    @{ Id = "capture2"; Name = "Living Room PC"; Peer = "4BE3E71945F328B2A03B3CA5015F49D9A9300AACBA6E25276C1BF08FBA68F3F3"; Permission = "Ask"; Input = "true"; Added = "2026-12-20T18:05:00Z"; LastWatched = "2026-12-23T19:10:00Z" },
    @{ Id = "capture3"; Name = "Galaxy S24"; KeyHash = "5a1e00035a1e00035a1e00035a1e00035a1e00035a1e00035a1e00035a1e0003"; Permission = "Never"; Input = "false"; Added = "2026-12-21T09:00:00Z"; LastWatched = "2026-12-21T09:15:00Z" }
)
function Set-StagedRemotePlay {
    param($Doc, $AppSettings)
    if ($null -eq $Doc -or $null -eq $AppSettings) { return $false }
    $changed = $false
    foreach ($s in @(@("EnableRemotePlay", "true"), @("RemotePlayNewController", "true"), @("RemotePlayMute", "false"))) {
        $node = $AppSettings.SelectSingleNode($s[0])
        if (-not $node) {
            $node = $Doc.CreateElement($s[0])
            $AppSettings.AppendChild($node) | Out-Null
        }
        if ($node.InnerText -ne $s[1]) { $node.InnerText = $s[1]; $changed = $true }
    }
    $pause = $AppSettings.SelectSingleNode("RemotePlayPausedUntil")
    if ($pause) { $AppSettings.RemoveChild($pause) | Out-Null; $changed = $true }
    foreach ($l in @(
            @{ List = "RemoteLinkPeers"; Row = "Peer"; Rows = @($script:StagedPairedPc); Fields = @("PublicKeyBase64", "Name", "HostName", "PairedUtc", "ReconnectEnabled", "GamepadOnly", "AllowRemoteAssignments") },
            @{ List = "RemotePlayDevices"; Row = "Device"; Rows = $script:StagedRemotePlay; Fields = @("Id", "Name", "KeyHash", "Peer", "Permission", "Input", "Added", "LastWatched") })) {
        $list = $AppSettings.SelectSingleNode($l.List)
        if (-not $list) {
            $list = $Doc.CreateElement($l.List)
            $AppSettings.AppendChild($list) | Out-Null
        }
        $now = @($list.SelectNodes($l.Row) | ForEach-Object { "{0}|{1}|{2}" -f $_.GetAttribute("Name"), $_.GetAttribute("Permission"), $_.GetAttribute("PublicKeyBase64") })
        $want = @($l.Rows | ForEach-Object { "{0}|{1}|{2}" -f $_["Name"], $_["Permission"], $_["PublicKeyBase64"] })
        if ($list.ChildNodes.Count -eq $want.Count -and (($now -join "`n") -eq ($want -join "`n"))) { continue }
        $list.RemoveAll()
        foreach ($r in $l.Rows) {
            $row = $Doc.CreateElement($l.Row)
            foreach ($f in $l.Fields) { if ($r.ContainsKey($f)) { $row.SetAttribute($f, $r[$f]) } }
            $list.AppendChild($row) | Out-Null
        }
        $changed = $true
    }
    if ($changed) { Write-Host "  Set Remote Play on, with its three devices and one paired PC" }
    return $changed
}

# A synthetic device row stands in for hardware nobody plugged in, so it may
# not carry a real device's serial or SDL GUID. On 2026-10-08 the published
# analog keyboard, NFC reader and MIDI keyboard shots showed the owner's Steam
# Controller address, which each row had kept from the row it was cloned from.
# STEP 0 runs this over the device list it saved, and a run that reuses a
# staged file runs it over that file. A synthetic row that holds a value a
# real row also holds fails the run by name, and Cap saves no more PadForge
# shots, since any Devices page shot could show it.
function Assert-SyntheticRowsClean {
    param($DevicesNode, $SyntheticGuids)
    if ($null -eq $DevicesNode) { return $true }
    $field = {
        param($row, $tag)
        $n = $row.SelectSingleNode($tag)
        if ($null -ne $n) { $n.InnerText.Trim() } else { "" }
    }
    $synthetic = New-Object System.Collections.Generic.List[object]
    $real = New-Object System.Collections.Generic.List[object]
    foreach ($row in $DevicesNode.SelectNodes("Device")) {
        if ($SyntheticGuids -contains (& $field $row "InstanceGuid")) { $synthetic.Add($row) } else { $real.Add($row) }
    }
    $clean = $true
    foreach ($s in $synthetic) {
        foreach ($tag in @("SerialNumber", "SdlGuid")) {
            $value = & $field $s $tag
            if (-not $value) { continue }
            foreach ($r in $real) {
                if ((& $field $r $tag) -ne $value) { continue }
                $label = if ($tag -eq "SdlGuid") { "SDL GUID" } else { "serial" }
                $what = "the synthetic '{0}' row carries the {1} of '{2}'" -f (& $field $s "ProductName"), $label, (& $field $r "ProductName")
                $clean = $false
                $script:StagingFailed = $true
                $script:StateFailures += $what
                Write-Host "  !! $what. No more PadForge shots are saved." -ForegroundColor Red
                break
            }
        }
    }
    return $clean
}

function Refuse-Shots {
    param([string[]]$Names, [string]$Why)
    $wanted = @($Names | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "  !! NOT SAVED $($wanted -join ', ') -- $Why" -ForegroundColor Red
    $script:RefusedShots += $wanted
}

# True when this shot was asked for. With no -Only, everything is wanted.
function Want {
    param([string]$Name)
    if ($Only.Count -eq 0) { return $true }
    return ($Only -contains $Name)
}

# Waits, up to TimeoutSec, for the message line to go, and says whether it
# did. PadForge 6 has no status bar: a message shows on a line over the
# page's lower corner, and only while there is one (MainWindow.xaml,
# StatusMessageLine). Its text is the element StatusMessageText, a child of
# the window like the pages, since the grid they share has no peer. No such
# element, or one with no name, is a clear corner. In either reading
# direction: the element is asked, where the status bar's pixels were read.
function Wait-MessageClear {
    param([int]$TimeoutSec = 12)
    $msgCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "StatusMessageText")
    $msgDeadline = (Get-Date).AddSeconds($TimeoutSec)
    while ($true) {
        $msg = $null
        try { $msg = $script:uiaWin.FindFirst([System.Windows.Automation.TreeScope]::Children, $msgCond) } catch { }
        $msgText = ""
        if ($msg) { try { $msgText = "$($msg.Current.Name)" } catch { } }
        if (-not $msgText) { return $true }
        if ((Get-Date) -gt $msgDeadline) { return $false }
        Start-Sleep -Milliseconds 500
    }
}

# Waits, up to TimeoutSec, until the sidebar's readout (EngineFootRate, whose
# name is the rate as text) shows the staged 1000 Hz to within a tenth, and
# says whether it did. The readout is an average that takes about 20 s to
# climb after a start, and it dips when a controller comes back or a virtual
# one is made. Twelve frames of the 7.0.0 run showed 475 to 893 Hz.
# A window without the readout is not waited for.
$script:RateText = $null
$script:RateTextHwnd = [IntPtr]::Zero
function Wait-FullRate {
    param([int]$TimeoutSec = 25)
    if ($script:RateTextHwnd -ne [IntPtr]$script:hwnd) {
        $rateCond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "EngineFootRate")
        $script:RateText = $null
        foreach ($rateScope in $TC, $TD) {
            if ($script:RateText) { break }
            try { $script:RateText = $script:uiaWin.FindFirst($rateScope, $rateCond) } catch { }
        }
        $script:RateTextHwnd = [IntPtr]$script:hwnd
        if (-not $script:RateText) { Write-Host "  !! the sidebar's polling rate (EngineFootRate) was not found, so no frame waits for it" -ForegroundColor Yellow }
    }
    if (-not $script:RateText) { return $true }
    $rateDeadline = (Get-Date).AddSeconds($TimeoutSec)
    while ($true) {
        $rate = 0
        try { $rate = [int]("0" + ("$($script:RateText.Current.Name)" -replace '\D', '')) } catch { }
        if ($rate -ge 900) { return $true }
        if ((Get-Date) -gt $rateDeadline) { return $false }
        Start-Sleep -Milliseconds 500
    }
}

# A fresh PadForge saves its settings once it has loaded them, and its
# "Settings saved" message then shows for 5 to 10 s. A scene recipe waits
# that out before its first frame: the file quiet past the 2 s autosave,
# then the message line gone.
function Wait-AfterRestartSave {
    Wait-FileQuiet -Path $PadForgeXml -QuietMs 2500 -TimeoutMs 8000 | Out-Null
    [void](Wait-MessageClear -TimeoutSec 15)
}

# Closes every dialog that stands over the main window, and says whether
# the main window is its own again. A dialog is there while the main window
# is disabled (ShowDialog disables its owner). Each one found is named in
# red and counted as a leak, since a recipe left it, then closed as
# Close-DialogHwnd closes one: WM_CLOSE, which declines as Cancel does,
# then Escape, then a button of its own, Cancel or No first, then Close or
# Dismiss, and OK or Done only when it has none of those. Up to four, for a
# dialog opened over another. With no dialog up this is one call that reads
# a window's state.
function Close-StrayDialogs {
    param([string]$Before)
    for ($round = 0; $round -lt 4; $round++) {
        if ([Win32]::IsWindowEnabled([IntPtr]$script:hwnd)) { return $true }
        $stray = [UiSettle]::ActiveDialog([IntPtr]$script:hwnd)
        if ($stray -eq [IntPtr]::Zero) { $stray = Find-DialogHwndByEnum -MinW 200 -MinH 100 -Retries 2 -DelayMs 300 }
        if ([IntPtr]$stray -eq [IntPtr]::Zero) {
            Write-Host "  !! MODAL LEAK: the main window is disabled before '$Before' and no dialog was found to close" -ForegroundColor Red
            $script:modalLeaks++
            return $false
        }
        $title = ""
        try { $title = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$stray).Current.Name } catch { }
        Write-Host "  !! MODAL LEAK: the dialog '$title' was left open before '$Before'. Closing it." -ForegroundColor Red
        $script:modalLeaks++
        Close-DialogHwnd $stray
        Start-Sleep -Milliseconds 400
    }
    return [Win32]::IsWindowEnabled([IntPtr]$script:hwnd)
}

# No frame shows a focus ring around a whole pane. WPF draws an element's
# focus ring when it takes the keyboard focus while the keyboard was the last
# input (KeyboardNavigation.ShowFocusVisual), and only a mouse button or the
# wheel makes the mouse the last input again (MouseDevice). This run sends
# keys (an Escape that closes a picker or a dialog, a type-ahead) and then
# works through patterns, so the keyboard stays the last input. When the
# element that holds the focus leaves the page, a list row the picture view
# hides or a section switched away, WPF hands the focus to its nearest
# ancestor that takes it (KeyboardDevice.ReevaluateFocusCallback): a
# ScrollViewer, or the TabControl that holds the sections, which drew its
# ring around the whole content pane on 14 frames of the 6.1.0 run. A
# retake that gave the window the focus through UI Automation left the pane
# holding it on 48 frames. So a mouse button takes it: a click on the
# sidebar's empty room, which starts nothing, makes the mouse the last input
# and moves the focus, and the pane's ring goes with its focus. A ring is
# drawn only for a focus taken while the keyboard was the last input. False
# when the pane still holds the focus after the click, or the sidebar has no
# empty room, and Cap refuses the frame.
function Clear-PaneFocusRing {
    if (-not $script:uiaWin) { return $true }
    $paneTypes = @([System.Windows.Automation.ControlType]::Pane, [System.Windows.Automation.ControlType]::Tab)
    $focused = $null
    try { $focused = [System.Windows.Automation.AutomationElement]::FocusedElement } catch { return $true }
    if (-not $focused) { return $true }
    $inApp = $false
    try { $inApp = $focused.Current.ProcessId -eq $script:uiaWin.Current.ProcessId } catch { }
    if (-not $inApp) { return $true }
    $type = $null
    try { $type = $focused.Current.ControlType } catch { return $true }
    if ($paneTypes -notcontains $type) { return $true }
    $what = ""
    try { $what = "{0} '{1}'" -f $focused.Current.ClassName, $focused.Current.AutomationId } catch { }
    $spot = Get-SidebarRestPoint
    if (-not $spot) {
        Write-Host "  !! a pane holds the keyboard focus ($what), and the sidebar has no empty room to click" -ForegroundColor Yellow
        return $false
    }
    Write-Host "  .. a pane held the keyboard focus ($what), so a click on the sidebar's empty room at ($($spot.X),$($spot.Y)) takes it" -ForegroundColor DarkGray
    Click-At $spot.X $spot.Y
    [void][UiSettle]::Wait([IntPtr]$script:hwnd, 300, 20, 48, 0.35)
    $now = $null
    try { $now = [System.Windows.Automation.AutomationElement]::FocusedElement } catch { }
    if ($now -and [System.Windows.Automation.Automation]::Compare($now, $focused)) { return $false }
    return $true
}

# A point of the sidebar's empty room, between its last item and the footer
# that holds Settings and About: a click there starts nothing. Null when the
# room is under 40 px tall.
function Get-SidebarRestPoint {
    $list = Get-SidebarList
    $foot = Get-SidebarFooter
    if (-not $list -or -not $foot) { return $null }
    $fr = Get-Rect $foot
    if ($null -eq $fr) { return $null }
    $bottom = $null
    try {
        foreach ($k in @($list.FindAll($TC, [System.Windows.Automation.Condition]::TrueCondition))) {
            $kr = Get-Rect $k
            if ($null -ne $kr -and ($null -eq $bottom -or ($kr.Y + $kr.Height) -gt $bottom)) { $bottom = $kr.Y + $kr.Height }
        }
    } catch { return $null }
    if ($null -eq $bottom -or ($fr.Y - $bottom) -lt 40) { return $null }
    $lr = Get-Rect $list
    $x = if ($null -ne $lr) { [int]($lr.X + 40) } else { [int]($fr.X + 40) }
    return @{ X = $x; Y = [int](($bottom + $fr.Y) / 2) }
}

# -SavePath writes the frame there instead of into the docs folder, for a
# recipe that checks its subject once more after the frame and moves the
# file into the docs folder only when that check holds.
function Cap {
    param([string]$Name, [switch]$AllowModal, [string]$SavePath)
    if (-not (Want $Name)) {
        Write-Host "  .. skipped $Name (not in -Only)" -ForegroundColor DarkGray
        return
    }
    if ($script:ViewUnknown -or $script:AnnotationUnknown -or $script:StagingFailed) {
        Refuse-Shots @($Name) "the view, the annotation overlay or the staging is in an unknown state"
        return
    }
    # The slot rail is in every PadForge frame, so every frame shows the whole
    # staged set, one slot of each type. A recipe that stages its own
    # settings cannot shorten it: the colorways shipped with one controller
    # in the sidebar for two releases. Edge's frames (Cap-Web) are not
    # PadForge's and do not come through here.
    if ($script:ExpectedSlots -gt 0) {
        $rail = Get-SidebarSlotCount
        if ($rail -ne $script:ExpectedSlots) {
            Refuse-Shots @($Name) "the sidebar shows $rail of the $($script:ExpectedSlots) staged slots"
            return
        }
    }
    # No frame is taken under a dialog a recipe left open. Every dialog of
    # PadForge 6 is a DialogWindow shown modally, which disables the main
    # window for as long as it is up, and a picker's list or a flyout never
    # does: that separates a dialog from a popup exactly, where a look for
    # any second window of the process took three open pickers for leaks in
    # the 4.4.0 run. A shot whose subject is a dialog passes -AllowModal.
    # Any other shot closes what is open first, and is refused when a dialog
    # will not close. The 6.0.0 run shipped the Clone Device 1:1 confirm
    # over 28 frames and Get Profiles over three more, each from a recipe
    # that took its own close for done.
    if (-not $AllowModal -and $script:hwnd -and -not (Close-StrayDialogs -Before $Name)) {
        Refuse-Shots @($Name) "a dialog stayed open over the main window"
        return
    }
    # The window the frame is of comes to the front: the dialog while one
    # disables the main window, as Park-Pointer finds it. Brought to the front
    # under its own dialog, the main window can take the keyboard back, and
    # WPF then gives the focus back to the button that opened the dialog,
    # whose ring shows when the run's last input was a key. workshop-search,
    # workshop-configs and profile-polling-override showed that ring behind
    # their dialogs in the 6.1.0 run.
    $front = [IntPtr]$script:hwnd
    if ($front -ne [IntPtr]::Zero -and -not [Win32]::IsWindowEnabled($front)) {
        $frontDlg = [UiSettle]::ActiveDialog($front)
        if ($frontDlg -ne [IntPtr]::Zero) { $front = $frontDlg }
    }
    [Win32]::ForceFG($front)
    Start-Sleep -Milliseconds 300
    # A shot that allows a modal is of a popup when the main window is still
    # enabled, and a popup closes when the focus leaves it, so the focus is
    # left where it is for those.
    if (-not $AllowModal -and $front -eq [IntPtr]$script:hwnd -and -not (Clear-PaneFocusRing)) {
        Refuse-Shots @($Name) "a pane kept the keyboard focus, and its ring would be in the frame"
        return
    }
    $r = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$r) | Out-Null
    Park-Pointer -Settle
    # "Settings saved to PadForge.xml." shows on the message line for 5 to
    # 10 s after each autosave, and a restart or one of this harness's
    # clicks sets one off. Run 9 of the 5.0.0 prep photographed it on four
    # pages, in the status bar it showed in then. Wait, up to 12 s, for the
    # line to go. Dialog shots wait too, since most dialogs leave the
    # page's lower corner in view.
    if (-not (Wait-MessageClear -TimeoutSec 12)) {
        Write-Host "  !! the message line stayed up for 12 s, so $Name may carry a message" -ForegroundColor Yellow
    }
    if (-not (Wait-FullRate)) {
        Write-Host "  !! the polling rate stayed low for 25 s, so $Name shows a low one" -ForegroundColor Yellow
    }
    # Last, so the frame lands inside the 2 s before the boxes' autosave.
    $aoFrame = $script:AssignOfferFrames -contains $Name
    if ($aoFrame -and -not (Set-AssignOfferBoxes $true)) {
        Refuse-Shots @($Name) "its Assignment Prompts boxes could not be set to their defaults"
        Set-AssignOfferBoxes $false | Out-Null
        return
    }
    # The window's visible frame, DWM's extended frame bounds
    # (DWMWA_EXTENDED_FRAME_BOUNDS, 9), as Cap-Web takes Edge's. The window
    # rectangle of a maximized window runs 11 px past the screen on the left,
    # right and top, and those strips came out black: 2582 x 1550 frames that
    # padforge.org's trim_shots.py cropped to 2560 x 1539 by hand.
    $fr = New-Object Win32+RECT
    $frSize = [System.Runtime.InteropServices.Marshal]::SizeOf([type][Win32+RECT])
    if ([Win32]::DwmGetWindowAttribute([IntPtr]$script:hwnd, 9, [ref]$fr, $frSize) -ne 0) { $fr = $r }
    # The monitor's work area clips it. A maximized window's frame runs 11 px
    # into the taskbar at the bottom, and every frame since 5.0.0 carried
    # that strip of the taskbar.
    $wa = [System.Windows.Forms.Screen]::FromHandle([IntPtr]$script:hwnd).WorkingArea
    if ($fr.Left -lt $wa.Left) { $fr.Left = $wa.Left }
    if ($fr.Top -lt $wa.Top) { $fr.Top = $wa.Top }
    if ($fr.Right -gt $wa.Right) { $fr.Right = $wa.Right }
    if ($fr.Bottom -gt $wa.Bottom) { $fr.Bottom = $wa.Bottom }
    $w = $fr.Right - $fr.Left; $h = $fr.Bottom - $fr.Top
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($fr.Left, $fr.Top, 0, 0, [System.Drawing.Size]::new($w, $h))
    $g.Dispose()
    $p = if ($SavePath) { $SavePath } else { Join-Path $script:OutputDir "$Name.png" }
    $bmp.Save($p, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $kb = [math]::Round((Get-Item $p).Length / 1024)
    Write-Host ("  >> {0} ({1}KB) at {2:N1} s" -f (Split-Path -Leaf $p), $kb, $script:RunClock.Elapsed.TotalSeconds) -ForegroundColor Green
    if ($aoFrame) {
        $aoBack = Get-Date
        if (-not (Set-AssignOfferBoxes $false)) {
            Write-Host "  !! the assignment prompts may still be ON, so a later pad-page shot can carry an offer banner" -ForegroundColor Red
        }
        # Two toggles mean one autosave 2 s later. Wait for it, so the next
        # frame's message check sees its message.
        [void](Wait-SettingsSaved -Since $aoBack -TimeoutMs 4000)
    }
}

function Select-El {
    param(
        [System.Windows.Automation.AutomationElement]$El,
        # Was 800. A click needs long enough for the target to react, not
        # long enough to be sure, and several hundred clicks a run made this
        # the single largest line item in the harness's wall clock. Callers
        # that genuinely need longer already pass -Delay explicitly.
        [int]$Delay = 400,
        [string]$Label
    )
    if (-not $El) { Write-Host "  !! NOT FOUND: $Label" -ForegroundColor Red; return $false }
    $n = if ($Label) { $Label } else { $El.Current.Name }
    try {
        $pat = $El.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        Write-Host "  Select '$n' (SelectionItemPattern)"
        $pat.Select()
        Start-Sleep -Milliseconds $Delay
        return $true
    } catch {
        Write-Host "  Select '$n' -- no SelectionItemPattern, falling back to click"
        return (Click-El $El -Label $Label -Delay $Delay)
    }
}

# A UIA lookup that misses is not proof the element is absent. The
# 2026-08-19 run enumerated 'Add Controller' in the nav diagnostic and then
# got NULL from an exact-name search nine seconds later, with nothing having
# clicked in between, and the run refused to capture because all seven slot
# types "failed". An elevated probe against the same build found the item
# immediately, so the miss was transient realization, not absence. Retry
# before believing a null, wherever a null aborts the run.
function Find-UIARetry {
    param([string]$Name, [string]$Aid,
          [System.Windows.Automation.ControlType]$CT,
          [int]$Retries = 5, [int]$DelayMs = 600)
    for ($i = 0; $i -lt $Retries; $i++) {
        $el = if ($CT) { Find-UIA -Name $Name -Aid $Aid -CT $CT }
              else     { Find-UIA -Name $Name -Aid $Aid }
        if ($el) { return $el }
        Start-Sleep -Milliseconds $DelayMs
    }
    return $null
}

function Nav {
    param([string]$Name)
    # The sidebar's entries are ListItems with the AutomationId Nav_<page>
    # (MainWindow.SetNavAutomationId), items of NavItemsControl, whose peer
    # answers a Select as the window answers a click. They are looked up in
    # the two sidebar lists alone: a search of the whole window for one read
    # every element of the page before it gave up, 2.6 s apiece, twice for
    # every page change of a run.
    $el = Find-SidebarEntry $Name
    if (-not $el) { $el = Find-UIARetry -Name $Name }
    if (-not $el) {
        Write-Host "  !! Nav '$Name' not found" -ForegroundColor Red
        return $false
    }
    $went = Select-El $el -Label $Name
    # Another page shows now, where a wheel is safe again (Test-WheelSafe).
    # Open-SlotPage and Open-Extra set the flag after their own Nav.
    if ($went) { $script:WheelUnsafe = $null }
    return $went
}

# The sidebar's list of pages and controllers, a child of the window with
# the AutomationId NavigationItems (Resources/Shell.xaml). It is looked up
# among the window's children alone and kept for as long as the window lives. A
# search of the whole window for an id it does not hold reads every element
# of the page before it gives up, and the slot counts below did that three
# times for each slot made: about 3 s each on a controller page.
$script:SidebarList = $null
$script:SidebarListHwnd = [IntPtr]::Zero
function Get-SidebarList {
    if ($script:SidebarList -and $script:SidebarListHwnd -eq [IntPtr]$script:hwnd) {
        try { [void]$script:SidebarList.Current.AutomationId; return $script:SidebarList } catch { }
    }
    $script:SidebarList = $null
    try {
        $list = $script:uiaWin.FindFirst([System.Windows.Automation.TreeScope]::Children,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "NavigationItems")))
    } catch { $list = $null }
    if ($list) {
        $script:SidebarList = $list
        $script:SidebarListHwnd = [IntPtr]$script:hwnd
    }
    return $list
}

# How many controller entries the sidebar shows, read from its list's direct
# children with their ids in one read. -1 when the list cannot be read.
function Get-SidebarSlotCount {
    $list = Get-SidebarList
    if (-not $list) { return -1 }
    $cr = New-Object System.Windows.Automation.CacheRequest
    $cr.Add([System.Windows.Automation.AutomationElement]::AutomationIdProperty)
    $cr.AutomationElementMode = [System.Windows.Automation.AutomationElementMode]::Full
    $act = $cr.Activate()
    try { $kids = @($list.FindAll($TC, [System.Windows.Automation.Condition]::TrueCondition)) }
    catch { return -1 }
    finally { $act.Dispose() }
    return @($kids | Where-Object { $_.Cached.AutomationId -match '^Nav_Pad\d+$' }).Count
}

# The footer list under the sidebar: Settings and About.
$script:SidebarFooter = $null
$script:SidebarFooterHwnd = [IntPtr]::Zero
function Get-SidebarFooter {
    if ($script:SidebarFooter -and $script:SidebarFooterHwnd -eq [IntPtr]$script:hwnd) {
        try { [void]$script:SidebarFooter.Current.AutomationId; return $script:SidebarFooter } catch { }
    }
    $script:SidebarFooter = $null
    try {
        $list = $script:uiaWin.FindFirst([System.Windows.Automation.TreeScope]::Children,
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "NavigationFooterItems")))
    } catch { $list = $null }
    if ($list) { $script:SidebarFooter = $list; $script:SidebarFooterHwnd = [IntPtr]$script:hwnd }
    return $list
}

# A sidebar entry by its id, Nav_ and the page name without spaces, else by
# its name, looked up in the two sidebar lists alone: a few dozen elements,
# where the window holds the page's thousands.
function Find-SidebarEntry {
    param([string]$Name)
    $byAid = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, ("Nav_" + ($Name -replace '\s', '')))
    $byName = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
    # The entries are the lists' direct children, about fifteen, where the
    # lists hold some ninety elements in all (each entry's own buttons and
    # text). At 10 ms an element that is 0.15 s against a second.
    $either = New-Object System.Windows.Automation.OrCondition(@($byAid, $byName))
    foreach ($scope in @($TC, $TD)) {
        foreach ($list in @((Get-SidebarList), (Get-SidebarFooter))) {
            if (-not $list) { continue }
            try { $hit = $list.FindFirst($scope, $either) } catch { $hit = $null }
            if ($hit) { return $hit }
        }
    }
    return $null
}

function Find-AllSlots {
    param([int]$Retries = 3, [int]$DelayMs = 1500)
    for ($attempt = 1; $attempt -le $Retries; $attempt++) {
        $menuHost = Get-SidebarList
        $searchIn = if ($menuHost) { $menuHost } else { $script:uiaWin }
        # A sidebar entry reads as a ListItem since PadForge 6
        # (NavItemAutomationPeer), and read as a DataItem before. A search
        # for the wrong one returns an empty set, which reads exactly like
        # "no slots exist" even when all were just created, and then every
        # device assignment downstream silently does nothing. Both types
        # are matched, and the id filter below tells an entry from the rest.
        $orCond = New-Object System.Windows.Automation.OrCondition(@(
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::ListItem)),
            (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::DataItem))
        ))
        # The entries are the sidebar list's direct children. Their ids and
        # names come back with them in one read (a cache request), where
        # reading each element's properties after costs a call apiece.
        $cr = New-Object System.Windows.Automation.CacheRequest
        $cr.Add([System.Windows.Automation.AutomationElement]::AutomationIdProperty)
        $cr.Add([System.Windows.Automation.AutomationElement]::NameProperty)
        $cr.Add([System.Windows.Automation.AutomationElement]::ClassNameProperty)
        $cr.AutomationElementMode = [System.Windows.Automation.AutomationElementMode]::Full
        $scope = if ($menuHost) { $TC } else { $TD }
        $act = $cr.Activate()
        try { $all = $searchIn.FindAll($scope, $orCond) } finally { $act.Dispose() }
        $slots = @()
        foreach ($item in $all) {
            # A controller entry carries the AutomationId Nav_Pad<N>
            # (MainWindow.SetNavAutomationId). Names will not do: the entries
            # read "Slot 1", and so do the Devices page's slot badges, which
            # are DataItems too.
            $aid = $item.Cached.AutomationId
            if ($aid -match '^Nav_Pad\d+$') {
                Write-Host "    Slot: '$($item.Cached.Name)' ($aid)"
                $slots += $item
            }
        }
        if ((Get-Count $slots) -gt 0) {
            Write-Host "  Found $(Get-Count $slots) slot(s) on attempt $attempt"
            return $slots
        }
        # Diagnostic: list ALL NavigationViewItems
        if ($attempt -eq 1) {
            Write-Host "  Diagnostic: All nav items on attempt 1:"
            foreach ($item in $all) {
                Write-Host "    Name='$($item.Cached.Name)' Class='$($item.Cached.ClassName)'"
            }
        }
        if ($attempt -lt $Retries) {
            Write-Host "  No slots found (attempt $attempt/$Retries), waiting ${DelayMs}ms..."
            Start-Sleep -Milliseconds $DelayMs
        }
    }
    Write-Host "  !! No slots after $Retries retries" -ForegroundColor Red
    return @()
}

# The pad page's tabs are six sections (PadForge 6, #574). A recipe still
# names what it wants by the tab's name, and this table says where that is
# now: the section's button in the header, then either a part button (Mappings
# has Picture and List, Macros & Menus has its two parts) or a group in the
# section's scrolling column. Output is the cards under the picture: its row
# goes to the picture and then opens the cards of the group it names. Every
# value is an AutomationId, so a translated run finds the same controls. A
# group carries the id its tab button had, and it is in the tree only while
# its section shows and the selected device has that group.
$script:PadTabs = @{
    "Preview"           = @{ Section = "Section_Buttons"; Part = "TabController" }
    "Mappings"          = @{ Section = "Section_Buttons"; Part = "MappingsTab" }
    "Output"            = @{ Section = "Section_Buttons"; Part = "TabController"; Cards = "OutputTab" }
    "Sticks"            = @{ Section = "Section_Sticks"; Column = "SticksSectionScroll"; Group = "TabSticks" }
    "Triggers"          = @{ Section = "Section_Sticks"; Column = "SticksSectionScroll"; Group = "TabTriggers" }
    "Mouse"             = @{ Section = "Section_Sticks"; Column = "SticksSectionScroll"; Group = "TabMouse" }
    "Force Feedback"    = @{ Section = "Section_Rumble"; Column = "RumbleSectionScroll"; Group = "TabForceFeedback" }
    "Impulse Triggers"  = @{ Section = "Section_Rumble"; Column = "RumbleSectionScroll"; Group = "TabImpulseTriggers" }
    "Adaptive Triggers" = @{ Section = "Section_Rumble"; Column = "RumbleSectionScroll"; Group = "TabAdaptiveTriggers" }
    "Wheel"             = @{ Section = "Section_Rumble"; Column = "RumbleSectionScroll"; Group = "TabWheel" }
    "Bass Shakers"      = @{ Section = "Section_Rumble"; Column = "RumbleSectionScroll"; Group = "BassShakersTab" }
    "Gyro"              = @{ Section = "Section_Motion"; Column = "MotionSectionScroll"; Group = "TabGyro" }
    "Touchpad"          = @{ Section = "Section_Motion"; Column = "MotionSectionScroll"; Group = "TabTouchpad" }
    "Pointer"           = @{ Section = "Section_Motion"; Column = "MotionSectionScroll"; Group = "TabPointer" }
    "Lighting"          = @{ Section = "Section_Lights"; Column = "LightsSectionScroll"; Group = "TabLighting" }
    "Audio"             = @{ Section = "Section_Lights"; Column = "LightsSectionScroll"; Group = "TabAudio" }
    "Macros"            = @{ Section = "Section_Macros"; Part = "MacrosTab" }
    "Menus"             = @{ Section = "Section_Macros"; Part = "MenusTab" }
}

# A section button or a part button of the pad page, by its AutomationId.
# The six section buttons are the page's own children and are looked up
# among those alone: a few elements, where a search under the page reads its
# thousands (0.8 s a search on Sticks & Triggers, measured 2026-11-13). A
# part button sits under the content pane and is searched for under the
# page. One 500 ms retry was not enough. A page opens and its header lands a
# beat later, so menu-macro-cell and menu-icon-packs failed every run on
# "Tab 'Menus' not found" while the header plainly carried the section.
function Find-PadStripButton {
    param([string]$Aid, [int]$Tries = 9)
    $ownChild = New-Object System.Windows.Automation.AndCondition(@(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Aid)),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::RadioButton))))
    for ($ti = 0; $ti -lt $Tries; $ti++) {
        if ($ti -gt 0) { Start-Sleep -Milliseconds 500 }
        $padPage = Find-UIA -Aid "PadPageView"
        if ($padPage -and $Aid.StartsWith("Section_", [StringComparison]::Ordinal)) {
            $el = $null
            try { $el = $padPage.FindFirst($TC, $ownChild) } catch { }
            if ($el) { return $el }
        }
        $searchIn = if ($padPage) { $padPage } else { $script:uiaWin }
        $el = Find-UIA -Parent $searchIn -Aid $Aid -CT ([System.Windows.Automation.ControlType]::RadioButton)
        if ($el) { return $el }
    }
    return $null
}

# Select a section button or a part button and confirm it took. The
# selection pattern comes first: a Select checks the button, and its Checked
# handler shows the section or the part as a click does, with the pointer
# left parked. A click is the fallback for a button that offers no pattern
# or does not read selected after its Select.
function Select-PadStripButton {
    param($El, [string]$Label)
    try {
        $sip = $El.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        if (-not $sip.Current.IsSelected) { $sip.Select(); Start-Sleep -Milliseconds 600 }
        if ($sip.Current.IsSelected) { Write-Host "  Select '$Label' (SelectionItemPattern)"; return $true }
        Write-Host "  .. $Label did not select by pattern, clicking" -ForegroundColor DarkGray
    } catch {
        Write-Host "  .. $Label offers no SelectionItem ($($_.Exception.Message)), clicking" -ForegroundColor DarkGray
    }
    return ((Click-El $El -Label $Label) -eq $true)
}

# The names of the section buttons the header shows now.
function Get-PadSectionNames {
    $pp = Find-UIA -Aid "PadPageView"
    if (-not $pp) { return @() }
    $rb = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::RadioButton)
    # The section buttons are the page's own children. The part buttons sit
    # under the content pane.
    return @($pp.FindAll($TC, $rb) | ForEach-Object { $_.Current.Name })
}

# Bring an element of a scrolled view to a place in that view, through the
# view's scroll pattern, so the pointer stays parked and no wheel turns. The
# view is a section's column of the pad page (SticksSectionScroll and the
# rest), the Buttons section's ButtonsScroll, or an extra's PageScroll under
# -PageAid ExtrasPageView. The element is a group by its
# AutomationId, an element by its exact name (with -Type, a ControlType's
# name such as Text), searched under -Within when that is given, or the
# element itself. WPF reports an element's whole rectangle whether or not it
# is in view (UIElementAutomationPeer.GetBoundingRectangleCore), so the
# position is set in one move, from the element's distance to the view's
# top. -At is where its top lands, as a part of the view's height, and
# -Margin the pixels left above it. An element that reads no rectangle is
# stepped to from the view's top, a part of a screen at a time, until it
# reads one. False when the view or the element is not on the page, which is
# how a recipe learns the selected device has no such part. -Quiet is for a
# caller that asks again and again while the group may still be on its way.
function Scroll-PadGroupToTop {
    param([string]$ColumnAid, [string]$GroupAid, [string]$Label, [int]$Tries = 8, [switch]$Quiet,
          [string]$Name, [string]$Type, [string]$Within, $Element,
          [double]$At = 0, [int]$Margin = 12, [string]$PageAid = "PadPageView")
    $what = if ($GroupAid) { $GroupAid } elseif ($Name) { "'$Name'" } else { "the element" }
    $ct = $null
    if ($Type) {
        $field = [System.Windows.Automation.ControlType].GetField($Type)
        if ($field) { $ct = $field.GetValue($null) }
    }
    $pane = $null; $head = $Element
    for ($i = 0; $i -lt $Tries -and -not ($pane -and $head); $i++) {
        if ($i -gt 0) { Start-Sleep -Milliseconds 400 }
        $page = Find-UIA -Aid $PageAid
        $searchIn = if ($page) { $page } else { $script:uiaWin }
        if (-not $pane) { $pane = Find-UIA -Parent $searchIn -Aid $ColumnAid }
        if ($pane -and -not $head) {
            $scope = if ($Within) { Find-UIA -Parent $pane -Aid $Within } else { $pane }
            if ($scope) {
                if ($GroupAid) { $head = Find-UIA -Parent $scope -Aid $GroupAid }
                elseif ($ct) { $head = Find-UIA -Parent $scope -Name $Name -CT $ct }
                elseif ($Name) { $head = Find-UIA -Parent $scope -Name $Name }
            }
        }
    }
    if (-not $pane) {
        if (-not $Quiet) { Write-Host "  !! ${Label}: its scrolled view ($ColumnAid) is not on the page" -ForegroundColor Yellow }
        return $false
    }
    if (-not $head) {
        if (-not $Quiet) { Write-Host "  !! ${Label}: the page has no $what for the selected device" -ForegroundColor Yellow }
        return $false
    }
    try {
        $sp = $pane.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        # A view that fits its pane has nothing to scroll, and everything in
        # it is in view.
        if (-not $sp.Current.VerticallyScrollable) { return $true }
        $noScroll = [System.Windows.Automation.ScrollPattern]::NoScroll
        $pr = Get-Rect $pane
        if ($null -eq $pr) { return $false }
        $view = $sp.Current.VerticalViewSize
        if ($view -le 0 -or $view -ge 100) { return $true }
        # How far the view can move, in the units the rectangles are read in.
        $range = ($pr.Height * 100.0 / $view) - $pr.Height
        $hr = Get-Rect $head
        if ($null -eq $hr) {
            $stepPct = 100.0 * ($pr.Height * 0.7) / $range
            $pct = 0.0
            while ($true) {
                $sp.SetScrollPercent($noScroll, [math]::Min(100.0, $pct))
                Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 150
                $hr = Get-Rect $head
                if ($null -ne $hr -or $pct -ge 100.0) { break }
                $pct += $stepPct
            }
            if ($null -eq $hr) {
                if (-not $Quiet) { Write-Host "  !! ${Label}: $what never read a rectangle" -ForegroundColor Yellow }
                return $false
            }
        }
        # Where the view stands now, then where it must stand for the
        # element's top to land at its place.
        $cur = [math]::Max(0.0, $sp.Current.VerticalScrollPercent) / 100.0 * $range
        $place = $pr.Y + $At * $pr.Height + $Margin
        $want = ($cur + $hr.Y - $place) / $range * 100.0
        $sp.SetScrollPercent($noScroll, [math]::Max(0.0, [math]::Min(100.0, $want)))
        Start-Sleep -Milliseconds 500
        $hr = Get-Rect $head
        if ($null -ne $hr -and $hr.Y -ge $pr.Y -and $hr.Y -lt ($pr.Y + $pr.Height)) { return $true }
        if (-not $Quiet) { Write-Host "  !! ${Label}: $what did not come into view" -ForegroundColor Yellow }
        return $false
    } catch {
        Write-Host "  !! ${Label}: the view would not scroll ($($_.Exception.Message))" -ForegroundColor Yellow
        return $false
    }
}

# The window's scale: screen pixels for each pixel of its layout.
function Get-WindowScale {
    $dpi = 0
    try { $dpi = [Win32]::GetDpiForWindow([IntPtr]$script:hwnd) } catch { }
    if ($dpi -le 0) { return 1.0 }
    return $dpi / 96.0
}

# The screen rectangle of the controller page's picture: the one of its six
# views that shows. A view that does not show is out of the Control view
# (UIElementAutomationPeer.IsControlElementCore), and Get-Rect gives $null
# for an empty rectangle, so the first rectangle found is the picture's.
function Get-PictureRect {
    $pp = Find-UIA -Aid "PadPageView"
    if (-not $pp) { return $null }
    $ids = @("ControllerModel3D", "ControllerModel2D", "ControllerSchematic", "KBMPreview", "MidiPreview", "VRPreview")
    [System.Windows.Automation.Condition[]]$conds = @($ids | ForEach-Object {
        New-Object System.Windows.Automation.PropertyCondition([System.Windows.Automation.AutomationElement]::AutomationIdProperty, $_) })
    $or = New-Object System.Windows.Automation.OrCondition(, $conds)
    $views = @()
    try { $views = @($pp.FindAll($TD, $or)) } catch { return $null }
    foreach ($v in $views) { $r = Get-Rect $v; if ($r) { return $r } }
    return $null
}

# The pad index of the first created slot of a controller type, found as
# Write-StagedScene finds it: AppSettings/SlotCreated and
# AppSettings/SlotControllerTypes, one element for each pad. Types: Xbox 0,
# PlayStation 1, Extended 2, MIDI 3, Keyboard + Mouse 4, Nintendo 5, VR 6
# (VirtualControllerTypes.cs). -1 when there is none. A read can land
# mid-write, so it tries again, as Get-SavedViewMode does.
function Get-SlotPadIndex {
    param([int]$Type)
    for ($i = 0; $i -lt 5; $i++) {
        try {
            $sx = Read-SettingsXml $PadForgeXml
            $app = $sx.DocumentElement.SelectSingleNode("AppSettings")
            if (-not $app) { return -1 }
            $created = @($app.SelectNodes("SlotCreated/*"))
            $types = @($app.SelectNodes("SlotControllerTypes/*"))
            for ($s = 0; $s -lt [math]::Min($created.Count, $types.Count); $s++) {
                if ("$($created[$s].InnerText)".Trim() -eq "true" -and "$($types[$s].InnerText)".Trim() -eq "$Type") { return $s }
            }
            return -1
        } catch { Start-Sleep -Seconds 1 }
    }
    return -1
}

# Opens the controller page of the first slot of a type through its sidebar
# entry, Nav_Pad<pad index + 1>, by the entry's selection pattern (Nav). The
# window answers that as it answers a click (NavItemAutomationPeer,
# MainWindow.ActivateNavItem). No click: a controller's entry holds its
# power switch and its type chip, and a click on its middle can land on
# either. The entry reads selected once its page has been asked for. The
# window ignores the request while it rebuilds its controller entries, and a
# long run's tree degrades, so a request not taken in 10 s is made once more
# on a fresh process (Reset-PadForgeUia). Returns the PadPageView, or $null.
# The opened slot's entry is kept in $script:OpenSlotTag, which tells
# Drop-RowPick whose picture holds a pick.
$script:OpenSlotTag = $null
function Open-SlotPage {
    param([int]$Type, [string]$Label)
    $pad = Get-SlotPadIndex $Type
    if ($pad -lt 0) { Write-Host "  !! ${Label}: no created slot of type $Type" -ForegroundColor Red; return $null }
    $tag = "Pad" + ($pad + 1)
    for ($attempt = 1; $attempt -le 2; $attempt++) {
        if (Nav $tag) {
            $clock = [System.Diagnostics.Stopwatch]::StartNew()
            while ($clock.Elapsed.TotalSeconds -lt 10) {
                $selected = $false
                try {
                    $sip = (Find-SidebarEntry $tag).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
                    $selected = $sip.Current.IsSelected
                } catch { }
                if ($selected) {
                    $pp = Find-UIA -Aid "PadPageView"
                    if ($pp) {
                        $script:WheelUnsafe = "the controller page"
                        $script:OpenSlotTag = $tag
                        Write-Host "  opened $Label through Nav_$tag"
                        return $pp
                    }
                }
                Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 250
            }
        }
        if ($attempt -eq 1) { Reset-PadForgeUia -ExePath $PadForgeExe | Out-Null }
    }
    Write-Host "  !! $Label did not open its controller page" -ForegroundColor Red
    return $null
}

# Set while the controller page or an extra's page shows (Open-SlotPage,
# Open-Extra), cleared by Nav and by a fresh process (Wait-PadForgeReady).
# A wheel turned there changes what the pointer rests on: the 3D view zooms
# and keeps the zoom, a closed picker with the focus takes its next choice,
# an EQ handle changes its Q. Those pages scroll through a scrolled view's
# scroll pattern (Scroll-PadGroupToTop).
$script:WheelUnsafe = $null

# False, and a state failure, while the wheel flag is set.
function Test-WheelSafe {
    if (-not $script:WheelUnsafe) { return $true }
    Write-Host "  !! no wheel on $($script:WheelUnsafe): scroll its view by its scroll pattern" -ForegroundColor Red
    $script:StateFailures += "a wheel scroll was asked for on $($script:WheelUnsafe)"
    return $false
}

# Open every fold card and every More row under an element of the pad page,
# through each one's expand pattern, so the pointer stays parked. Cards open
# small since PadForge 6 (#574): some fold to one line and some keep settings
# under a More row, and a shot wants every setting in view. The element is
# the group of output cards under the picture, or a section's scrolling
# column, each of which has a peer. False when it is not on the page, which
# is how a recipe learns the slot type has no such cards.
function Open-PadCards {
    param([string]$GroupAid, [string]$Label, [int]$Tries = 6, [switch]$Quiet)
    $group = $null
    for ($i = 0; $i -lt $Tries -and -not $group; $i++) {
        if ($i -gt 0) { Start-Sleep -Milliseconds 400 }
        $padPage = Find-UIA -Aid "PadPageView"
        $searchIn = if ($padPage) { $padPage } else { $script:uiaWin }
        $group = Find-UIA -Parent $searchIn -Aid $GroupAid
    }
    if (-not $group) {
        if (-not $Quiet) { Write-Host "  !! ${Label}: the page has no such group ($GroupAid) for this slot" -ForegroundColor Yellow }
        return $false
    }
    $canExpand = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::IsExpandCollapsePatternAvailableProperty, $true)
    $opened = 0
    # Two passes: a More row inside a fold card is in the tree once its card
    # is open.
    for ($pass = 0; $pass -lt 2; $pass++) {
    foreach ($card in $group.FindAll($TD, $canExpand)) {
        # A fold card and a More row are Expanders, which report as a group.
        # A combo box inside an open card expands too and is left alone.
        if ($card.Current.ControlType -ne [System.Windows.Automation.ControlType]::Group) { continue }
        try {
            $ecp = $card.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($ecp.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Expanded) { $ecp.Expand() }
            $opened++
        } catch {
            Write-Host "  .. ${Label}: a card would not open ($($_.Exception.Message))" -ForegroundColor DarkGray
        }
    }
    if ($opened -gt 0) { Start-Sleep -Milliseconds 500 }
    }
    return $true
}

# Go to what was a tab of the pad page, by its English name: select its
# section, then its part, or bring its group to the top of the section's
# column. True once it is in view.
function Tab {
    param([string]$Name)
    $t = $script:PadTabs[$Name]
    if (-not $t) {
        Write-Host "  !! Tab '$Name' is not a tab of the pad page" -ForegroundColor Red
        return $false
    }
    $section = Find-PadStripButton -Aid $t.Section
    if (-not $section) { $section = Find-UIARetry -Aid $t.Section -Retries 4 -DelayMs 500 }
    $ok = $false
    if ($section) {
        if (Select-PadStripButton -El $section -Label "Section of ${Name}") {
            if ($t.ContainsKey("Part")) {
                # A part switch is in the tree once its section shows.
                $part = Find-PadStripButton -Aid $t.Part
                if ($part) { $ok = Select-PadStripButton -El $part -Label "Tab:$Name" }
                if ($ok -and $t.ContainsKey("Cards")) { $ok = Open-PadCards -GroupAid $t.Cards -Label "Tab:$Name" }
            } else {
                # Open the section's cards first: they change how far down
                # the group sits.
                $null = Open-PadCards -GroupAid $t.Column -Label "Tab:$Name" -Tries 2 -Quiet
                $ok = Scroll-PadGroupToTop -ColumnAid $t.Column -GroupAid $t.Group -Label "Tab:$Name"
            }
        }
    }
    if ($ok) { return $true }
    # Name what the header DOES carry. "Tab X not found" on its own sent two
    # shots through four releases with nobody able to say whether the tab was
    # absent, renamed, or just late. A section the header does not show has
    # nothing for the selected device.
    if (Find-UIA -Aid "PadPageView") {
        $have = @(Get-PadSectionNames)
        Write-Host ("  !! Tab '$Name' not reached. The header carries ({0}): {1}" -f $have.Count, ($have -join " | ")) -ForegroundColor Yellow
    } else {
        Write-Host "  !! Tab '$Name' not reached, and PadPageView was not found either" -ForegroundColor Yellow
    }
    # Leave a picture. UIA saying "not there" is one layer, and the Grip card
    # proved that layer can be wrong while the screen is right.
    try {
        [Win32]::ForceFG($script:hwnd)
        Start-Sleep -Milliseconds 300
        $tr = New-Object Win32+RECT
        [Win32]::GetWindowRect($script:hwnd, [ref]$tr) | Out-Null
        $tw = $tr.Right - $tr.Left; $th = $tr.Bottom - $tr.Top
        $tbmp = New-Object System.Drawing.Bitmap($tw, $th)
        $tg = [System.Drawing.Graphics]::FromImage($tbmp)
        $tg.CopyFromScreen($tr.Left, $tr.Top, 0, 0, [System.Drawing.Size]::new($tw, $th))
        $tg.Dispose()
        $tp = Join-Path (Join-Path $env:TEMP "PadForge_Capture") (("tabfail-" + ($Name -replace "[^A-Za-z0-9]", "")) + ".png")
        $tbmp.Save($tp, [System.Drawing.Imaging.ImageFormat]::Png)
        $tbmp.Dispose()
        Write-Host "  .. tab-failure screenshot: $tp" -ForegroundColor DarkGray
    } catch { }
    return $false
}

# Wait for what was a device-gated tab to come onto the pad page: Audio,
# Adaptive Triggers, Pointer and the rest follow the selected device, and the
# gate propagates up to about 10 s after a cold bring-up. Each try goes to
# the tab, which is the only way to see a group: it is in the tree only
# while its section shows. True with the tab in view.
function Wait-PadTab {
    param([string]$Name, [int]$Tries = 12, [int]$DelayMs = 1000)
    $t = $script:PadTabs[$Name]
    if (-not $t) { return $false }
    for ($w = 0; $w -lt $Tries; $w++) {
        Start-Sleep -Milliseconds $DelayMs
        # A section with nothing for the device is not in the header yet.
        $section = Find-PadStripButton -Aid $t.Section -Tries 1
        if (-not $section) { continue }
        if (-not (Select-PadStripButton -El $section -Label "Section of ${Name}")) { continue }
        if ($t.ContainsKey("Part")) {
            $part = Find-PadStripButton -Aid $t.Part -Tries 2
            if ($part -and (Select-PadStripButton -El $part -Label "Tab:$Name")) {
                if (-not $t.ContainsKey("Cards")) { return $true }
                if (Open-PadCards -GroupAid $t.Cards -Label "Tab:$Name" -Tries 1) { return $true }
            }
        } else {
            $null = Open-PadCards -GroupAid $t.Column -Label "Tab:$Name" -Tries 1 -Quiet
            if (Scroll-PadGroupToTop -ColumnAid $t.Column -GroupAid $t.Group -Label "Tab:$Name" -Tries 1 -Quiet) { return $true }
        }
    }
    return $false
}

# Select a device in the pad page's Driven by line by name, so the
# device-gated groups (Impulse Triggers, Wheel, etc.) follow it. A slot can
# carry several devices, each a pill in the line, and the groups reflect
# whichever pill is selected. The line is a list found by its AutomationId,
# Pad_DrivenByList, and each pill is a list item named for its device.
function Select-MappedDevice {
    param([string]$NamePart, [int]$Retries = 3)
    for ($smAttempt = 1; $smAttempt -le $Retries; $smAttempt++) {
        if (Select-MappedDeviceOnce $NamePart) { return $true }
        Write-Host "  Select-MappedDevice '$NamePart' attempt $smAttempt failed; retrying" -ForegroundColor DarkGray
        Start-Sleep -Milliseconds 900
    }
    return $false
}
function Select-MappedDeviceOnce {
    param([string]$NamePart)
    $padPage = Find-UIA -Aid "PadPageView"
    if (-not $padPage) { Write-Host "  !! Select-MappedDevice: no PadPageView" -ForegroundColor Yellow; return $false }
    $list = Find-UIA -Parent $padPage -Aid "Pad_DrivenByList"
    if (-not $list) { Write-Host "  !! Select-MappedDevice: no Driven by line (Pad_DrivenByList) on the page" -ForegroundColor Yellow; return $false }
    $liCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    # Every pill is in the tree: the line wraps and never scrolls, so it
    # holds back none of its items.
    $match = $null
    $items = @()
    foreach ($it in $list.FindAll($TD, $liCond)) {
        $items += $it.Current.Name
        if (-not $match -and $it.Current.Name -like "*$NamePart*") { $match = $it }
    }
    if ($match) {
        try { $match.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
        catch { Click-El $match -Label "device '$NamePart'" | Out-Null }
        Start-Sleep -Milliseconds 1200
        Write-Host "  Selected mapped device '$NamePart'" -ForegroundColor Green
        return $true
    }
    # NAME WHAT THE LINE ACTUALLY HOLDS. Three runs were spent guessing why
    # a device "was not in the dropdown" when the answer is one list.
    Write-Host "  !! mapped device '$NamePart' not found in the Driven by line. It holds: $($items -join ' | ')" -ForegroundColor Yellow
    return $false
}

# Selects the row of the mapping list (the List view) whose name starts with
# "<output> <-", the arrow being U+2190. A row reads as its item, the output
# then the source (MappingItem.ToString). Selecting it opens it and makes its
# control the picked one (PadPage.MappingDataGrid_SelectionChanged). Folded
# bands are opened first. A row out of the realized range has no peer, so
# the table is paged through its own scroll pattern, from the top, or from
# the end with -FromEnd, until the row is in the tree. Returns the row, or
# $null.
function Select-MappingRow {
    param([string]$Output, [switch]$FromEnd)
    $pp = Find-UIA -Aid "PadPageView"
    $grid = if ($pp) { Find-UIA -Parent $pp -Aid "MappingDataGrid" } else { $null }
    if (-not $grid) { Write-Host "  !! no mapping list on the page" -ForegroundColor Red; return $null }
    $null = Open-PadCards -GroupAid "MappingDataGrid" -Label "List" -Tries 1 -Quiet
    $prefix = $Output + " " + [char]0x2190 + " "
    $rowCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::DataItem)
    $sp = $null
    try { $sp = $grid.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern) } catch { }
    $paged = $false
    try { $paged = ($null -ne $sp) -and $sp.Current.VerticallyScrollable } catch { }
    try {
        if ($paged) { $sp.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, $(if ($FromEnd) { 100.0 } else { 0.0 })) }
        for ($page = 0; $page -lt 40; $page++) {
            Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 200
            foreach ($row in $grid.FindAll($TD, $rowCond)) {
                if (-not "$($row.Current.Name)".StartsWith($prefix, [StringComparison]::Ordinal)) { continue }
                $sel = $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
                $sel.Select()
                Start-Sleep -Milliseconds 600
                if ($sel.Current.IsSelected) {
                    Write-Host "  row '$($row.Current.Name)' selected"
                    $script:RowPicked = $true
                    $script:RowPickedTag = $script:OpenSlotTag
                    return $row
                }
            }
            if (-not $paged) { break }
            $before = $sp.Current.VerticalScrollPercent
            $step = if ($FromEnd) { [System.Windows.Automation.ScrollAmount]::LargeDecrement } else { [System.Windows.Automation.ScrollAmount]::LargeIncrement }
            $sp.Scroll([System.Windows.Automation.ScrollAmount]::NoAmount, $step)
            Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 200
            if ($sp.Current.VerticalScrollPercent -eq $before) { break }
        }
    } catch {
        Write-Host "  !! the mapping list would not be read ($($_.Exception.Message))" -ForegroundColor Red
        return $null
    }
    Write-Host "  !! no row of the list starts '$prefix'" -ForegroundColor Red
    return $null
}

# Picks a control through its list row and shows its lines under the
# picture: the List view, the row, the Picture view, then the bar's name
# brought near the top of ButtonsScroll so the bar and the row's lines fill
# the frame. The bar shows the picked row's own lines, the ones an open row
# of the list shows (PadPage.xaml, PictureBar and PickedLines), so there is
# nothing to open: the More Options switch the bar had is gone. True with
# the bar in view.
function Open-PickedRow {
    param([string]$Output, [switch]$FromEnd, [string]$Label)
    if (-not (Tab "Mappings")) { return $false }
    if (-not (Select-MappingRow -Output $Output -FromEnd:$FromEnd)) { return $false }
    if (-not (Tab "Preview")) { return $false }
    $pp = Find-UIA -Aid "PadPageView"
    $let = if ($pp) { Find-UIA -Parent $pp -Aid "Pad_PickedLetGo" } else { $null }
    if (-not $let) { Write-Host "  !! ${Label}: the picture shows no bar for the picked control" -ForegroundColor Red; return $false }
    if (-not (Scroll-PadGroupToTop -ColumnAid "ButtonsScroll" -GroupAid "PickedNameText" -Margin 16 -Label $Label)) { return $false }
    Fit-PickedBarToFoot
    Wait-ModelStill
    return $true
}

# The picked control's lines end where the first card under them, SOCD,
# starts. With the bar's name at the view's top, a short row left SOCD and
# Keep Controller Awake in the frame and the picture cut higher than the
# lines needed (mapping-sensitivity, mapping-rapid-trigger, pad-stick-trim
# and mapping-motion-rows of the 6.1.0 run). When the card stands in the
# view, the view goes back up until the card's top is at the view's foot, so
# the frame keeps all of the lines and as much of the picture as they leave
# room for. The picture keeps the height the viewport leaves after a plain
# bar (PadPage.SyncButtonsLayout), so a row with two sources and their
# options still cuts its top.
function Fit-PickedBarToFoot {
    $pp = Find-UIA -Aid "PadPageView"
    $pane = if ($pp) { Find-UIA -Parent $pp -Aid "ButtonsScroll" } else { $null }
    $card = if ($pane) { Find-UIA -Parent $pane -Aid "SocdFoldCard" } else { $null }
    if (-not $pane -or -not $card) { return }
    try {
        $sp = $pane.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if (-not $sp.Current.VerticallyScrollable) { return }
        $pr = Get-Rect $pane
        $cr = Get-Rect $card
        if ($null -eq $pr -or $null -eq $cr) { return }
        $view = $sp.Current.VerticalViewSize
        if ($view -le 0 -or $view -ge 100) { return }
        $range = ($pr.Height * 100.0 / $view) - $pr.Height
        $foot = $pr.Y + $pr.Height - 8
        if ($cr.Y -ge $foot) { return }
        $cur = [math]::Max(0.0, $sp.Current.VerticalScrollPercent) / 100.0 * $range
        $want = ($cur - ($foot - $cr.Y)) / $range * 100.0
        $sp.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, [math]::Max(0.0, [math]::Min(100.0, $want)))
        Start-Sleep -Milliseconds 300
    } catch {
        Write-Host "  .. the view did not come back to the bar's foot ($($_.Exception.Message))" -ForegroundColor DarkGray
    }
}

# A control picked through its list row stays picked for its slot, and its
# ring on the picture and the bar under it would be in every later frame of
# that slot's picture. So a recipe that picked a row ends here and lets go
# of it as a user does: the slot's page is opened again when another page
# shows, its picture is brought up (the bar shows only in the picture's
# view, PadViewModel.ShowPictureBar), and the cross at the bar's end,
# Pad_PickedLetGo, is pressed through its invoke pattern, which runs its
# click (PadPage.PickedLetGo_Click, LetGoOfThePick: the bar and the ring
# go). The pick is gone once the cross has left the tree while the page's
# 2D/3D toggle is still found beside the picture. Only a pick that stays
# costs a fresh process. Select-MappingRow sets the flag and the slot's
# sidebar entry, and a fresh process clears both (Wait-PadForgeReady).
$script:RowPicked = $false
$script:RowPickedTag = $null
function Drop-RowPick {
    if (-not $script:RowPicked) { return $true }
    $gone = $false
    try {
        $tag = $script:RowPickedTag
        $onPage = $false
        if ($tag) {
            $sip = (Find-SidebarEntry $tag).GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            $onPage = $sip.Current.IsSelected -and [bool](Find-UIA -Aid "PadPageView")
            if (-not $onPage -and (Nav $tag)) {
                $clock = [System.Diagnostics.Stopwatch]::StartNew()
                while (-not $onPage -and $clock.Elapsed.TotalSeconds -lt 10) {
                    Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 250
                    $onPage = $sip.Current.IsSelected -and [bool](Find-UIA -Aid "PadPageView")
                }
                if ($onPage) { $script:WheelUnsafe = "the controller page" }
            }
        }
        if ($onPage -and (Tab "Preview")) {
            $pp = Find-UIA -Aid "PadPageView"
            $let = if ($pp) { Find-UIA -Parent $pp -Aid "Pad_PickedLetGo" } else { $null }
            if ($let) {
                $let.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                for ($w = 0; $w -lt 10 -and -not $gone; $w++) {
                    Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 200
                    $pp = Find-UIA -Aid "PadPageView"
                    $gone = $pp -and (Find-UIA -Parent $pp -Aid "ViewModeToggle") -and -not (Find-UIA -Parent $pp -Aid "Pad_PickedLetGo")
                }
            }
        }
    } catch {
        Write-Host "  .. the picked row could not be let go of ($($_.Exception.Message))" -ForegroundColor DarkGray
    }
    if ($gone) {
        Write-Host "  the picked row was let go of (Pad_PickedLetGo)" -ForegroundColor DarkGray
        $script:RowPicked = $false
        $script:RowPickedTag = $null
        return $true
    }
    Write-Host "  a row stays picked: a fresh process puts the picture back as it opens" -ForegroundColor DarkGray
    # A frame after the restart shows the engine as it was before it.
    $wasForging = [bool](Find-UIA -Name "Forging")
    $back = ((Reset-PadForgeUia -ExePath $PadForgeExe) -eq $true)
    if ($back -and $wasForging) { Wait-EngineForging | Out-Null }
    return $back
}

# Selects an item of a list on the controller page: the Macros list or the
# Menus list (MacroList, MenuList: an item reads as its name), a macro's
# steps (ActionsList: an item reads as what it does) or a menu's cells
# (CellsList: an item reads as its label). -Index picks by place instead of
# by name. A step or a cell opens in place when it is selected. Returns the
# selected item, or $null.
function Select-PadListItem {
    param([string]$ListAid, [string]$Name, [int]$Index = -1)
    $pp = Find-UIA -Aid "PadPageView"
    $list = if ($pp) { Find-UIA -Parent $pp -Aid $ListAid } else { $null }
    if (-not $list) { Write-Host "  !! no list $ListAid on the page" -ForegroundColor Red; return $null }
    $liCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $items = @()
    try { $items = @($list.FindAll($TC, $liCond)) } catch { }
    $hit = $null
    if ($Index -ge 0) {
        if ((Get-Count $items) -gt $Index) { $hit = $items[$Index] }
    } else {
        foreach ($it in $items) { if ("$($it.Current.Name)" -eq $Name) { $hit = $it; break } }
    }
    $asked = if ($Index -ge 0) { "item $Index" } else { "'$Name'" }
    if (-not $hit) {
        $have = @($items | ForEach-Object { "$($_.Current.Name)" }) -join ' | '
        Write-Host "  !! $ListAid holds no $asked. It holds: $have" -ForegroundColor Red
        return $null
    }
    try {
        $sel = $hit.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
        $sel.Select()
        Start-Sleep -Milliseconds 700
        if ($sel.Current.IsSelected) { Write-Host "  ${ListAid}: $asked selected"; return $hit }
    } catch {
        Write-Host "  !! $ListAid would not select $asked ($($_.Exception.Message))" -ForegroundColor Red
        return $null
    }
    Write-Host "  !! $ListAid did not take $asked" -ForegroundColor Red
    return $null
}

# Where each scrolled shot of the controller page frames: the scrolled view,
# then the element brought to it, by its AutomationId or by its exact name
# (English, as every run is), searched under Within when that is given. At
# is where the element's top lands, as a part of the view's height.
# PadSectionsTests holds every row against the page.
$script:PadAnchors = @{
    "pad-sticks-deadzone-dropdown"      = @{ Column = "SticksSectionScroll"; Aid = "DeadZoneShapeCombo"; At = 0.15 }
    "pad-sticks-sensitivity-dropdown"   = @{ Column = "SticksSectionScroll"; Aid = "SensitivityBothCombo"; At = 0.15 }
    "pad-sticks-boundary-calibration"   = @{ Column = "SticksSectionScroll"; Name = "Range"; Type = "Text"; Within = "TabSticks" }
    "pad-sticks-momentum"               = @{ Column = "SticksSectionScroll"; Name = "Momentum"; Type = "Text"; Within = "TabSticks"; At = 0.3 }
    "pad-triggers-sensitivity-dropdown" = @{ Column = "SticksSectionScroll"; Aid = "TriggerPresetCombo"; At = 0.15 }
    "pad-trigger-instrument"            = @{ Column = "SticksSectionScroll"; Name = "Raw"; Type = "Text"; Within = "TabTriggers"; At = 0.45 }
    "pad-motor-activity"                = @{ Column = "RumbleSectionScroll"; Name = "Motor Activity"; Type = "Text"; Within = "TabForceFeedback"; At = 0.2 }
    "pad-trigger-routing"               = @{ Column = "RumbleSectionScroll"; Aid = "AudioRumbleFoldCard" }
    "pad-steering-angle-rumble"         = @{ Column = "RumbleSectionScroll"; Aid = "SteeringAngleRumbleToggle"; At = 0.1 }
    "pad-wheel-centering"               = @{ Column = "RumbleSectionScroll"; Name = "Centering"; Type = "Text"; Within = "TabWheel"; At = 0.02 }
    "pad-wheel-centering-more"          = @{ Column = "RumbleSectionScroll"; Aid = "Pad_More_Centering" }
    "pad-gyro-grip"                     = @{ Column = "MotionSectionScroll"; Aid = "GyroGripCard" }
    "pad-gyro-engage"                   = @{ Column = "MotionSectionScroll"; Aid = "GyroEngageCard" }
    "pad-gyro-tilt"                     = @{ Column = "MotionSectionScroll"; Aid = "GyroTiltFoldCard" }
    "pad-touchpad-momentum"             = @{ Column = "MotionSectionScroll"; Aid = "Pad_More_TouchpadMouse" }
    "pad-audio-dsp"                     = @{ Column = "LightsSectionScroll"; Aid = "CrossfeedFoldCard" }
    "pad-audio-steam-grips"             = @{ Column = "LightsSectionScroll"; Name = "Play DualSense Haptics on This Controller"; Type = "Text"; Within = "TabAudio"; At = 0.55 }
    "pad-rumble-steam-grips"            = @{ Column = "RumbleSectionScroll"; Name = "Steady Rumble"; Type = "Text"; Within = "TabForceFeedback"; At = 0.65 }
    "pad-lighting-guide-led"            = @{ Column = "LightsSectionScroll"; Aid = "GuideLedCard" }
    "pad-lighting-game-color"           = @{ Column = "LightsSectionScroll"; Aid = "GameColorHoldBox"; At = 0.45 }
    "pad-lighting-peripheral"           = @{ Column = "LightsSectionScroll"; Aid = "PeripheralLightingCard" }
    "pad-kbm-socd"                      = @{ Column = "ButtonsScroll"; Aid = "KbmSocdFoldCard" }
    "pad-extended-configbar"            = @{ Column = "ButtonsScroll"; Name = "Extended Controller"; Type = "Text" }
    "menu-macro-cell"                   = @{ Column = "MacrosSectionScroll"; Aid = "CellsList" }
    "menu-open-menu-cell"               = @{ Column = "MacrosSectionScroll"; Aid = "CellsList" }
    "menu-icon-packs"                   = @{ Column = "MacrosSectionScroll"; Aid = "IconPackagesFoldCard" }
    "macro-turbo"                       = @{ Column = "MacrosSectionScroll"; Name = "Rate Curve"; Type = "Text"; At = 0.35 }
}

# Frames a shot from the table: its element placed in its section's view.
function Show-PadAnchor {
    param([string]$Shot)
    $a = $script:PadAnchors[$Shot]
    if (-not $a) { Write-Host "  !! no anchor for $Shot" -ForegroundColor Red; return $false }
    $at = if ($a.ContainsKey("At")) { [double]$a.At } else { 0 }
    $aid = if ($a.ContainsKey("Aid")) { [string]$a.Aid } else { "" }
    $name = if ($a.ContainsKey("Name")) { [string]$a.Name } else { "" }
    $type = if ($a.ContainsKey("Type")) { [string]$a.Type } else { "" }
    $within = if ($a.ContainsKey("Within")) { [string]$a.Within } else { "" }
    return (Scroll-PadGroupToTop -ColumnAid $a.Column -GroupAid $aid -Name $name -Type $type -Within $within -At $at -Label $Shot)
}

# Puts a scrolled view of the controller page at a place, through its scroll
# pattern: its top, or -Percent of the way down.
function Set-PadScroll {
    param([string]$ColumnAid, [double]$Percent = 0)
    $pp = Find-UIA -Aid "PadPageView"
    $pane = if ($pp) { Find-UIA -Parent $pp -Aid $ColumnAid } else { $null }
    if (-not $pane) { return }
    try {
        $sp = $pane.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if ($sp.Current.VerticallyScrollable) {
            $sp.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, [math]::Max(0.0, [math]::Min(100.0, $Percent)))
            Start-Sleep -Milliseconds 300
        }
    } catch { }
}

# A hash of a screen rectangle, for telling whether a click changed a view.
function Get-ScreenStripHash {
    param([int]$X, [int]$Y, [int]$W, [int]$H)
    $bmp = New-Object System.Drawing.Bitmap($W, $H)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($X, $Y, 0, 0, [System.Drawing.Size]::new($W, $H))
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Bmp)
    $bmp.Dispose()
    $sha = [System.Security.Cryptography.SHA256]::Create()
    $hash = [BitConverter]::ToString($sha.ComputeHash($ms.ToArray()))
    $sha.Dispose(); $ms.Dispose()
    return $hash
}

# An annotation overlay shot, taken with the overlay on. The 2D and 3D views
# share one switch per pad (PadViewModel.AnnotationOverlayEnabled), and a
# fresh app process starts with it on, so the frames are taken as the page
# opens when the toggle reads on. Only when it reads off, because an earlier
# step turned it off, is it pressed on, and it is never pressed off here.
# That press is checked twice: the model area's pixels must change and the
# toggle must then read on. A toggle that reads neither, or a press that
# fails that check, sets $script:AnnotationUnknown, and every later
# annotation shot is skipped, because a switch in an unknown state would put
# a bare view under an overlay's name.
#
# The 2D toggle is AutomationId "AnnotationToggle2D" and the 3D one
# "AnnotationToggle", each in its view's own row of buttons at the picture's
# top right. Where a search misses one, its point is measured from the
# picture's rectangle (Get-PictureRect), in layout pixels times the window's
# scale. The 2D toggle is the last button of its row: 22 in from the
# picture's right edge and 25 down (looked at 2026-11-13: 42 by 42 at 150 %,
# 12 px in). The 3D toggle sits left of Reset View, about 113 in and 22
# down, which is an estimate from the markup and was not measured.
#
# The frame that is compared leaves out the picture's top 48 layout pixels,
# where those buttons sit: a toggle's own color change is no proof that the
# labels came up.
#
# On 2026-09-22 the 2D click turned the toggle on and still no chip appeared.
# That was the app: the 2D view laid its chips out on the view's SizeChanged,
# which never fires when the overlay canvas is first shown. The view now
# listens to the canvas (Annotation2DLayoutTriggerTests).
#
# The toggles are plain buttons, with no TogglePattern to read. Two checks
# stand in for one. The pixels say the model changed, and changed back. The
# toggle's own chrome says which way: its glyph and ring turn ColdBrush
# (#58B6E4 on the dark theme, #1E6E9F on the light one, EmberTheme.cs, and the
# Sonic theme's secondary #9FD3FF, which the captures wear since 2026-12-02) while
# the overlay is on and carry none of it while it is off
# (UpdateAnnotationToggleChrome in ControllerModelView.Annotations.cs and
# ControllerModel2DView.Annotations.cs). A fresh process starts with the
# overlay on for every pad since PadForge 6 (PadViewModel's
# AnnotationOverlayEnabled, session-only), so the chain begins from a known
# state: the frames are taken with the overlay as the page opens, and it is
# switched on, and left on, only where an earlier step turned it off.
function Get-ColdPixelCount {
    param([int]$X, [int]$Y, [int]$W, [int]$H)
    $bmp = New-Object System.Drawing.Bitmap($W, $H)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($X, $Y, 0, 0, [System.Drawing.Size]::new($W, $H)); $g.Dispose()
    $n = 0
    for ($i = 0; $i -lt $W; $i++) {
        for ($j = 0; $j -lt $H; $j++) {
            $c = $bmp.GetPixel($i, $j)
            if (([math]::Abs($c.R - 0x58) -le 24 -and [math]::Abs($c.G - 0xB6) -le 24 -and [math]::Abs($c.B - 0xE4) -le 24) -or
                ([math]::Abs($c.R - 0x1E) -le 24 -and [math]::Abs($c.G - 0x6E) -le 24 -and [math]::Abs($c.B - 0x9F) -le 24) -or
                ([math]::Abs($c.R - 0x9F) -le 24 -and [math]::Abs($c.G - 0xD3) -le 24 -and [math]::Abs($c.B - 0xFF) -le 24)) { $n++ }
        }
    }
    $bmp.Dispose()
    return $n
}

function Capture-AnnotationOverlay {
    param([string]$Aid, [scriptblock]$FallbackPoint, [string[]]$Shots, [string]$Label)
    if (@($Shots | Where-Object { Want $_ }).Count -eq 0) { return }
    if ($script:AnnotationUnknown -or $script:ViewUnknown -or $script:StagingFailed) {
        Refuse-Shots $Shots "the view, the annotation overlay or the staging is in an unknown state"
        return
    }
    $btn = Find-UIA -Aid $Aid
    if (-not $btn) {
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        Start-Sleep -Milliseconds 400
        $btn = Find-UIA -Aid $Aid
    }
    if (-not $btn) { Write-Host "  $Aid not in UIA. Using the point measured from the picture." -ForegroundColor DarkGray }
    $pic = Get-PictureRect
    if ($null -eq $pic) {
        Refuse-Shots $Shots "the page shows no picture"
        return
    }
    $scale = Get-WindowScale
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    # The picture under its row of buttons.
    $band = [int](48 * $scale)
    $mX = [int]$pic.X; $mY = [int]$pic.Y + $band
    $mW = [int]$pic.Width; $mH = [int]$pic.Height - $band
    if ($mW -le 0 -or $mH -le 0) {
        Refuse-Shots $Shots "the picture is too small to compare"
        return
    }
    $press = {
        param([string]$Step)
        if ($btn) { return ((Click-El $btn -Label "$Label $Step" -Delay 900) -eq $true) }
        $pt = & $FallbackPoint $pic $scale
        [Win32]::ForceFG($script:hwnd); Start-Sleep -Milliseconds 100
        Click-At ($pt[0]) ($pt[1]); Start-Sleep -Milliseconds 900
        return $true
    }
    $frame = {
        Park-Pointer; Start-Sleep -Milliseconds 150
        return (Get-ScreenStripHash $mX $mY $mW $mH)
    }
    # The toggle's box: its UIA rectangle, or 36 px around the fallback point.
    $box = $null
    $br = Get-Rect $btn
    if ($br) { $box = @([int]$br.X, [int]$br.Y, [int]$br.Width, [int]$br.Height) }
    if (-not $box) {
        $pt = & $FallbackPoint $pic $scale
        $box = @(($pt[0] - 18), ($pt[1] - 18), 36, 36)
    }
    $cold = { return (Get-ColdPixelCount $box[0] $box[1] $box[2] $box[3]) }
    [Win32]::ForceFG($script:hwnd); Start-Sleep -Milliseconds 100
    $before = & $frame
    $coldBefore = & $cold
    if ($coldBefore -ge 12) {
        # On, as the page opens: nothing to press.
        Write-Host "  $Label is on ($coldBefore ColdBrush pixels), as the page opens"
        foreach ($shot in $Shots) { Cap $shot }
        return
    }
    if ($coldBefore -gt 2) {
        # Neither the chrome of on nor of off.
        $script:AnnotationUnknown = $true
        Refuse-Shots $Shots "$Label reads neither on nor off ($coldBefore ColdBrush pixels)"
        return
    }
    # Off, so an earlier step pressed it. It is pressed on and stays on.
    if (-not (& $press "on")) {
        # The click never reached the button, so the switch did not move.
        Refuse-Shots $Shots "$Label click failed"
        return
    }
    $afterOn = & $frame
    $coldOn = & $cold
    if ($afterOn -eq $before -or $coldOn -lt 12) {
        # The model did not change, or the toggle does not show on, so which
        # way the switch moved is unknown.
        $script:AnnotationUnknown = $true
        Refuse-Shots $Shots "$Label overlay did not appear (frame changed: $($afterOn -ne $before), ColdBrush pixels: $coldOn)"
        # Keep the frame for diagnosis, outside the docs folder.
        $dbg = New-Object System.Drawing.Bitmap(($wr.Right - $wr.Left), ($wr.Bottom - $wr.Top))
        $dg = [System.Drawing.Graphics]::FromImage($dbg)
        $dg.CopyFromScreen($wr.Left, $wr.Top, 0, 0, $dbg.Size); $dg.Dispose()
        $dbg.Save((Join-Path $logDir "annotation-miss.png"), [System.Drawing.Imaging.ImageFormat]::Png); $dbg.Dispose()
        return
    }
    foreach ($shot in $Shots) { Cap $shot }
}

# Turns the 3D view's tags and leader lines on or off by its toggle, and
# says whether the toggle then reads as asked. The toggle's own chrome is the
# witness, as in Capture-AnnotationOverlay: its glyph and ring are ColdBrush
# while the tags show. It is found by its id, or at the point measured from
# the picture where a search misses it. Nothing is pressed when it already
# reads as asked.
function Set-AnnotationOverlay {
    param([bool]$On)
    $pic = Get-PictureRect
    if ($null -eq $pic) { return $false }
    $scale = Get-WindowScale
    $btn = Find-UIA -Aid "AnnotationToggle"
    $br = Get-Rect $btn
    $pt = @([int]($pic.Right - 113 * $scale), [int]($pic.Top + 22 * $scale))
    $box = if ($br) { @([int]$br.X, [int]$br.Y, [int]$br.Width, [int]$br.Height) } else { @(($pt[0] - 18), ($pt[1] - 18), 36, 36) }
    $reads = {
        Park-Pointer; Start-Sleep -Milliseconds 150
        $cold = Get-ColdPixelCount $box[0] $box[1] $box[2] $box[3]
        if ($cold -ge 12) { return "on" }
        if ($cold -le 2) { return "off" }
        return "neither"
    }
    $asked = if ($On) { "on" } else { "off" }
    [Win32]::ForceFG($script:hwnd); Start-Sleep -Milliseconds 100
    if ((& $reads) -eq $asked) { return $true }
    if ($br) { Click-El $btn -Label "Annotation toggle (3D) $asked" -Delay 900 | Out-Null }
    else { Click-At ($pt[0]) ($pt[1]); Start-Sleep -Milliseconds 900 }
    for ($w = 0; $w -lt 12; $w++) {
        if ((& $reads) -eq $asked) { return $true }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 250
    }
    return $false
}

function Capture-2DAnnotationOverlay {
    Capture-AnnotationOverlay -Aid "AnnotationToggle2D" -Label "Annotation toggle (2D)" `
        -Shots @("2d-annotation-overlay") -FallbackPoint { param($p, $s) @([int]($p.Right - 22 * $s), [int]($p.Top + 25 * $s)) }
}

# The pad page's 2D/3D view is a saved setting, AppSettings/Use2DControllerView,
# which PadPage.ViewModeToggle_Click flips and the app writes 2 s after the last
# change. STEP 0 sets it for every run (2D for a run of nothing but 2D shots, 3D
# otherwise), so a fresh app process opens in a known view, and Set-ViewMode
# reads the file for the view the app is in and waits for the file to show the
# view it asked for. Two capture passes shipped the 3D view under all three 2D
# names, and a changed pixel strip only proves that something changed.
function Get-SavedViewMode {
    # A read can land mid-write, so try a few times before giving up.
    for ($i = 0; $i -lt 5; $i++) {
        try {
            $vx = Read-SettingsXml $PadForgeXml
            $node = $vx.PadForgeSettings.SelectSingleNode("AppSettings/Use2DControllerView")
            if ($null -ne $node -and "$($node.InnerText)".Trim() -eq 'true') { return '2D' }
            return '3D'
        } catch { Start-Sleep -Seconds 1 }
    }
    return $null
}

# A fresh app process knows both states again: the annotation overlay is
# session-only and starts on for every pad, and the view is the saved
# Use2DControllerView that Set-ViewMode reads. Called wherever the harness
# restarts the app.
function Reset-KnownState {
    if (-not ($script:ViewUnknown -or $script:AnnotationUnknown)) { return }
    if ($null -eq (Get-SavedViewMode)) { return }
    $script:ViewUnknown = $false
    $script:AnnotationUnknown = $false
    Write-Host "  fresh PadForge process: the view and the annotation overlay are known again" -ForegroundColor DarkGray
}

# The 2D/3D toggle carries AutomationId "ViewModeToggle" (PadPage.xaml). It
# sits beside the picture's views under PictureHost, a Grid with no peer, so
# it is in the tree (looked at 2026-11-13: a button 46 by 54 at 150 %, 12 px
# in from the picture's top left). Where a search still misses it, its point
# is measured from the picture's own rectangle: 23 right and 26 down of the
# top left corner in layout pixels, the button's middle.
function Click-ViewModeToggle {
    $vmBtn = Find-UIA -Aid "ViewModeToggle"
    if (-not $vmBtn) {
        # Re-attach to the window. A stale cached element tree can hide
        # freshly realized peers.
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        $vmBtn = Find-UIA -Aid "ViewModeToggle"
    }
    if ($vmBtn) { return ((Click-El $vmBtn -Label "ViewModeToggle" -Delay 700) -eq $true) }
    $p = Get-PictureRect
    if ($null -eq $p) {
        Write-Host "  !! no ViewModeToggle, and no picture to measure its point from" -ForegroundColor Red
        return $false
    }
    $s = Get-WindowScale
    Write-Host "  ViewModeToggle not found by UI Automation. Using the point measured from the picture." -ForegroundColor DarkGray
    [Win32]::ForceFG($script:hwnd); Start-Sleep -Milliseconds 100
    Click-At ([int]($p.Left + 23 * $s)) ([int]($p.Top + 26 * $s))
    Start-Sleep -Milliseconds 900
    return $true
}

function Set-ViewMode {
    param([ValidateSet('2D', '3D')][string]$Want)
    if ($script:ViewUnknown) {
        Write-Host "  !! the view is unknown since an earlier toggle. Nothing that depends on it is captured." -ForegroundColor Red
        return $false
    }
    $have = Get-SavedViewMode
    if ($null -eq $have) {
        $script:ViewUnknown = $true
        Write-Host "  !! could not read the saved view from $PadForgeXml" -ForegroundColor Red
        return $false
    }
    if ($have -eq $Want) { return $true }
    if (Click-ViewModeToggle) {
        $viewClock = [System.Diagnostics.Stopwatch]::StartNew()
        while ($viewClock.Elapsed.TotalSeconds -lt 12) {
            Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
            if ((Get-SavedViewMode) -eq $Want) { Start-Sleep -Milliseconds 600; return $true }
        }
    }
    $script:ViewUnknown = $true
    Write-Host "  !! the view did not change to $Want" -ForegroundColor Red
    return $false
}

# Waits until the settings file holds every assignment the capture needs, as
# the app saved it after the last click. The app saves 2 s after its last change
# (SettingsService.PersistQuietMs, checked every 250 ms), and a kill before that
# loses the change. An assignment already in a reused file proves nothing about
# the changes still waiting, so the file must also stay unwritten for 3 s,
# starting 3 s after the last click: by then any change the clicks made has
# been written. Each pair is a device name part and a controller type, and
# names the first slot of that type, the way Ensure-DeviceAssigned resolves it:
# the Devices page numbers slots in type-group order, and saved pad indexes
# follow creation order, so the two need not agree. Polls by whole seconds,
# which the Start-Sleep proxy leaves unscaled.
function Wait-SavedAssignments {
    param([object[]]$Pairs, [datetime]$LastClick, [int]$TimeoutSec = 20)
    $missing = @("nothing read yet")
    # A monotonic clock, so a wall-clock change cannot stretch the budget.
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    $clickAge = ((Get-Date) - $LastClick).TotalSeconds
    # A round sleeps 1 s, then waits 3 s for the file to stay unwritten.
    while ($clock.Elapsed.TotalSeconds + 4 -le $TimeoutSec) {
        Start-Sleep -Seconds 1
        if ($clickAge + $clock.Elapsed.TotalSeconds -lt 3) { continue }
        $missing = @()
        try {
            $w1 = (Get-Item $PadForgeXml -ErrorAction Stop).LastWriteTimeUtc
            $wx = Read-SettingsXml $PadForgeXml
            $root = $wx.PadForgeSettings
            $names = @{}
            foreach ($d in $root.SelectSingleNode("Devices").ChildNodes) {
                $n = $d.SelectSingleNode("InstanceName"); $g = $d.SelectSingleNode("InstanceGuid")
                if ($n -and $g) { $names[$g.InnerText] = $n.InnerText }
            }
            $assigned = @()
            foreach ($st in $root.SelectSingleNode("UserSettings").ChildNodes) {
                $g = $st.SelectSingleNode("InstanceGuid"); $mt = $st.SelectSingleNode("MapTo")
                if ($g -and $mt -and $names.ContainsKey($g.InnerText)) {
                    $assigned += , @($names[$g.InnerText], "$($mt.InnerText)".Trim())
                }
            }
            # Under AppSettings in the current format, at the root in older
            # ones. Reading only the root threw on a null under StrictMode,
            # and the 5.0.0 run reported an unreadable file for 20 s.
            $typesNode = $root.SelectSingleNode("AppSettings/SlotControllerTypes")
            if (-not $typesNode) { $typesNode = $root.SelectSingleNode("SlotControllerTypes") }
            $types = if ($typesNode) { @($typesNode.ChildNodes | ForEach-Object { "$($_.InnerText)".Trim() }) } else { @() }
            foreach ($p in $Pairs) {
                $pad = [array]::IndexOf($types, "$($p[1])")
                $hit = $pad -ge 0 -and @($assigned | Where-Object { $_[0] -like "*$($p[0])*" -and $_[1] -eq "$pad" }).Count -gt 0
                if (-not $hit) { $missing += "$($p[0]) on the slot of type $($p[1])" }
            }
            if ($missing.Count -gt 0) { continue }
            # Reading the file took time too: the stability wait has to fit.
            if ($clock.Elapsed.TotalSeconds + 3 -gt $TimeoutSec) { break }
            Start-Sleep -Seconds 3
            $stable = (Get-Item $PadForgeXml -ErrorAction Stop).LastWriteTimeUtc -eq $w1
            if ($stable -and $clock.Elapsed.TotalSeconds -le $TimeoutSec) { return $true }
            $missing = @("the file was still being written")
        } catch { $missing = @("the settings file could not be read") }
    }
    Write-Host "  !! the staging was not saved within $TimeoutSec s: $($missing -join '; ')" -ForegroundColor Red
    return $false
}

# Capture the list of a mapping row's added source for the currently mapped
# device, with the gated source (Balance, IR Brightness, Mouse Motion, the
# Gamepad family) scrolled into view. The X row is picked through the list
# and shown under the picture with its options open (Open-PickedRow). The
# swap-on device's sub-source is an added source of the row, and its picker
# is a ComboBox named "Source" on that source's line. Every line's picker
# carries the same name, so the one wanted is found on the device's own line
# under AddedSources. A click opens it, and the gated family's first and
# last sources, by name, are brought into view through their own pattern.
# Assumes the device is on the slot beside the row's primary source.
function Capture-SourcePicker {
    param([string]$DeviceNamePart, [string]$First, [string]$Last, [string]$ShotName)
    Select-MappedDevice $DeviceNamePart | Out-Null
    Start-Sleep -Milliseconds 800
    if (-not (Open-PickedRow -Output "X" -Label $ShotName)) {
        Refuse-Shots @($ShotName) "the X row's options did not open under the picture"
        return
    }
    $pp = Find-UIA -Aid "PadPageView"
    $blocks = if ($pp) { Find-UIA -Parent $pp -Aid "PickedBlocks" } else { $null }
    $srcCond = New-Object System.Windows.Automation.AndCondition(@(
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::NameProperty, "Source")),
        (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ComboBox))))
    $picker = $null
    # The bar shows the row's lines (PickedLines): the first source's, then
    # the added sources' under AddedSources (MappingRowPanel). The picker is
    # the one on the swapped-on device's line, the Source picker nearest the
    # line's device name. The first Source picker outside PickedBlocks was
    # the DualSense's own once the bar drew every line, and wii-balance-sources
    # of the 6.1.0 run opened it.
    try {
        foreach ($added in $pp.FindAll($TD, (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "AddedSources")))) {
            if ($null -eq (Get-Rect $added)) { continue }
            $lineCombos = @($added.FindAll($TD, $srcCond))
            if ($lineCombos.Count -eq 0) { continue }
            $nameEl = $null
            foreach ($t in $added.FindAll($TD, (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::Text)))) {
                if ("$($t.Current.Name)" -like "*$DeviceNamePart*") { $nameEl = $t; break }
            }
            $nr = if ($nameEl) { Get-Rect $nameEl } else { $null }
            if ($null -eq $nr) { $picker = $lineCombos[0]; break }
            $best = [double]::MaxValue
            foreach ($c in $lineCombos) {
                $cr = Get-Rect $c
                if ($null -eq $cr) { continue }
                $gap = [math]::Abs(($cr.Y + $cr.Height / 2) - ($nr.Y + $nr.Height / 2))
                if ($gap -lt $best) { $best = $gap; $picker = $c }
            }
            if ($picker) { break }
        }
    } catch { }
    try {
        $own = @()
        if ($blocks) { $own = @($blocks.FindAll($TD, $srcCond)) }
        foreach ($c in $pp.FindAll($TD, $srcCond)) {
            if ($picker) { break }
            $inBar = $false
            foreach ($o in $own) { if ([System.Windows.Automation.Automation]::Compare($c, $o)) { $inBar = $true; break } }
            if (-not $inBar) { $picker = $c; break }
        }
    } catch { }
    if (-not $picker) {
        Refuse-Shots @($ShotName) "the X row's options show no added source for $DeviceNamePart"
        return
    }
    $null = Scroll-PadGroupToTop -ColumnAid "ButtonsScroll" -Element $picker -At 0.3 -Label $ShotName
    [Win32]::ForceFG($script:hwnd)
    Click-El $picker -Label "added source picker ($DeviceNamePart)" -Delay 900 | Out-Null
    # The first picker after staging can take the click as focus alone: the
    # second targeted run of the 5.0.0 prep left wii-balance-sources with the
    # combo closed while the next three opened. A combo's list is a top-level
    # window of the app's own process, so look for it, and click once more
    # only when it is not up, since a click on an open combo closes it.
    if ([IntPtr](Find-DialogHwndByEnum -MinW 150 -MinH 60 -Retries 2 -DelayMs 300) -eq [IntPtr]::Zero) {
        Write-Host "  picker: the list did not open, clicking again" -ForegroundColor DarkGray
        Click-El $picker -Label "added source picker ($DeviceNamePart)" -Delay 900 | Out-Null
    }
    # The gated family is brought into view through its sources' own scroll
    # item pattern, with no key. A type-ahead moved the keyboard focus to the
    # family's first source while the keyboard was the last input, and that
    # source drew its focus ring (wii-balance-sources of the 6.1.0 retake).
    # The list opened with a click, so the mouse is the last input and the
    # item the open list focuses draws none. The family's last source comes
    # into view first and then its first: an item scrolls only as far as it
    # must (ComboBox.OnBringItemIntoView), so the family stands whole
    # whichever way the list had to move. A combo scrolls an item into view
    # only while it is open, and picks nothing
    # (ComboBoxAutomationPeer.ScrollItemIntoView), so a list that closed
    # leaves the row's source as it was. The frame is refused when a source
    # of the family is not in the list.
    $missing = @()
    try {
        $icp = $picker.GetCurrentPattern([System.Windows.Automation.ItemContainerPattern]::Pattern)
        foreach ($itemName in @($Last, $First)) {
            if (-not $itemName) { continue }
            $row = $icp.FindItemByProperty($null, [System.Windows.Automation.AutomationElement]::NameProperty, $itemName)
            if (-not $row) { $missing += $itemName; continue }
            try { $row.GetCurrentPattern([System.Windows.Automation.VirtualizedItemPattern]::Pattern).Realize() } catch { }
            $row.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView()
            Start-Sleep -Milliseconds 400
        }
    } catch { $missing += "($($_.Exception.Message))" }
    if ($missing.Count -gt 0) {
        Refuse-Shots @($ShotName) "the list did not bring $($missing -join ', ') into view"
        try { $picker.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() } catch { }
        return
    }
    Write-Host "  picker: X row's options + '$DeviceNamePart' added source open, '$First' to '$Last' in view" -ForegroundColor Green
    # -AllowModal: the open dropdown IS the subject of this shot. A WPF combo
    # popup is a separate top-level window of the app's own process, dialog
    # sized, so Find-DialogHwndByEnum counts it and the leak warning fired on
    # three good pictures in the 4.4.0 run (joycon-ir-source,
    # joycon2-mouse-sources, gamepad-source-picker were all correct). A
    # warning that cries wolf on the shots that need it costs the leak counter
    # its meaning, which is the one thing it exists for.
    Cap $ShotName -AllowModal
    # Closed through its pattern, which sends no key and picks nothing.
    try { $picker.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() } catch { }
    Start-Sleep -Milliseconds 400
}

# The four picker shots. Each device is swapped onto the Xbox slot (SlotNumber
# 1) beside the DualSense, photographed with its sub-source list open, and
# swapped off again. The tail runs all four on the full run's staging. The
# focused pass runs the ones named after writing the DualSense onto slot 1
# itself, since -Only skips that staging and returns before the tail.
$script:SourcePickerTargets = @(
    @{ Dev = "Balance Board";    First = "Balance Total Weight"; Last = "Balance Lean Y";        Shot = "wii-balance-sources" },
    @{ Dev = "Joy-Con (R)";      First = "IR Brightness";        Last = "Ring-Con Pull";         Shot = "joycon-ir-source" },
    @{ Dev = "Switch 2 Joy-Con"; First = "Mouse Motion X";       Last = "Mouse Motion Y";        Shot = "joycon2-mouse-sources" },
    # Abstract Gamepad descriptor branch (#9): any CapType-Gamepad device's
    # source combo carries the "Gamepad ..." family (Mapping_Gamepad_Format),
    # brought into view in the open popup. The DS3 dummy is the swap-on
    # device here.
    @{ Dev = "DualShock 3";      First = "Gamepad A";            Last = "Gamepad Left Shoulder"; Shot = "gamepad-source-picker" }
)
function Capture-SourcePickerSet {
    param([object[]]$Targets)
    foreach ($wp in $Targets) {
        Nav "Devices"; Start-Sleep -Milliseconds 600
        # Skip the whole picker on a failed assign. The 2026-07-30 run hung
        # inside the follow-up Unassign of a device the assign never found
        # (UIA FindAll blocked with no bound), and the rest of the tail
        # (DS3, devices details, workshop, web) never ran.
        $wpOk = Assign-DeviceToSlot -DeviceNamePart $wp.Dev -SlotNumberLabel "1"
        if (-not (Assert-Staged $wpOk "assigning $($wp.Dev) to slot 1")) { continue }
        Start-Sleep -Milliseconds 800
        if (Open-SlotPage -Type 0 -Label "Xbox slot (picker $($wp.Dev))") {
            Capture-SourcePicker -DeviceNamePart $wp.Dev -First $wp.First -Last $wp.Last -ShotName $wp.Shot
        } else {
            Refuse-Shots @($wp.Shot) "the Xbox slot's page did not open"
        }
        Nav "Devices"; Start-Sleep -Milliseconds 600
        Assert-Staged (Assign-DeviceToSlot -DeviceNamePart $wp.Dev -SlotNumberLabel "1" -Unassign) "unassigning $($wp.Dev) from slot 1" | Out-Null
    }
    # The X row stays picked on the Xbox slot until it is let go of here.
    Drop-RowPick | Out-Null
}

# Sends Escape to a window only while it holds the foreground. SendKeys
# types into whatever window is in front, and Win32.ForceFG before it says
# nothing about whether the window came forward, so an Escape sent after a
# lost ForceFG would reach another program. False, with a line in the log,
# when the window is not in front and nothing was sent.
function Send-EscapeTo {
    param($Hwnd, [string]$Label)
    if ([Win32]::GetForegroundWindow() -ne [IntPtr]$Hwnd) {
        Write-Host "  .. $Label is not in front, so no Escape was sent" -ForegroundColor DarkGray
        return $false
    }
    [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
    return $true
}

function ScrollContent {
    param([int]$Clicks = -15)
    if (-not (Test-WheelSafe)) { return }
    $sr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$sr) | Out-Null
    $cx = [int](($sr.Left + $sr.Right) / 2 + 100)
    $cy = [int](($sr.Top + $sr.Bottom) / 2)
    [Win32]::ForceFG($script:hwnd)
    # HOVER, never click. WPF routes the wheel to whatever the pointer is
    # over, so the click bought nothing and cost correctness: the point is
    # the window's center, and once the VR slot made the Dashboard's card
    # grid one row taller that center landed on the ADD CONTROLLER card.
    # The click opened the type-picker popup, the popup ate the wheel
    # events, the page never scrolled, and remote-link.png / dsu-port-box
    # .png shipped as the un-scrolled Dashboard with a popup floating over
    # it (2026-08-19). ESC first so a popup from an earlier step cannot
    # swallow this scroll either.
    Send-EscapeTo -Hwnd $script:hwnd -Label "PadForge" | Out-Null
    Start-Sleep -Milliseconds 200
    [Win32]::MoveTo($cx, $cy)
    Start-Sleep -Milliseconds 300
    $step = if ($Clicks -lt 0) { -3 } else { 3 }
    $count = [math]::Abs([math]::Ceiling($Clicks / $step))
    for ($i = 0; $i -lt $count; $i++) {
        [Win32]::ScrollAt($cx, $cy, $step)
        Start-Sleep -Milliseconds 50
    }
    Park-Pointer
    Start-Sleep -Milliseconds 600
}

# Dismiss ANY modal dialog PadForge left open (Clone Device confirm, Pair, NFC
# register, gesture recorder). These are SEPARATE top-level windows, not children
# of the main PadForge window, so the old per-block closes that scanned
# $script:uiaWin never found their Cancel/Close buttons -- the modal stayed up and
# the NEXT Find-UIA (a Descendants walk of the window) HUNG the whole run with the
# modal blocking it (run 1 froze on the KBM slot's first lookup exactly
# this way). Find each modal top-level window by process, click a Cancel/Close/No/
# OK/Done button in its OWN small subtree, else WindowPattern.Close(). Never clicks
# a primary/destructive button (Clone / Pair / Yes are excluded from the set).
function Close-AnyModal {
    $closed = $false
    $winCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Window)
    $btnCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    for ($pass = 0; $pass -lt 5; $pass++) {
        $modals = @()
        foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll($TC, $winCond)) {
            try {
                if ($w.Current.ProcessId -ne $script:proc.Id) { continue }
                if ([IntPtr]$w.Current.NativeWindowHandle -eq [IntPtr]$script:hwnd) { continue }  # skip main window
                $modals += $w
            } catch {}
        }
        if ((Get-Count $modals) -eq 0) { break }
        foreach ($m in $modals) {
            Write-Host "  Close-AnyModal: dismissing '$($m.Current.Name)'" -ForegroundColor DarkGray
            $done = $false
            # DECLINE BEFORE ACCEPT. On a two-button confirm, OK is the
            # AFFIRMATIVE: the Clone Device 1:1 dialog offers OK and Cancel,
            # and a scan that took whichever matched first CONFIRMED the
            # clone, rewriting the Extended slot as a passthrough descriptor
            # behind three later shots. Try the declining verbs first and
            # only fall back to OK when a dialog has nothing else, which is
            # the acknowledge-only shape where OK declines nothing.
            try {
                foreach ($pattern in @('^(Cancel|No)$', '^(Close|Dismiss)$', '^(OK|Done)$')) {
                    foreach ($b in $m.FindAll($TD, $btnCond)) {
                        if ($b.Current.Name -match $pattern) {
                            try { $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
                            catch { Click-El $b -Label "modal '$($b.Current.Name)'" -Delay 400 | Out-Null }
                            $done = $true; break
                        }
                    }
                    if ($done) { break }
                }
            } catch {}
            if (-not $done) { try { $m.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern).Close(); $done = $true } catch {} }
            if ($done) { $closed = $true }
        }
        Start-Sleep -Milliseconds 700
    }
    return $closed
}

# ── Robust close for wpf-ui FluentWindow modals ──
# The Pair (PairDeviceDialog), NFC-register (RegisterNfcTagDialog) and touchpad
# gesture-recorder (TouchpadGestureRecorderDialog) dialogs are wpf-ui FluentWindows
# shown via ShowDialog (ExtendsContentIntoTitleBar + Mica). Those modals are NOT
# surfaced by RootElement's top-level Window enumeration, so Close-AnyModal (and any
# Name-matched window search) never finds them. On 2026-07-12 the Pair dialog stayed
# stuck, corrupted devices-nfc / nfc-live-preview, skipped nfc-register, and broke
# ds3-pair. A modal ShowDialog grabs foreground, so GetForegroundWindow returns its
# hwnd at open time. Grab it there, drive it by rect-relative coordinate, close with
# WM_CLOSE. If the "dialog" is actually hosted in the main window (foreground stays on
# the main hwnd), this returns Zero and callers fall back to Close-AnyModal.
function Get-ForegroundDialogHwnd {
    param([int]$Retries = 10, [int]$DelayMs = 250)
    for ($i = 0; $i -lt $Retries; $i++) {
        $fg = [Win32]::GetForegroundWindow()
        if ($fg -ne [IntPtr]::Zero -and [IntPtr]$fg -ne [IntPtr]$script:hwnd) {
            $dpid = [uint32]0
            [Win32]::GetWindowThreadProcessId($fg, [ref]$dpid) | Out-Null
            if ($dpid -eq [uint32]$script:proc.Id) { return $fg }
        }
        Start-Sleep -Milliseconds $DelayMs
    }
    return [IntPtr]::Zero
}
function Close-DialogHwnd {
    param($Hwnd)
    if (-not $Hwnd -or [IntPtr]$Hwnd -eq [IntPtr]::Zero) { return }
    [Win32]::PostMessage([IntPtr]$Hwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null  # WM_CLOSE
    Start-Sleep -Milliseconds 800
    # VERIFY, then escalate. A modal that survives WM_CLOSE keeps the main
    # window disabled, and every later Cap then photographs that frozen
    # dialog instead of the page it names. On 2026-08-19 the Voice Macros
    # dialog did exactly that and shipped as midi-input, dsu-port-box,
    # remote-link, devices-nfc, nfc-live-preview and
    # settings-community-configs. Posting the message is not closing it.
    for ($esc = 0; $esc -lt 3; $esc++) {
        if (-not [Win32]::IsWindowVisible([IntPtr]$Hwnd)) { return }
        Write-Host "  Close-DialogHwnd: still up after WM_CLOSE, escalating" -ForegroundColor Yellow
        [Win32]::ForceFG([IntPtr]$Hwnd); Start-Sleep -Milliseconds 300
        Send-EscapeTo -Hwnd $Hwnd -Label "the dialog" | Out-Null
        Start-Sleep -Milliseconds 600
        if (-not [Win32]::IsWindowVisible([IntPtr]$Hwnd)) { return }
        # A button of its own, by UIA on the dialog's hwnd (these modals are
        # reachable that way even though the ROOT scan never lists them).
        # Declining verbs first, then Close, and OK or Done only on a dialog
        # with neither, as Close-AnyModal tries them: on a confirm, OK
        # accepts.
        try {
            $dlgEl = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$Hwnd)
            $btnC = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Button)
            $pressed = $false
            foreach ($pattern in @('^(Cancel|No)$', '^(Close|Dismiss)$', '^(OK|Done)$')) {
                foreach ($b in $dlgEl.FindAll($TD, $btnC)) {
                    if ($b.Current.Name -match $pattern) {
                        Click-El $b -Label "dialog '$($b.Current.Name)'" -Delay 600 | Out-Null
                        $pressed = $true
                        break
                    }
                }
                if ($pressed) { break }
            }
        } catch {}
        [Win32]::PostMessage([IntPtr]$Hwnd, 0x0010, [IntPtr]::Zero, [IntPtr]::Zero) | Out-Null
        Start-Sleep -Milliseconds 700
    }
    if ([Win32]::IsWindowVisible([IntPtr]$Hwnd)) {
        Write-Host "  !! DIALOG WOULD NOT CLOSE -- later shots will be corrupt" -ForegroundColor Red
        $script:modalLeaks++
    }
}

# Find a modal FluentWindow by Win32 EnumWindows: a visible PadForge-PID
# top-level window that is not the main HWND and is dialog-sized. The pair /
# NFC / workshop modals never surface in RootElement's child Window scan, so
# this is the authoritative discovery (proven in tools/diag-sweep.ps1).
# Complements Get-ForegroundDialogHwnd, which needs the modal to hold
# foreground at call time.
function Find-DialogHwndByEnum {
    param([int]$MinW = 400, [int]$MinH = 300, [int]$Retries = 10, [int]$DelayMs = 800)
    for ($i = 0; $i -lt $Retries; $i++) {
        foreach ($h in [Win32]::WindowsForPid([uint32]$script:proc.Id)) {
            if ([IntPtr]$h -eq [IntPtr]$script:hwnd) { continue }
            if (-not [Win32]::IsWindowVisible($h)) { continue }
            $r = New-Object Win32+RECT
            [Win32]::GetWindowRect($h, [ref]$r) | Out-Null
            if (($r.Right - $r.Left) -ge $MinW -and ($r.Bottom - $r.Top) -ge $MinH) { return $h }
        }
        Start-Sleep -Milliseconds $DelayMs
    }
    return [IntPtr]::Zero
}

# ==============================================================================
# PRE-FLIGHT: a backup left beside the settings file
# ==============================================================================
# Settled before the toast values, PadForge or any file is touched, so a run
# that stops here has changed nothing. The run asks only when it has to: a
# backup is there, it differs from the settings file, and no marker young
# enough names it. -KeepSettingsFrom is the answer to that stop and
# to nothing else, so it is refused when the run has nothing to ask. A run
# whose settings file is missing does not know yet which file it will use
# (STEP 0 may fall back to Settings.xml), so that answer is left for STEP 0.
# The transcript and the lock are closed by hand here, because the lines that
# close them sit below the try.
$xmlBak = "$PadForgeXml.bak"
$preflightDoubt = Get-BackupDoubt $PadForgeXml $xmlBak 'Ask'
$preflightStop = @()
if ($KeepSettingsFrom -eq 'Ask' -and $preflightDoubt) {
    $preflightStop = @(Get-BackupStopLines $PadForgeXml $xmlBak $preflightDoubt)
} elseif ($KeepSettingsFrom -ne 'Ask' -and -not $preflightDoubt -and (Test-Path -LiteralPath $PadForgeXml)) {
    $preflightStop = @("!! -KeepSettingsFrom $KeepSettingsFrom answers a run that stopped over a settings backup, and this run has nothing to ask. Leave it out.")
}
if ($preflightStop.Count -gt 0) {
    foreach ($line in $preflightStop) { Write-Host $line -ForegroundColor Red }
    Stop-Transcript | Out-Null
    Remove-Item $lockPath -Force -EA SilentlyContinue
    exit 1
}
# True while $xmlBak holds the settings STEP 4 has to put back: from here when
# a backup was found and goes back, and from the moment the run takes its own.
# A backup the owner ruled out (-KeepSettingsFrom File) is never put back.
$script:BackupHoldsSettings = (Test-Path -LiteralPath $xmlBak) -and ($KeepSettingsFrom -ne 'File')
# True once this run has taken the backup itself. From then on the settings
# file holds nothing but what the backup holds and what the run wrote.
$script:BackupTaken = $false

# ==============================================================================
# STEP -1: Suppress Windows toast notifications for the run (a toast once
# landed on top of mid-run shots and the whole set had to be redone). Values
# restored in STEP 4. Same user hive as this elevated session.
# ==============================================================================
$toastKeys = @(
    @{ Path = "HKCU:\Software\Microsoft\Windows\CurrentVersion\PushNotifications"; Name = "ToastEnabled" },
    @{ Path = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Notifications\Settings"; Name = "NOC_GLOBAL_SETTING_TOASTS_ENABLED" }
)
# The prior values live on disk, not just in this shell. A run that is
# killed before STEP 4 leaves both keys at 0, and the NEXT run then reads 0
# as "the value to put back" and restores the suppression permanently. That
# happened during the 4.4.0 capture: a killed run left
# NOC_GLOBAL_SETTING_TOASTS_ENABLED at 0 while ToastEnabled had already been
# restored to 1, and the two keys disagreeing is the signature. Same shape as
# the settings backup guard above: a leftover file means an earlier run died,
# so put its values back BEFORE reading the current ones. The marker is
# deleted only after every key is back, so a restore that throws leaves the
# file on disk and the next run retries instead of recording the suppressed
# zeros as the values to put back.
$toastPriorPath = Join-Path $logDir "toast-prior.json"
if (Test-Path $toastPriorPath) {
    Write-Host "  A previous run died before restoring toasts; putting its values back first" -ForegroundColor Yellow
    try {
        $stale = Get-Content $toastPriorPath -Raw | ConvertFrom-Json
        foreach ($tk in $toastKeys) {
            $k = "$($tk.Path)|$($tk.Name)"
            # Set-StrictMode -Version Latest turns a missing property into a
            # terminating error, and a zero-length file leaves $stale itself
            # $null. Probe the property bag first so one absent key is read as
            # "the value was absent before" instead of aborting the loop and
            # stranding the other key at 0.
            $has = ($null -ne $stale) -and ($stale.PSObject.Properties.Name -contains $k)
            $v = if ($has) { $stale.$k } else { $null }
            if ($null -eq $v) { Remove-ItemProperty -Path $tk.Path -Name $tk.Name -EA SilentlyContinue }
            else { Set-ItemProperty -Path $tk.Path -Name $tk.Name -Value ([int]$v) -Type DWord }
        }
        Remove-Item $toastPriorPath -Force -EA SilentlyContinue
    } catch { Write-Host "  !! could not read $toastPriorPath : $_" -ForegroundColor Yellow }
}
$toastPrior = @{}
foreach ($tk in $toastKeys) {
    try {
        if (-not (Test-Path $tk.Path)) { New-Item -Path $tk.Path -Force | Out-Null }
        $cur = (Get-ItemProperty -Path $tk.Path -Name $tk.Name -EA SilentlyContinue).($tk.Name)
        $toastPrior["$($tk.Path)|$($tk.Name)"] = $cur   # $null = value absent before
        Set-ItemProperty -Path $tk.Path -Name $tk.Name -Value 0 -Type DWord
    } catch { Write-Host "  !! toast suppress failed for $($tk.Name): $_" -ForegroundColor Yellow }
}
try { $toastPrior | ConvertTo-Json | Set-Content -Path $toastPriorPath -Encoding utf8 }
catch { Write-Host "  !! could not write $toastPriorPath : $_" -ForegroundColor Yellow }
Write-Host "  Toast notifications suppressed for the run"

# Everything from here to STEP 4 runs inside a try/finally: the Direct
# path's settings swap, STEP 0's backup, delete and rewrite, the starting-view
# edit of a reused file and the whole capture. Twice on 2026-08-09 a
# StrictMode property read threw mid-run, STEP 4 never executed, and the
# owner's real PadForge.xml was left replaced by the capture file complete
# with injected dummy devices. A capture run may fail. It may not walk away
# holding someone's settings hostage, so the restore is in a finally, which
# runs after an error, an exit or CTRL+C. The guard opens only after the
# toast values above are recorded, because the finally puts back exactly
# what was recorded. The backup's path and the two flags the finally reads
# are set in the pre-flight, before this opens, so the finally can test them
# under StrictMode whenever the run stops.
#
# Nothing at the top level of the try returns. A return there ends the script
# with the finally run and the three lines below it skipped, which is how an
# -Only run came to end with exit code 0 whatever it had refused. The focused
# pass sets this flag instead, and the passes behind it run only while it is
# clear.
$script:FocusedPassRan = $false
try {

# ==============================================================================
# STEP 0: Inject test data into PadForge.xml
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 0: Inject test data ===" -ForegroundColor Cyan
# Accept the obvious spellings. Invoked through Start-Process -ArgumentList
# (which is how every elevated run reaches this script) a comma-joined list
# arrives as ONE token, and -File binding does not split it, so every name
# silently failed to match and the run captured nothing while reporting
# success. Split here and the operator can write it either way.
$Only = @($Only | ForEach-Object { $_ -split ',' } |
          ForEach-Object { $_.Trim() } | Where-Object { $_ })
# Decided here, after the split, so "-Only a,b" counts the way "-Only a, b" does.
$script:Start2D = ($Only.Count -gt 0) -and
    (@($Only | Where-Object { $script:TwoDShots -notcontains $_ }).Count -eq 0)
if ($Only.Count -gt 0) {
    Write-Host ("  -Only parsed to {0} name(s): {1}" -f $Only.Count, ($Only -join " | ")) -ForegroundColor Cyan
}

# Tail mode reuses a capture-configured settings file when an earlier run
# left one behind. When it did NOT, tail mode used to abort and tell the
# operator to run the whole harness, which is how refreshing six stale
# images turned into re-photographing all 116. Setting the devices up is
# STEP 0's job and STEP 0 is cheap, so run it and then jump to the tail.
$script:doSetup = $true
if ($SkipToTail) {
    # A file is taken for staged only on a marker's word. The marker says a
    # killed run left the backup, so the settings file beside it is that
    # run's capture file. With no marker the file may be the owner's own, and
    # with the two files alike it is the owner's. Neither is staged, and STEP
    # 0 deals with the backup.
    if ($KeepSettingsFrom -eq 'Ask' -and (Test-Path $xmlBak) -and
        -not (Test-SameSettings $PadForgeXml $xmlBak) -and
        -not (Get-BackupDoubt $PadForgeXml $xmlBak 'Ask')) {
        Write-Host "  Tail mode: reusing the staged xml from an earlier run; killing for a fresh process"
        $script:doSetup = $false
        Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force; Wait-PadForgeGone
        Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force; Wait-PadForgeGone
        $tailDoc = Read-SettingsXml $PadForgeXml
        $script:ExpectedSlots = @($tailDoc.DocumentElement.SelectNodes("AppSettings/SlotCreated/*") |
            Where-Object { "$($_.InnerText)".Trim() -eq "true" }).Count
    } else {
        Write-Host "  Tail mode: nothing staged, so STEP 0 runs first and the per-page passes are skipped" -ForegroundColor Cyan
    }
}

# A targeted run goes straight to its shots. Staging saves the settings file
# it built (the seven slots, the devices and their assignments, the
# auto-mapped rows, the macros and layers) as a snapshot, and an -Only run
# loads that file instead of rebuilding it through the UI. The 5.0.0 retakes
# spent their first minutes deleting and re-creating seven slots and assigning
# devices card by card before taking a single shot. -StageAll still rebuilds,
# and so does a run with no snapshot yet.
$script:SnapshotXml = Join-Path $logDir "capture-configured.xml"
$script:Direct = $false
if ($Only.Count -gt 0 -and -not $StageAll -and -not $SkipToTail -and (Test-Path $script:SnapshotXml)) {
    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force; Wait-PadForgeGone
    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force; Wait-PadForgeGone
    if (Test-Path $xmlBak) {
        # The same guard STEP 0 keeps, for the reasons its comment gives.
        $doubt = Get-BackupDoubt $PadForgeXml $xmlBak $KeepSettingsFrom
        if ($doubt) {
            $script:BackupHoldsSettings = $false
            foreach ($line in (Get-BackupStopLines $PadForgeXml $xmlBak $doubt)) { Write-Host $line -ForegroundColor Red }
            exit 1
        }
        if ($KeepSettingsFrom -eq 'File') {
            $script:BackupHoldsSettings = $false
            $kept = Save-SettingsCopy $xmlBak
            Remove-Item $xmlBak -Force
            Remove-BackupMarker $xmlBak
            Write-Host "  -KeepSettingsFrom File: the settings file stays as it is, and the backup is set aside as $kept" -ForegroundColor Yellow
        } else {
            $script:BackupHoldsSettings = $true
            $kept = Save-SettingsCopy $PadForgeXml
            Write-Host "  !! Restoring the backup an interrupted run left, before the capture file goes in" -ForegroundColor Yellow
            if ($kept) { Write-Host "  !! The file it replaces is kept as $kept" -ForegroundColor Yellow }
            Copy-Item $xmlBak $PadForgeXml -Force
        }
    }
    # A backup is written only where none is, so a copy cut short can never
    # leave half a file over a good backup. One just put back already holds
    # what the settings file holds.
    if (-not (Test-Path $xmlBak)) {
        $script:BackupHoldsSettings = $false
        Copy-Item $PadForgeXml $xmlBak -Force
    }
    Set-BackupMarker $xmlBak
    $script:BackupTaken = $true
    $script:BackupHoldsSettings = $true
    $kept = Save-SettingsCopy $PadForgeXml
    Copy-Item $script:SnapshotXml $PadForgeXml -Force
    $script:doSetup = $false
    $script:Direct = $true
    $snapAge = [math]::Round(((Get-Date) - (Get-Item $script:SnapshotXml).LastWriteTime).TotalHours, 1)
    Write-Host "  Direct: loaded the staged settings snapshot ($snapAge h old), no slot or device setup. The settings file it replaced is kept as $kept" -ForegroundColor Cyan
    $snapDoc = Read-SettingsXml $script:SnapshotXml
    $script:ExpectedSlots = @($snapDoc.DocumentElement.SelectNodes("AppSettings/SlotCreated/*") |
        Where-Object { "$($_.InnerText)".Trim() -eq "true" }).Count
    Write-Host "  the snapshot holds $($script:ExpectedSlots) slots" -ForegroundColor DarkGray
}
# The recipes skip their own staging when the full run's is in place.
$script:Staged = $StageAll -or $script:Direct
if ($script:doSetup) {
if (-not (Test-Path $OutputDir)) { New-Item -ItemType Directory -Path $OutputDir | Out-Null }

# Kill PadForge if running (double-kill pattern — may auto-restart via startup entry)
$existing = Get-Process PadForge -EA SilentlyContinue
if ($existing) {
    Write-Host "  Stopping PadForge (first kill)..."
    $existing | Stop-Process -Force
    Wait-PadForgeGone
    # Second kill in case it auto-restarted
    $respawned = Get-Process PadForge -EA SilentlyContinue
    if ($respawned) {
        Write-Host "  PadForge respawned -- killing again..."
        $respawned | Stop-Process -Force
    }
    Wait-PadForgeGone
}

# If PadForge.xml doesn't exist, launch PadForge briefly to create default settings
if (-not (Test-Path $PadForgeXml)) {
    Write-Host "  PadForge.xml not found -- launching PadForge to create defaults..."
    Start-Process $PadForgeExe
    $defaultsClock = [System.Diagnostics.Stopwatch]::StartNew()
    while (-not (Test-Path $PadForgeXml) -and $defaultsClock.Elapsed.TotalSeconds -lt 15) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100 }
    Wait-FileQuiet -Path $PadForgeXml
    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone
    if (-not (Test-Path $PadForgeXml)) {
        # Check fallback name
        $fallback = Join-Path (Split-Path $PadForgeXml) "Settings.xml"
        if (Test-Path $fallback) {
            Write-Host "  Found Settings.xml instead -- using it"
            $PadForgeXml = $fallback
        } else {
            Write-Host "  !! PadForge.xml still not found after launch" -ForegroundColor Red
            exit 1
        }
    }
    Write-Host "  PadForge created default settings"
}

# Backup and delete XML for a clean start (no leftover slots from previous runs)
$xmlBak = "$PadForgeXml.bak"
if (Test-Path $xmlBak) {
    # A backup left by a run that was interrupted before its restore holds
    # the USER'S REAL SETTINGS, and the xml beside it is capture residue.
    # Backing up over it here is how an original settings file got destroyed
    # on 2026-07-12 (recovered from a volume shadow copy), so it goes back
    # first. That holds only for a backup a killed run left. One left behind
    # after the settings were put back by hand sits beside the owner's
    # current file, and restoring it would take every setting changed since.
    # The marker tells the two apart (Get-BackupDoubt). Without its word the
    # run stops here, having written nothing, and the owner decides. The
    # pre-flight asks the same thing before anything is touched, so this
    # stop is reached only when STEP 0 fell back to Settings.xml or the
    # backup appeared after the pre-flight.
    $doubt = Get-BackupDoubt $PadForgeXml $xmlBak $KeepSettingsFrom
    if ($doubt) {
        $script:BackupHoldsSettings = $false
        foreach ($line in (Get-BackupStopLines $PadForgeXml $xmlBak $doubt)) { Write-Host $line -ForegroundColor Red }
        exit 1
    }
    if ($KeepSettingsFrom -eq 'File') {
        $script:BackupHoldsSettings = $false
        $kept = Save-SettingsCopy $xmlBak
        Remove-Item $xmlBak -Force
        Remove-BackupMarker $xmlBak
        Write-Host "  -KeepSettingsFrom File: the settings file stays as it is, and the backup is set aside as $kept" -ForegroundColor Yellow
    } else {
        $script:BackupHoldsSettings = $true
        $kept = Save-SettingsCopy $PadForgeXml
        Write-Host "  !! Restoring the backup an interrupted run left, before the clean start" -ForegroundColor Yellow
        if ($kept) { Write-Host "  !! The file it replaces is kept as $kept" -ForegroundColor Yellow }
        Copy-Item $xmlBak $PadForgeXml -Force
    }
}
# A backup is written only where none is, so a copy cut short can never leave
# half a file over a good backup. One just put back already holds what the
# settings file holds.
if (-not (Test-Path $xmlBak)) {
    $script:BackupHoldsSettings = $false
    Copy-Item $PadForgeXml $xmlBak -Force
}
Set-BackupMarker $xmlBak
$script:BackupTaken = $true
$script:BackupHoldsSettings = $true
$kept = Save-SettingsCopy $PadForgeXml
Remove-Item $PadForgeXml -Force
Write-Host "  Backed up and deleted PadForge.xml for clean start. A copy of it is kept as $kept"

# Launch PadForge briefly to regenerate default XML, then kill it.
# Poll for the file rather than wait a fixed interval — first-time launch
# on a stock system can take 15-20s for the SDL3 enumeration + initial
# settings flush to complete, and more than 30s on a PC whose processor is
# full. Cap at 120s so we don't hang forever if
# something's broken.
Start-Process $PadForgeExe
$xmlAppeared = $false
$regenClock = [System.Diagnostics.Stopwatch]::StartNew()
while ($regenClock.Elapsed.TotalSeconds -lt 120) {
    if (Test-Path $PadForgeXml) { $xmlAppeared = $true; break }
    Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
}
if ($xmlAppeared) {
    Write-Host ("  PadForge.xml regenerated after {0:N1}s" -f $regenClock.Elapsed.TotalSeconds) -ForegroundColor Green
    # The first flush and the device enumeration write it more than once.
    # It is done when it has held still for a second.
    Wait-FileQuiet -Path $PadForgeXml
} else {
    Write-Host "  !! PadForge.xml never appeared (waited 120s)" -ForegroundColor Yellow
}
Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
Wait-PadForgeGone
if (-not (Test-Path $PadForgeXml)) {
    Write-Host "  !! PadForge.xml not regenerated after clean launch" -ForegroundColor Red
    # Nothing is there to copy aside unless the file appeared since the test.
    $kept = Save-SettingsCopy $PadForgeXml
    Copy-Item $xmlBak $PadForgeXml -Force
    Write-Host "  Restored backup"
    # The file now in place is the owner's own, with the web access code
    # and every setting of theirs. A run staged on it would put them in
    # the published frames, so the run stops here, and the cleanup puts
    # the backup back as at the end of any run.
    Write-Host "  !! The run stops: the frames are taken only from a file PadForge regenerated" -ForegroundColor Red
    exit 1
}

# Load and modify XML
$xml = Read-SettingsXml $PadForgeXml
$ns = $xml.PadForgeSettings

# --- Preserve cached device list (incl. offline placeholder devices) from backup ---
# The clean-start regen above only enumerates currently-connected hardware, so the
# offline placeholder devices (DualSense, Wii Remote, NFC reader, Switch 2 Pro, ...)
# that live in the user's real config are gone. Those placeholders are how the
# device-gated tabs (Pointer, Adaptive Triggers, Lighting, Audio) and the NFC / Power
# Devices-page sections get surfaced for capture without real hardware. Capability
# gating is [XmlIgnore]-computed from VendorId + ProductName, so the cached <Device>
# element is enough to light up every gate even though the device never connects.
# Import the backup's <Devices> node wholesale (it holds both online and offline
# entries; runtime recomputes online state from what's actually plugged in).
try {
    $xmlBakDoc = Read-SettingsXml $xmlBak
    $bakDevices = $xmlBakDoc.PadForgeSettings.SelectSingleNode("Devices")
    if ($bakDevices) {
        $imported = $xml.ImportNode($bakDevices, $true)
        $freshDevices = $ns.SelectSingleNode("Devices")
        if ($freshDevices) { $ns.ReplaceChild($imported, $freshDevices) | Out-Null }
        else { $ns.AppendChild($imported) | Out-Null }
        $devCount = $imported.SelectNodes("Device").Count
        Write-Host "  Preserved $devCount cached devices from backup (incl. offline placeholders)" -ForegroundColor Green
    } else {
        Write-Host "  !! Backup had no <Devices> node -- device-gated captures may be skipped" -ForegroundColor Yellow
    }
} catch {
    Write-Host "  !! Failed to preserve cached devices: $_" -ForegroundColor Yellow
}

# --- Inject synthetic dummy devices for the Wheel + MIDI-input captures ---
# The Wheel group needs a force-feedback wheel and the MIDI-input Devices-page
# preview needs a MIDI controller; neither is among the cached placeholders.
# Gating is offline-safe: the Wheel group is IsLogitechWheel(VendorId, ProdId)
# (G29 = 0x046D / 0xC24F, CapType Driving=22 also lights Force Feedback), and
# the MIDI note/CC preview is CapType == Midi(27). Clone an existing <Device>
# so the XmlSerializer field order matches exactly, then override the identity
# fields, clear what the cloned row records about its own hardware and settings
# (Clear-SyntheticDeviceRecord), and empty the DeviceObjects (the captures need
# the tab/preview, not the mapping picker).
try {
    $devicesNode = $ns.SelectSingleNode("Devices")
    $tmplDev = $devicesNode.SelectSingleNode("Device")
    if ($tmplDev) {
        # A synthetic row stands in for hardware that is NOT already known. The
        # owner's cached <Devices> list grows as they acquire real pads, and a
        # GUID-only check cannot see that: a real PlayStation Move and a real
        # DualSense both arrived during 4.3.x, so the injection added a second
        # row for each and devices-move shipped photographing the SAME
        # controller listed twice. Identity is VID+PID, so dedupe on that too.
        # Snapshot the identities present BEFORE any injection. Testing against
        # the live node instead would compare synthetics to each other, and two
        # of them deliberately share an identity: the Wii Remote and the Wii
        # Balance Board are both 057E:0306, distinguished only by ProductName
        # because the picker's gates compute from VendorId + ProductName. The
        # first version of this check dropped whichever of the pair came second
        # and silently removed both Wii rows from the Devices list.
        # Each identity keeps the GUIDs of its rows. The list can already hold
        # a synthetic row, because an interrupted capture run's xml carries the
        # rows that run injected, and such a row is not the real device.
        $preExistingIds = New-Object 'System.Collections.Generic.Dictionary[string,System.Collections.Generic.List[string]]'
        foreach ($d in $devicesNode.SelectNodes("Device")) {
            $v = $d.SelectSingleNode("VendorId"); $p = $d.SelectSingleNode("ProdId")
            $nm = $d.SelectSingleNode("ProductName"); $ig = $d.SelectSingleNode("InstanceGuid")
            if ($null -ne $v -and $null -ne $p -and $null -ne $nm) {
                $idKey = "$($v.InnerText):$($p.InnerText):$($nm.InnerText)"
                if (-not $preExistingIds.ContainsKey($idKey)) {
                    $preExistingIds[$idKey] = New-Object System.Collections.Generic.List[string]
                }
                $rowGuid = if ($null -ne $ig) { $ig.InnerText } else { "" }
                $preExistingIds[$idKey].Add($rowGuid)
            }
        }
        # NAME is part of the key, not decoration. VID:PID alone is too blunt in
        # both directions. The owner owns a real G29, MIDI keyboard, NFC reader
        # and Joy-Cons, so an identity-only check skipped those synthetics and
        # took pad-wheel, midi-input, nfc-register, joycon-ir-source and the
        # source-picker shots down with them: the real rows carry Windows'
        # names, and the synthetics' EXACT names are what trip the offline
        # identity gates (IsBalanceBoard, HasJoyConIr, HasJoyCon2Mouse compute
        # from VendorId + ProductName). Matching on the name too skips only a
        # synthetic that would render as a visually identical second row, which
        # is the duplicate this check exists to stop.
        # NOT $pid: that is a PowerShell automatic read-only variable (the
        # current process id), and binding it as a parameter throws
        # "Cannot overwrite variable pid because it is read-only or constant"
        # INSIDE the injection try-block, which swallowed the whole synthetic
        # device set and took eighteen shots stale with it in one run.
        # A row under the synthetic's own GUID is the stand-in an earlier run
        # left, so it does not count as the real device.
        function Test-DeviceIdentityExists($vid, $prodId, $name, $ownGuid) {
            $idKey = "${vid}:${prodId}:${name}"
            if (-not $preExistingIds.ContainsKey($idKey)) { return $false }
            foreach ($rowGuid in $preExistingIds[$idKey]) {
                if ($rowGuid -ne $ownGuid) { return $true }
            }
            return $false
        }
        # One row per synthetic GUID, and that row is the one this run built.
        # The list already holds a row with the GUID when the imported Devices
        # node came from an interrupted capture run's xml, the state of
        # 2026-07-12. Skipping the fresh row then left the older run's row as
        # it was, with the serial and SDL GUID that run had cloned into it, so
        # the fresh row takes its place. A second row with the same GUID goes
        # too: duplicate InstanceGuids made every post-import lookup fail on
        # that run. Where the real device has joined the list since, the
        # older run's stand-in is removed and the real row stands alone.
        function Add-DeviceOnce($node) {
            $g = $node.SelectSingleNode("InstanceGuid").InnerText
            # The check that follows the save reads this list
            # (Assert-SyntheticRowsClean).
            if ($script:SyntheticGuids -notcontains $g) { $script:SyntheticGuids += $g }
            $left = @($devicesNode.SelectNodes("Device[InstanceGuid='$g']"))
            $vn = $node.SelectSingleNode("VendorId"); $pn = $node.SelectSingleNode("ProdId")
            $nn = $node.SelectSingleNode("ProductName")
            if ($null -ne $vn -and $null -ne $pn -and $null -ne $nn -and
                (Test-DeviceIdentityExists $vn.InnerText $pn.InnerText $nn.InnerText $g)) {
                foreach ($old in $left) { [void]$devicesNode.RemoveChild($old) }
                # The real row stands in this synthetic row's frames, so it
                # takes the synthetic's documentation serial where it carries
                # one (Set-StandInSerial).
                $docSerial = $node.SelectSingleNode("SerialNumber")
                if ($null -ne $docSerial) {
                    [void](Set-StandInSerial -DevicesNode $devicesNode -Vid $vn.InnerText -ProdId $pn.InnerText `
                        -Name $nn.InnerText -Serial $docSerial.InnerText.Trim() -OwnGuid $g)
                }
                if ($left.Count -gt 0) {
                    Write-Host ("  (real '{0}' already enumerated, the synthetic row an earlier run left is removed)" -f $nn.InnerText)
                } else {
                    Write-Host ("  (real '{0}' already enumerated, synthetic skipped)" -f $nn.InnerText)
                }
                return
            }
            if ($left.Count -gt 0) {
                [void]$devicesNode.ReplaceChild($node, $left[0])
                for ($i = 1; $i -lt $left.Count; $i++) { [void]$devicesNode.RemoveChild($left[$i]) }
                Write-Host "  (dummy $g rebuilt in place of the row an earlier run left)"
                return
            }
            $devicesNode.AppendChild($node) | Out-Null
        }
        # A clone keeps every element of the row it came from, and the
        # template is the first row of the owner's own list. On 2026-10-08
        # that row was a Bluetooth Steam Controller, so the published analog
        # keyboard, NFC reader and MIDI keyboard shots showed its address as
        # SERIAL and its SDL GUID and drew a Power section, and the NFC reader
        # and MIDI keyboard had Hide from Games ticked. A synthetic row
        # therefore gets what PadForge writes for a device it has just met:
        # no serial, SDL GUID, display name, gun calibration or Falcon reach
        # (#521), every per-device switch off, no HidHide instance ids and no
        # peripheral outputs. It owes Home no offer either (HomeOfferPending,
        # #574): a frame of Home must not ask about a row the script made.
        # The aux sensors and the touchpad shape go with the HasGyro,
        # HasAccel and HasTouchpad flags the callers clear and then turn back
        # on for the hardware each row stands in for. Emits nothing, so a
        # caller's return value stays the row alone.
        function Clear-SyntheticDeviceRecord($d) {
            $set = { param($tag, $val) $n = $d.SelectSingleNode($tag); if ($n) { $n.InnerText = "$val" } }
            foreach ($tag in @("SerialNumber", "SdlGuid", "DisplayName", "GunCalibration", "FalconCalibration", "WheelCalibration")) { & $set $tag "" }
            foreach ($tag in @("HidHideEnabled", "ConsumeInputEnabled", "ForceRawJoystickMode",
                               "QuickChargeEnabled", "TouchpadOnlyInPadForge", "TouchpadKeepPending",
                               "HomeOfferPending", "HasAccelAux", "HasGyroAux")) { & $set $tag "false" }
            foreach ($tag in @("IdleDisconnectSeconds", "PeripheralOutputs", "CapTouchpadCount", "MouseDpi")) { & $set $tag 0 }
            foreach ($tag in @("HidHideInstanceIds", "CapTouchpadFingerCounts")) {
                $n = $d.SelectSingleNode($tag); if ($n) { $n.RemoveAll() }
            }
            # Written only when the source device reported them
            # (UserDevice.ShouldSerializeCapTouchpadPressure and its twin,
            # ShouldSerializeCapSenseChannelMask for a pad with capacitive
            # sensors, and ShouldSerializeFlydigiApexModel for a Flydigi Apex
            # pad that answered, #586), so a new record has none of them.
            # HiddenFromList is written only while the Devices page keeps
            # the device in its Hidden fold (#611), so a new record shows.
            foreach ($tag in @("CapTouchpadPressure", "CapTouchpadClick", "CapSenseChannelMask", "FlydigiApexModel", "HiddenFromList")) {
                $n = $d.SelectSingleNode($tag); if ($n) { [void]$d.RemoveChild($n) }
            }
        }
        function New-SyntheticDevice($guid, $name, $vid, $prodId, $path, $capType, $axes, $buttons, $povs) {
            $d = $tmplDev.CloneNode($true)
            $set = { param($tag, $val) $n = $d.SelectSingleNode($tag); if ($n) { $n.InnerText = "$val" } }
            & $set "InstanceGuid" $guid; & $set "InstanceName" $name
            & $set "ProductGuid" $guid;  & $set "ProductName" $name
            & $set "VendorId" $vid;      & $set "ProdId" $prodId
            & $set "DevicePath" $path
            & $set "CapAxeCount" $axes;  & $set "CapButtonCount" $buttons
            & $set "RawButtonCount" $buttons; & $set "CapPovCount" $povs
            & $set "RawAxisCount" $axes; & $set "HasExtraGenericAxes" "false"
            & $set "CapType" $capType
            & $set "HasGyro" "false"; & $set "HasAccel" "false"; & $set "HasTouchpad" "false"
            & $set "HasRumbleTriggers" "false"; & $set "IsEnabled" "true"
            Clear-SyntheticDeviceRecord $d
            # The template's button and axis positions and its object list
            # describe its own hardware. Emptied, the Devices preview and the
            # mapping picker fall back to the dense range from the counts set
            # above (InputService.ResolveButtonIndices and ResolveAxisIndices,
            # MappingDisplayResolver.BuildInputChoices). UserDevice.HasAxis
            # does not: for a row never seen online it reports every axis.
            foreach ($tag in @("CapButtonIndices", "CapAxisIndices", "DeviceObjects")) {
                $n = $d.SelectSingleNode($tag); if ($n) { $n.RemoveAll() }
            }
            return $d
        }
        Add-DeviceOnce (New-SyntheticDevice "aaaa1111-2222-3333-4444-555566667777" "Logitech G29 Driving Force Racing Wheel" 1133 49743 "HID\VID_046D&PID_C24F\dummy" 22 4 24 1)
        Add-DeviceOnce (New-SyntheticDevice "bbbb1111-2222-3333-4444-555566667777" "MIDI Keyboard" 4661 22 "HID\VID_1235&PID_0016\dummy" 27 4 24 1)
        # Wii-family devices for the mapping-source-picker captures (issues #146/#151/#154).
        # The picker offers "Balance Total Weight/Lean X/Lean Y" (IsBalanceBoard),
        # "IR Brightness" (HasJoyConIr), and "Mouse Motion X/Y" (HasJoyCon2Mouse) when the
        # SELECTED device's identity gate fires. All three gates are [XmlIgnore]-computed
        # from VendorId (0x057E = 1406) + ProductName (UserDevice.cs); the exact names below
        # trip them offline. These KEEP their DeviceObjects (cloned from a gamepad template):
        # auto-map builds the mapping-grid rows from a device's DeviceObjects, so an
        # emptied-objects device gives an EMPTY grid with no Source combo to open. The
        # counts and the button and axis positions that go with those objects stay too.
        # The rest of what the template records about its own hardware and settings
        # is cleared (Clear-SyntheticDeviceRecord).
        $gpTemplate = $null
        foreach ($d in $devicesNode.SelectNodes("Device")) {
            $pn = $d.SelectSingleNode("ProductName"); $ct = $d.SelectSingleNode("CapType")
            if ($pn -and $pn.InnerText -like "*DualSense*") { $gpTemplate = $d; break }
            if (-not $gpTemplate -and $ct -and $ct.InnerText -eq "21") { $gpTemplate = $d }
        }
        function New-WiiDevice($guid, $name, $vid, $prodId, $path) {
            $src = if ($gpTemplate) { $gpTemplate } else { $tmplDev }
            $d = $src.CloneNode($true)
            $set = { param($tag, $val) $n = $d.SelectSingleNode($tag); if ($n) { $n.InnerText = "$val" } }
            & $set "InstanceGuid" $guid; & $set "InstanceName" $name
            & $set "ProductGuid" $guid;  & $set "ProductName" $name
            & $set "VendorId" $vid;      & $set "ProdId" $prodId
            & $set "DevicePath" $path;   & $set "CapType" 21
            & $set "HasGyro" "false"; & $set "HasAccel" "false"; & $set "HasTouchpad" "false"
            & $set "HasRumbleTriggers" "false"; & $set "IsEnabled" "true"
            Clear-SyntheticDeviceRecord $d
            return $d
        }
        Add-DeviceOnce (New-WiiDevice "cccc1111-2222-3333-4444-555566667777" "Nintendo Wii Balance Board" 1406 774 "HID\VID_057E&PID_0306\dummy")
        Add-DeviceOnce (New-WiiDevice "dddd1111-2222-3333-4444-555566667777" "Nintendo Switch Joy-Con (R)" 1406 8199 "HID\VID_057E&PID_2007\dummy")
        Add-DeviceOnce (New-WiiDevice "eeee1111-2222-3333-4444-555566667777" "Nintendo Switch 2 Joy-Con (L)" 1406 8198 "HID\VID_057E&PID_2066\dummy")

        # v4 additions. DualShock 3 (#194/#195 motion + the BT/USB support):
        # a Bluetooth-looking path so the Devices page's Details card shows
        # its Link row, gyro+accel true so the Gyro group gates on (SDL sixaxis
        # motion) along with the Pitch and Roll Simulation card (#474,
        # SimulatedGyro.MissingAxes). Keeps gamepad DeviceObjects so the
        # mapping grid has rows. Named "DualShock 3", the name PadForge
        # gives the pad and the one its cached record carries: the old
        # "PLAYSTATION(R)3 Controller" is a Windows HID string the app no
        # longer shows, and four shots shipped with it. A machine with a
        # cached DualShock 3 keeps its real record, which the dedupe below
        # prefers. Its identity and serial are $script:StandInSerials'.
        $ds3Id = $script:StandInSerials["ffff1111-2222-3333-4444-555566667777"]
        $ds3 = New-WiiDevice "ffff1111-2222-3333-4444-555566667777" $ds3Id.Name ([int]$ds3Id.Vid) ([int]$ds3Id.ProdId) "\\?\bthps3bus#{53f88889-1aaf-4353-a047-556b69ec6da6}&dev&vid_054c&pid_0268#a&dummy&1&bt"
        $n = $ds3.SelectSingleNode("HasGyro"); if ($n) { $n.InnerText = "true" }
        $n = $ds3.SelectSingleNode("HasAccel"); if ($n) { $n.InnerText = "true" }
        # The Details card's Serial Number row needs a serial, a
        # documentation address ($script:StandInSerials).
        $n = $ds3.SelectSingleNode("SerialNumber"); if ($n) { $n.InnerText = $ds3Id.Serial }
        Add-DeviceOnce $ds3
        # Steam Controller 2015 (#202 haptic high-tone + #209 home-LED steam
        # lane): VID 0x28DE PID 0x1102 trips IsSteamController2015 and the
        # Guide LED card's steam path. SDL gives both generations the one
        # name, Steam Controller, and the owner's list can hold a real one,
        # so each stand-in carries its year: a part of the name then finds
        # one device.
        Add-DeviceOnce (New-WiiDevice "abab1111-2222-3333-4444-555566667777" "Steam Controller (2015)" 10462 4354 "HID\VID_28DE&PID_1102\dummy")
        # Steam Controller 2026 on its cable, PID 0x1302: its grips play a
        # game's haptics, its rumble and its trigger effects
        # (HapticToneService.HasSampledGrips).
        Add-DeviceOnce (New-WiiDevice "abab2026-2222-3333-4444-555566667777" "Steam Controller (2026)" 10462 4866 "HID\VID_28DE&PID_1302\dummy")
        # Xbox Series X: deterministic stand-in (the cached list may only
        # carry an Xbox One pad). The XInput# path gates the Guide LED
        # card, the Series PID (0x0B12) passes the impulse-trigger set,
        # and HasRumbleTriggers surfaces the Impulse Triggers group.
        # UNIQUE ProductName ("...GIP...") on purpose: the user's REAL cached
        # Xbox Series X is also named "Xbox Series X Controller", and worse, the
        # Xbox slot's PRESET is "Xbox Series X|S Controller (Bluetooth)". A bare
        # "Xbox Series X" name-part therefore collides with the preset combo item,
        # so Select-MappedDevice picked the PRESET dropdown instead of the device
        # and the Impulse-Triggers / Guide-LED tabs never followed. Matching the
        # GIP suffix (below) selects THIS device unambiguously; the preset has no
        # "GIP" in it. The Devices page trims the "Controller" suffix, so the card
        # reads "Xbox Series X GIP" and the dropdown reads the full name. Both
        # contain "Xbox Series X GIP".
        $xsx = New-WiiDevice "acac1111-2222-3333-4444-555566667777" "Xbox Series X GIP Controller" 1118 2834 "XInput#0\dummy"
        $n = $xsx.SelectSingleNode("HasRumbleTriggers"); if ($n) { $n.InnerText = "true" }
        Add-DeviceOnce $xsx
        # Wii Remote (#146 Pointer group + #196 Clone Device on the Extended slot).
        # HasIrCamera is identity-derived: VendorId 0x057E (1406) AND ProductName
        # starting "Nintendo Wii Remote" (UserDevice.cs:142). The user's cache no
        # longer carries a paired Wii Remote, so the Pointer group + Extended-slot
        # clone had no device to gate on. New-WiiDevice keeps gamepad DeviceObjects
        # so auto-map builds a grid and the Clone-Device button has rows to clone.
        Add-DeviceOnce (New-WiiDevice "11110000-2222-3333-4444-555566667777" "Nintendo Wii Remote" 1406 774 "HID\VID_057E&PID_0306\wiimotedummy")
        # NFC reader (#150 live tag preview + register modal). CapType 28 (Nfc,
        # InputTypes.cs:85) drives IsNfcDevice -> the Devices-page NFC section and
        # the "Register / Manage NFC Tags" button (ShowRegisterNfcTag). The user's
        # cache has no NFC reader anymore, so the whole NFC block was skipped.
        Add-DeviceOnce (New-SyntheticDevice "22220000-2222-3333-4444-555566667777" "NFC Reader" 1839 8704 "HID\VID_072F&PID_2200\dummy" 28 0 0 0)

        # ── THE RULE: a synthetic device is all a capture EVER needs ──
        #
        # Owner ruling 2026-08-19, and it applies to ANY device, not just
        # these: the harness must never depend on real hardware being
        # plugged in, powered on, or charged. Every gated surface is gated
        # on IDENTITY (vendor/product id and capability flags), all of
        # which a dummy row carries perfectly well.
        #
        # This block exists because the DualSense-gated tabs (Adaptive
        # Triggers, Lighting, Gyro, Touchpad, Audio, plus devices-power)
        # were reached by name-matching the owner's REAL pad. When that pad
        # was flat, six shots silently went stale and a whole capture run
        # was spent discovering it. There was never a reason for it: the
        # gates read VendorId 0x054C with ProdId 0x0CE6 / 0x0DF2
        # (UserDevice.HasVoicePhrases and its siblings), which is three
        # numbers in an XML row.
        #
        # DualSense: gyro + accel + touchpad true so every conditional tab
        # on the Pad page realizes.
        $ds5Id = $script:StandInSerials["bbbb2222-3333-4444-5555-666677778888"]
        $ds5 = New-WiiDevice "bbbb2222-3333-4444-5555-666677778888" $ds5Id.Name ([int]$ds5Id.Vid) ([int]$ds5Id.ProdId) "HID\VID_054C&PID_0CE6\dummy"
        foreach ($f in @("HasGyro", "HasAccel", "HasTouchpad")) {
            $n = $ds5.SelectSingleNode($f); if ($n) { $n.InnerText = "true" }
        }
        # devices-quick-charge needs the Quick Charge row, which draws only
        # for a Bluetooth path or a serial that parses as a Bluetooth address
        # (DeviceRowViewModel.ComputeShowQuickCharge), a documentation
        # address that parses as one ($script:StandInSerials).
        $n = $ds5.SelectSingleNode("SerialNumber"); if ($n) { $n.InnerText = $ds5Id.Serial }
        Add-DeviceOnce $ds5
        # PlayStation Move (#277): VID 0x054C PID 0x03D5, motion-only wand.
        $move = New-WiiDevice "bbbb3333-3333-4444-5555-666677778888" "PlayStation Move Motion Controller" 1356 981 "HID\VID_054C&PID_03D5\dummy"
        foreach ($f in @("HasGyro", "HasAccel")) {
            $n = $move.SelectSingleNode($f); if ($n) { $n.InnerText = "true" }
        }
        Add-DeviceOnce $move
        # Microphone row for the voice-macro block (#317). CapType 31 =
        # Microphone (InputTypes.cs:98). The old comment here claimed live
        # Windows audio endpoints meant "there is no dummy to inject";
        # the type is a number in the same row as every other one.
        Add-DeviceOnce (New-SyntheticDevice "bbbb4444-3333-4444-5555-666677778888" "Microphone Array (Synthetic)" 19785 17232 "SWD\MMDEVAPI\dummy-mic" 31 0 1 0)
        # Analog keyboard (#468). CapType 38 (InputDeviceType.AnalogKeyboard)
        # turns the Devices-page preview into the Key Depth chips. 1532:02A6
        # is the Razer Huntsman V3 Pro, the name AnalogKeyboardCatalog
        # .ModelName gives that ID, and the path takes the reader's
        # analogkb:// form (AnalogKeyboardDevice).
        Add-DeviceOnce (New-SyntheticDevice "cdcd1111-2222-3333-4444-555566667777" "Razer Huntsman V3 Pro" 5426 678 "analogkb://1532:02a6:dummy" 38 0 0 0)
        # Two mice for a mouse's own Lighting and Force Feedback groups (#494).
        # CapType 18 is Mouse (InputTypes.cs). 046D:C08B is the G502 HERO
        # (Solaar descriptors.py), lit over HID++, and 1038:1730 the Rival
        # 710 (SteelSeriesDirectProtocol.cs), whose rumble GG plays. Each
        # starts as a new record, with no outputs found on it: the shots'
        # recipe writes that record with the assignment
        # (Ensure-DeviceAssigned -PeripheralOutputs).
        Add-DeviceOnce (New-SyntheticDevice "efef1111-2222-3333-4444-555566667777" "Logitech G502 HERO Gaming Mouse" 1133 49291 "HID\VID_046D&PID_C08B&MI_00\dummy" 18 3 5 0)
        Add-DeviceOnce (New-SyntheticDevice "efef2222-2222-3333-4444-555566667777" "SteelSeries Rival 710 Gaming Mouse" 4152 5936 "HID\VID_1038&PID_1730&MI_00\dummy" 18 3 5 0)
        # A Novint Falcon (#521) for its card in the Force Feedback group. The
        # pad page shows the card for a selected row whose CapType is
        # NovintFalcon, 43 (PadPage SyncFalconCard), so an offline row shows
        # it. 0403:CB48 and the falcon:// path are what an open Falcon gets:
        # three axes and the grip's four buttons.
        Add-DeviceOnce (New-SyntheticDevice "fafa1111-2222-3333-4444-555566667777" "Novint Falcon" 1027 52040 "falcon://1" 43 3 4 0)

        Write-Host "  Injected synthetic G29 wheel + MIDI Keyboard + 3 Wii-family + DS3 + 2 Steam Controllers + Xbox GIP + Wii Remote + NFC + DualSense + PlayStation Move + Microphone + analog keyboard + 2 mice + Novint Falcon" -ForegroundColor Green
    }
} catch {
    Write-Host "  !! Failed to inject synthetic devices: $_" -ForegroundColor Yellow
}

# --- Clear all existing slots so we start fresh with exactly 5 ---
$slotCreatedNode = $ns.SelectSingleNode("SlotCreated")
if ($slotCreatedNode) {
    $slotCreatedNode.InnerText = ("false," * 15 + "false")
    Write-Host "  Cleared all existing slots"
}
$slotEnabledNode = $ns.SelectSingleNode("SlotEnabled")
if ($slotEnabledNode) {
    $slotEnabledNode.InnerText = ("false," * 15 + "false")
}
$slotTypesNode = $ns.SelectSingleNode("SlotControllerTypes")
if ($slotTypesNode) {
    $slotTypesNode.InnerText = ("Xbox360," * 15 + "Xbox360")
    Write-Host "  Reset all slot types to Xbox (XML enum 'Xbox360' kept verbatim for back-compat)"
}

# --- Inject a test profile (profiles only -- slots created via UI later) ---
$profilesNode = $ns.SelectSingleNode("Profiles")
if (-not $profilesNode) {
    $profilesNode = $xml.CreateElement("Profiles")
    $ns.AppendChild($profilesNode) | Out-Null
}
if ($profilesNode.ChildNodes.Count -eq 0) {
    $prof = $xml.CreateElement("Profile")
    @{
        "Name" = "Rocket League"
        "Executables" = "RocketLeague.exe"
        "IsActive" = "false"
    }.GetEnumerator() | ForEach-Object {
        $e = $xml.CreateElement($_.Key); $e.InnerText = $_.Value; $prof.AppendChild($e) | Out-Null
    }
    $profilesNode.AppendChild($prof) | Out-Null
    Write-Host "  Injected test profile"
}

# --- Inject test macros (so the Macros & Menus screenshot shows content) ---
# These are written in MacroData's declared element order. That is worth keeping
# because XmlSerializer reads elements in declared order, but be clear about
# what it does NOT explain: on 2026-08-09 all five macros were discarded at load
# and every macro shot came out blank, and reordering them did not fix it. The
# 2026-07-30 pad-macros.png shows the same five loaded correctly from the
# ORIGINAL out-of-order XML, complete with the "Left Trigger > 50%" chip, so
# order was never the cause. What changed between those two dates has not been
# identified. Do not treat this ordering as the fix.
# MacroData order:  PadIndex Name IsEnabled TriggerButtons TriggerDeviceGuid
#   TriggerRawButtons TriggerSource TriggerMode TriggerHoldMs
#   TriggerDoublePressMs LayerMask ConsumeTriggerButtons RepeatMode RepeatCount
#   RepeatDelayMs PairId ReleaseLingerMs TriggerCustomButtons TriggerAxisTargets
#   TriggerAxisDirections TriggerAxisThreshold TriggerPovs TriggerInputs
#   TriggerExpression TriggerExpressionVariables Actions
# ActionData order: Type(0) ButtonFlags(1) KeyCode(3) KeyString(4) DurationMs(5)
#   AxisTarget(7) VolumeLimit(12) MouseSensitivity(13) MouseButton(14)
#   MouseX(51) MouseY(52) IntervalMs(53) DisconnectTarget(57)
# Adding a field means inserting it at its declared position, not appending.
$macrosNode = $ns.SelectSingleNode("Macros")
if (-not $macrosNode) {
    $macrosNode = $xml.CreateElement("Macros")
    $ns.AppendChild($macrosNode) | Out-Null
}
if ($macrosNode.ChildNodes.Count -eq 0) {
    # Macro 1: "Quick Combo" — combo trigger (button + axis), multiple action types
    $m1Xml = @'
<Macro PadIndex="0">
  <Name>Quick Combo</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerButtons>4096</TriggerButtons>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>OnPress</TriggerMode>
  <ConsumeTriggerButtons>true</ConsumeTriggerButtons>
  <RepeatMode>Once</RepeatMode>
  <TriggerAxisTargets>LeftTrigger</TriggerAxisTargets>
  <TriggerAxisThreshold>50</TriggerAxisThreshold>
  <Actions>
    <Action><Type>ButtonPress</Type><ButtonFlags>4096</ButtonFlags><DurationMs>100</DurationMs></Action>
    <Action><Type>Delay</Type><DurationMs>200</DurationMs></Action>
    <Action><Type>KeyPress</Type><KeyCode>32</KeyCode><DurationMs>50</DurationMs></Action>
    <Action><Type>MouseButtonPress</Type><DurationMs>50</DurationMs><MouseButton>Left</MouseButton></Action>
  </Actions>
</Macro>
'@
    # Macro 2: "Volume Control" — Always trigger mode, volume + mouse move
    $m2Xml = @'
<Macro PadIndex="0">
  <Name>Volume Control</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>Always</TriggerMode>
  <RepeatMode>Once</RepeatMode>
  <Actions>
    <Action><Type>SystemVolume</Type><AxisTarget>LeftTrigger</AxisTarget><VolumeLimit>75</VolumeLimit></Action>
    <Action><Type>MouseMove</Type><AxisTarget>RightStickX</AxisTarget><MouseSensitivity>15</MouseSensitivity></Action>
  </Actions>
</Macro>
'@
    # Macro 3: "Sleep Controller". Chord trigger, single DisconnectController action.
    # Surfaces the #162 Disconnect editor (Target dropdown) for the Macros screenshot.
    $m3Xml = @'
<Macro PadIndex="0">
  <Name>Sleep Controller</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerButtons>48</TriggerButtons>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>OnPress</TriggerMode>
  <ConsumeTriggerButtons>true</ConsumeTriggerButtons>
  <RepeatMode>Once</RepeatMode>
  <Actions>
    <Action><Type>DisconnectController</Type><DisconnectTarget>TriggeringDevice</DisconnectTarget></Action>
  </Actions>
</Macro>
'@
    # Macro 4: "Center Cursor" (#9). Single MoveMouseToScreenPosition action so
    # the new editor (Mouse X / Mouse Y + "Pick on screen") renders for the
    # macro-move-mouse capture. Trigger = both stick buttons (2 chips, keeping
    # the trigger block the same height as Sleep Controller so the action-row
    # coordinates below match across all three macro captures).
    $m4Xml = @'
<Macro PadIndex="0">
  <Name>Center Cursor</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerButtons>192</TriggerButtons>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>OnPress</TriggerMode>
  <ConsumeTriggerButtons>true</ConsumeTriggerButtons>
  <RepeatMode>Once</RepeatMode>
  <Actions>
    <Action><Type>MoveMouseToScreenPosition</Type><MouseX>960</MouseX><MouseY>540</MouseY></Action>
  </Actions>
</Macro>
'@
    # Macro 5: "Rapid Fire" (#9). Single RepeatKeyWhileHeld action so the
    # interval editor + key-combo panel render for the macro-repeat-key capture.
    # Trigger = both shoulders (2 chips, same layout parity).
    $m5Xml = @'
<Macro PadIndex="0">
  <Name>Rapid Fire</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerButtons>768</TriggerButtons>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>OnPress</TriggerMode>
  <ConsumeTriggerButtons>true</ConsumeTriggerButtons>
  <RepeatMode>Once</RepeatMode>
  <Actions>
    <Action><Type>RepeatKeyWhileHeld</Type><KeyCode>32</KeyCode><KeyString>{Space}</KeyString><IntervalMs>75</IntervalMs></Action>
  </Actions>
</Macro>
'@
    # Macro 6: "Aim Layer" (#377). One SwitchLayer action so the layer
    # dropdown renders for the macro-switch-layer capture. The action DTO is
    # ActionData's declared order (SettingsService.cs): Type first, then
    # SwitchLayerMask, which sits at position 38 and therefore after Type
    # whichever other fields are present. SwitchLayerMask is a layer MASK,
    # not a display name, so it must equal the ShiftActivator's LayerMask on
    # the same slot or the dropdown opens on a layer the slot never declared.
    # Write-SlotStructures below authors that activator on slot 0, the slot
    # every one of these macros rides.
    # Trigger = both face buttons X + Y (16384 + 32768), TWO chips, keeping
    # the trigger block the same height as Sleep Controller so the action-row
    # coordinate the other macro captures use stays valid for this one.
    $m6Xml = @'
<Macro PadIndex="0">
  <Name>Aim Layer</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerButtons>49152</TriggerButtons>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>OnPress</TriggerMode>
  <ConsumeTriggerButtons>true</ConsumeTriggerButtons>
  <RepeatMode>Once</RepeatMode>
  <Actions>
    <Action><Type>SwitchLayer</Type><SwitchLayerMask>Aim</SwitchLayerMask></Action>
  </Actions>
</Macro>
'@
    $frag1 = $xml.CreateDocumentFragment(); $frag1.InnerXml = $m1Xml.Trim()
    $macrosNode.AppendChild($frag1) | Out-Null
    $frag2 = $xml.CreateDocumentFragment(); $frag2.InnerXml = $m2Xml.Trim()
    $macrosNode.AppendChild($frag2) | Out-Null
    $frag3 = $xml.CreateDocumentFragment(); $frag3.InnerXml = $m3Xml.Trim()
    $macrosNode.AppendChild($frag3) | Out-Null
    $frag4 = $xml.CreateDocumentFragment(); $frag4.InnerXml = $m4Xml.Trim()
    $macrosNode.AppendChild($frag4) | Out-Null
    $frag5 = $xml.CreateDocumentFragment(); $frag5.InnerXml = $m5Xml.Trim()
    $macrosNode.AppendChild($frag5) | Out-Null
    # Macro 7: "Key Glow" (#468). One SetChromaColor action so the color
    # card renders for the macro-set-chroma-color capture. The action
    # reuses the lightbar fields for its color (MacroItem binds
    # LightbarR/G/B on this card), written in ActionData's declared order:
    # Type, DurationMs, then LightbarR, LightbarG, LightbarB. The color is
    # the app's ember, #FF6B2C. Trigger = D-pad Left + D-pad Right (4 + 8),
    # two chips, the same trigger block height as the macros above.
    $m7Xml = @'
<Macro PadIndex="0">
  <Name>Key Glow</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerButtons>12</TriggerButtons>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>OnPress</TriggerMode>
  <ConsumeTriggerButtons>true</ConsumeTriggerButtons>
  <RepeatMode>Once</RepeatMode>
  <Actions>
    <Action><Type>SetChromaColor</Type><DurationMs>1000</DurationMs><LightbarR>255</LightbarR><LightbarG>107</LightbarG><LightbarB>44</LightbarB></Action>
  </Actions>
</Macro>
'@
    $frag6 = $xml.CreateDocumentFragment(); $frag6.InnerXml = $m6Xml.Trim()
    $macrosNode.AppendChild($frag6) | Out-Null
    $frag7 = $xml.CreateDocumentFragment(); $frag7.InnerXml = $m7Xml.Trim()
    $macrosNode.AppendChild($frag7) | Out-Null
    # Macro 8: "Open Abilities" (#630). One OpenMenu action, so the step's
    # Menu picker renders for macro-open-menu, open on the slot's menus.
    # OpenMenuId is a menu's number, and 3 is the Ability Bar of
    # Write-SlotStructures. Trigger = D-pad Up + D-pad Down (1 + 2), two
    # chips, the same trigger block height as the macros above.
    $m8Xml = @'
<Macro PadIndex="0">
  <Name>Open Abilities</Name>
  <IsEnabled>true</IsEnabled>
  <TriggerButtons>3</TriggerButtons>
  <TriggerSource>OutputController</TriggerSource>
  <TriggerMode>OnPress</TriggerMode>
  <ConsumeTriggerButtons>true</ConsumeTriggerButtons>
  <RepeatMode>Once</RepeatMode>
  <Actions>
    <Action><Type>OpenMenu</Type><OpenMenuId>3</OpenMenuId></Action>
  </Actions>
</Macro>
'@
    $frag8 = $xml.CreateDocumentFragment(); $frag8.InnerXml = $m8Xml.Trim()
    $macrosNode.AppendChild($frag8) | Out-Null
    Write-Host "  Injected 8 test macros"
}

# --- Ensure PadForge starts with window visible (not minimized to tray) ---
$appSettings = $ns.SelectSingleNode("AppSettings")
if ($appSettings) {
    $smNode = $appSettings.SelectSingleNode("StartMinimized")
    if ($smNode) { $smNode.InnerText = "false" }
    else {
        $smNode = $xml.CreateElement("StartMinimized")
        $smNode.InnerText = "false"
        $appSettings.AppendChild($smNode) | Out-Null
    }
    Write-Host "  Set StartMinimized=false for capture"

    # Both assignment prompts OFF for the run. Every Windows microphone is an
    # input device (#317), and this settings copy has never seen the PC's
    # microphone, so PadForge offered it as newly connected on every pad
    # page and the banner sat across the top of the frame. The real pads the
    # run assigns are new to this copy too. The one shot of the card that
    # governs the prompts turns them back on for its frame
    # (Set-AssignOfferBoxes). The owner's values ride the backup. Home's
    # offer (#574) is off with them: a device the run meets for the first
    # time would put its offer across the top of every Home frame.
    foreach ($aoName in @("AssignOfferNewDevice", "AssignOfferEmptySlot", "AssignOfferHome")) {
        $aoNode = $appSettings.SelectSingleNode($aoName)
        if (-not $aoNode) {
            $aoNode = $xml.CreateElement($aoName)
            $appSettings.AppendChild($aoNode) | Out-Null
        }
        $aoNode.InnerText = "false"
    }
    Write-Host "  Set AssignOfferNewDevice=false, AssignOfferEmptySlot=false, AssignOfferHome=false for capture"

    # Every run starts from a known view, because Set-ViewMode reads it from
    # this file: 2D for a run of nothing but 2D shots, which then never
    # toggles, 3D for every other run. The owner's value rides the backup and
    # is restored in STEP 4.
    $v2Node = $appSettings.SelectSingleNode("Use2DControllerView")
    if (-not $v2Node) {
        $v2Node = $xml.CreateElement("Use2DControllerView")
        $appSettings.AppendChild($v2Node) | Out-Null
    }
    $v2Node.InnerText = if ($script:Start2D) { "true" } else { "false" }
    Write-Host "  Set Use2DControllerView=$($v2Node.InnerText)"

    # Enable web controller server for web screenshots
    $wcNode = $appSettings.SelectSingleNode("EnableWebController")
    if ($wcNode) { $wcNode.InnerText = "true" }
    else {
        $wcNode = $xml.CreateElement("EnableWebController")
        $wcNode.InnerText = "true"
        $appSettings.AppendChild($wcNode) | Out-Null
    }
    Write-Host "  Set EnableWebController=true for capture"

    # Workshop gate (#9): seed the community-config opt-in OFF so the browse
    # dialog opens on its cold-forge state for the workshop-cold capture. This
    # is a TEMPORARY capture-xml toggle only: the owner's real setting lives in
    # the backup and is restored untouched in STEP 4. The dialog's own Enable
    # button flips this capture-xml copy for the search/manifest shots.
    $ccNode = $appSettings.SelectSingleNode("EnableCommunityConfigLookup")
    if ($ccNode) { $ccNode.InnerText = "false" }
    else {
        $ccNode = $xml.CreateElement("EnableCommunityConfigLookup")
        $ccNode.InnerText = "false"
        $appSettings.AppendChild($ccNode) | Out-Null
    }
    Write-Host "  Set EnableCommunityConfigLookup=false (workshop cold-forge shot)"

    # Head tracking (#355). The Head Tracker (OpenTrack) device row exists
    # only while the master switch is on: with it off there is no row, no
    # socket and no thread, so devices-head-tracking would photograph a
    # Devices page that cannot contain what the shot is named after. The
    # Head Tracking page renders either way, but its status line reads
    # "Stopped" while the feature is off, and the docs page shows it live.
    # This is the harness's own rule at work: the state is one bool in the
    # settings file, so write it rather than clicking for it. The owner's
    # real value rides the backup and is restored in STEP 4.
    $htNode = $appSettings.SelectSingleNode("HeadTrackingEnabled")
    if ($htNode) { $htNode.InnerText = "true" }
    else {
        $htNode = $xml.CreateElement("HeadTrackingEnabled")
        $htNode.InnerText = "true"
        $appSettings.AppendChild($htNode) | Out-Null
    }
    Write-Host "  Set HeadTrackingEnabled=true (Head Tracker device row + live status)"

    # Three 5.0.0 switches that decide what a shot can show, written the
    # same way. The web controller's plain HTTP address draws its port,
    # access code, status and QR only while it serves. The analog keyboard
    # and Bliss-Box readers print their status lines in the Settings Input
    # Engine card only while they run. The access code is the capture
    # file's own: it is stored encrypted in PadForge.xml, which STEP 0
    # regenerated, so the owner's code never reaches a picture. The owner's
    # values ride the backup and are restored in STEP 4.
    foreach ($sw in @("EnableWebControllerPlainHttp", "AnalogKeyboardsEnabled", "BlissBoxEnabled")) {
        $swNode = $appSettings.SelectSingleNode($sw)
        if (-not $swNode) {
            $swNode = $xml.CreateElement($sw)
            $appSettings.AppendChild($swNode) | Out-Null
        }
        $swNode.InnerText = "true"
        Write-Host "  Set $sw=true"
    }

    # Four 5.2.0 switches, written the same way. The Game Mods
    # (#529) and Game Telemetry (#531) pages report their listeners only
    # while they listen, and the Settings cards for the Novint Falcon (#521)
    # and keyboard screens (#519) show their library lines only while on.
    # The DSX stand-in stays as the file has it, off. The owner's values
    # ride the backup and are restored in STEP 4.
    foreach ($sw in @("EnableGameModServer", "EnableGameTelemetry", "NovintFalconEnabled", "KeyboardScreensEnabled")) {
        $swNode = $appSettings.SelectSingleNode($sw)
        if (-not $swNode) {
            $swNode = $xml.CreateElement($sw)
            $appSettings.AppendChild($swNode) | Out-Null
        }
        $swNode.InnerText = "true"
        Write-Host "  Set $sw=true"
    }

    # 5.3.0: the Twitch Chat row (#555) exists only while EnableTwitchChat is
    # on. No channel is written, so nothing connects to Twitch, and the row
    # and its Extras page show what a first setup shows. The owner's value
    # rides the backup and is restored in STEP 4.
    $twNode = $appSettings.SelectSingleNode("EnableTwitchChat")
    if (-not $twNode) {
        $twNode = $xml.CreateElement("EnableTwitchChat")
        $appSettings.AppendChild($twNode) | Out-Null
    }
    $twNode.InnerText = "true"
    Write-Host "  Set EnableTwitchChat=true"

    # Two named NFC tags, in place of any the file held (Set-StagedNfcTags).
    [void](Set-StagedNfcTags -Doc $xml -AppSettings $appSettings)

    # No row of a USB test board (Remove-TestBoardPads).
    Remove-TestBoardPads -DevicesNode $xml.PadForgeSettings.SelectSingleNode("Devices")

    # Remote Play on, with its devices and a paired PC (Set-StagedRemotePlay).
    [void](Set-StagedRemotePlay -Doc $xml -AppSettings $appSettings)

    # One custom telemetry format (#531), so the Custom Formats window opens
    # on a format with its fields rather than an empty list. The shape is
    # AppSettingsData.GameTelemetryFormats: a Format per format, a Field per
    # field, every value an attribute (CustomTelemetryFormat.cs).
    $fmtList = $appSettings.SelectSingleNode("GameTelemetryFormats")
    if (-not $fmtList) {
        $fmtList = $xml.CreateElement("GameTelemetryFormats")
        $appSettings.AppendChild($fmtList) | Out-Null
    }
    if (-not $fmtList.SelectSingleNode("Format")) {
        $fmt = $xml.CreateElement("Format")
        foreach ($a in @(@("Name", "My Rally Game"), @("Kind", "Binary"), @("Length", "64"))) { $fmt.SetAttribute($a[0], $a[1]) }
        foreach ($f in @(
                @{ Target = "Speed"; Offset = "0"; Type = "F32"; Scale = "3.6" },
                @{ Target = "Rpm"; Offset = "4"; Type = "F32"; Scale = "1" },
                @{ Target = "Gear"; Offset = "8"; Type = "S32"; Scale = "1" },
                @{ Target = "Throttle"; Offset = "12"; Type = "F32"; Scale = "1" },
                @{ Target = "Brake"; Offset = "16"; Type = "F32"; Scale = "1" },
                @{ Target = "Variable"; Name = "Boost"; Offset = "20"; Type = "F32"; Scale = "1"; Min = "0"; Max = "2" })) {
            $fieldNode = $xml.CreateElement("Field")
            foreach ($k in @("Target", "Name", "Offset", "Type", "Scale", "Min", "Max")) {
                if ($f.ContainsKey($k)) { $fieldNode.SetAttribute($k, $f[$k]) }
            }
            $fmt.AppendChild($fieldNode) | Out-Null
        }
        $fmtList.AppendChild($fmt) | Out-Null
        Write-Host "  Added the custom telemetry format 'My Rally Game'"
    }

    # Force English language for screenshots (nav items use localized text)
    $langNode = $appSettings.SelectSingleNode("Language")
    if ($langNode) { $langNode.InnerText = "en" }
    else {
        $langNode = $xml.CreateElement("Language")
        $langNode.InnerText = "en"
        $appSettings.AppendChild($langNode) | Out-Null
    }
    Write-Host "  Set Language=en for English screenshots"
}

$kept = Save-SettingsXml $xml $PadForgeXml
Write-Host "  Saved modified PadForge.xml. The file it replaced is kept as $kept" -ForegroundColor Green
Assert-SyntheticRowsClean ($ns.SelectSingleNode("Devices")) $script:SyntheticGuids | Out-Null
}

# Tail mode and the Direct path both skip STEP 0 and reuse a staged settings
# file, tail mode the one an earlier run left and the Direct path the staging
# run's snapshot, so the starting view is written here the same way. The log
# names the mode that ran. The owner's backup is not touched.
if (-not $script:doSetup) {
    $modeLabel = if ($script:Direct) { "Direct" } else { "Tail mode" }
    $tx = Read-SettingsXml $PadForgeXml
    # No STEP 0 built this file, so the check STEP 0 makes of its own save is
    # made of the reused file here, before PadForge starts on it.
    if (-not (Assert-SyntheticRowsClean ($tx.PadForgeSettings.SelectSingleNode("Devices")) $script:SyntheticGuids)) {
        $rebuild = if ($script:Direct) { "A run with -StageAll rebuilds the snapshot." } else { "The next run rebuilds the file." }
        Write-Host "  !! ${modeLabel}: the reused file failed that check. $rebuild" -ForegroundColor Red
    }
    $tApp = $tx.PadForgeSettings.SelectSingleNode("AppSettings")
    if ($tApp) {
        # What STEP 0 now writes and a file an earlier staging saved can lack:
        # a real row's documentation serial where it stands in for a synthetic
        # row that carries one, the two named NFC tags, and Remote Play with
        # its devices. Each leaves a file that already has them as it is. This
        # is the run's copy: the owner's file went to the backup before the
        # snapshot or the staged file was put in its place.
        $tDevices = $tx.PadForgeSettings.SelectSingleNode("Devices")
        foreach ($sg in $script:StandInSerials.Keys) {
            $si = $script:StandInSerials[$sg]
            [void](Set-StandInSerial -DevicesNode $tDevices -Vid $si.Vid -ProdId $si.ProdId -Name $si.Name -Serial $si.Serial -OwnGuid $sg)
        }
        Remove-TestBoardPads -DevicesNode $tDevices
        [void](Set-StagedNfcTags -Doc $tx -AppSettings $tApp)
        [void](Set-StagedRemotePlay -Doc $tx -AppSettings $tApp)
        $tNode = $tApp.SelectSingleNode("Use2DControllerView")
        if (-not $tNode) {
            $tNode = $tx.CreateElement("Use2DControllerView")
            $tApp.AppendChild($tNode) | Out-Null
        }
        $tNode.InnerText = if ($script:Start2D) { "true" } else { "false" }
        $kept = Save-SettingsXml $tx $PadForgeXml
        Write-Host "  ${modeLabel}: set Use2DControllerView=$($tNode.InnerText) in the reused file. The file as it was is kept as $kept"
    } else {
        Write-Host "  !! ${modeLabel}: no AppSettings in $PadForgeXml, so the starting view is unknown" -ForegroundColor Red
        $script:ViewUnknown = $true
    }
}

# ==============================================================================
# STEP 1: Start PadForge
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 1: Start PadForge ===" -ForegroundColor Cyan
Start-Process $PadForgeExe
Write-Host "  Waiting for PadForge to start..."
$timeout = 120
$proc = Wait-PadForgeReady -TimeoutSec $timeout
$started = [bool]$proc
if (-not $started) {
    $kept = Save-SettingsCopy $PadForgeXml
    Write-Host "  !! PadForge failed to start in ${timeout}s. The capture file is kept as $kept" -ForegroundColor Red
    Copy-Item $xmlBak $PadForgeXml -Force
    exit 1
}

$hwnd = $proc.MainWindowHandle
Write-Host "  PadForge PID=$($proc.Id) HWND=$hwnd" -ForegroundColor Green

# ==============================================================================
# STEP 2: Setup window
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 2: Setup window ===" -ForegroundColor Cyan

## No TOPMOST, ever: ForceFG before each
## click/Cap is the mechanism; TOPMOST pins PadForge over the user's other
## windows and a mid-script failure leaves it stuck there.
[Win32]::ForceFG($hwnd)
# The elevated console is OUR window and it must never appear in a shot.
# Cap calls ForceFG first, but ForceFG can lose to Windows' foreground-lock
# rules and Cap does not verify it won, so a losing race put the console on
# top of devices.png and devices-facet-chips.png in the 4.1.0 set (both
# shipped to the repo, the website and the docs before anyone looked).
# Hiding it outright removes the race instead of narrowing it.
# Default false so the macro gates below are readable even if the macro section
# never runs. Under Set-StrictMode -Version Latest an unset variable is a
# terminating error, and that class of mistake already cost this script two runs.
$script:MacrosPresent = $false
$script:consoleWnd = [Win32]::GetConsoleWindow()
if ($script:consoleWnd -ne [IntPtr]::Zero) {
    [Win32]::ShowWindow($script:consoleWnd, 0) | Out-Null  # SW_HIDE
    Write-Host "Console hidden for the capture run."
}

[Win32]::ShowWindow($hwnd, 3) | Out-Null  # SW_MAXIMIZE
Start-Sleep -Milliseconds 700

$rect = New-Object Win32+RECT
[Win32]::GetWindowRect($hwnd, [ref]$rect) | Out-Null
$winW = $rect.Right - $rect.Left; $winH = $rect.Bottom - $rect.Top
Write-Host "  Window: ${winW}x${winH} at ($($rect.Left),$($rect.Top))"

$uiaRoot = [System.Windows.Automation.AutomationElement]::RootElement
$pidCond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ProcessIdProperty, $proc.Id)
$uiaWin = $uiaRoot.FindFirst($TC, $pidCond)
if (-not $uiaWin) {
    $kept = Save-SettingsCopy $PadForgeXml
    Write-Host "  !! UIA fail. The capture file is kept as $kept" -ForegroundColor Red
    Copy-Item $xmlBak $PadForgeXml -Force
    exit 1
}
Write-Host "  UIA: '$($uiaWin.Current.Name)'"

# Warm-up click
[Win32]::ForceFG($hwnd)
Start-Sleep -Milliseconds 200
$wr = New-Object Win32+RECT
[Win32]::GetWindowRect($hwnd, [ref]$wr) | Out-Null
# On the title bar's empty caption, beside the search box (Get-TitleRestX): a
# click on the box opens Search.
Click-At (Get-TitleRestX $wr) (($wr.Top + 30))
Start-Sleep -Milliseconds 500

# ==============================================================================
# STEP 2b: Create the controller slots through Add a Controller
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 2b: Create controller slots via UI ===" -ForegroundColor Cyan

# Helper: click Add Controller sidebar item, then click a type tile by AutomationId
function Add-SlotViaDialog {
    param([string]$TypeBtnAid, [string]$TypeLabel)
    # A dialog that opens without its tiles, or an Add Controller item one
    # UIA search misses, is transient. The 5.0.0 retake of 2026-10-03 lost
    # Extended to the first and MIDI and VR to the second, and the guard
    # below then refused the whole run. Each try starts from a closed dialog
    # and a foreground window, and the slot list still has to grow.
    #
    # On 2026-10-23 the Keyboard + Mouse click was followed by a tree whose
    # elements all read empty, and the sidebar's Add Controller was gone
    # from it for every later try, the way run 8 of the 5.0.0 prep lost it
    # after the slots' reorder. Before a retry the tree is checked. A broken
    # one is logged, the slot the click may have made is let save, and a
    # fresh process brings a fresh tree. A slot that did land counts.
    # The count a retry compares against is read from a tree that answers:
    # one that has already broken reads zero slots, and any count after a
    # restart beats zero.
    if (-not (Get-SidebarList)) {
        Write-UiaState "before $TypeLabel"
        Wait-FileQuiet -Path $PadForgeXml -QuietMs 2200 | Out-Null
        Reset-PadForgeUia -ExePath $PadForgeExe | Out-Null
    }
    $startCount = Get-Count @(Find-AllSlots -Retries 1)
    for ($try = 1; $try -le 3; $try++) {
        if ($try -gt 1) {
            Write-Host "  retrying $TypeLabel (try $try of 3)" -ForegroundColor Yellow
            [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
            Start-Sleep -Milliseconds 800
            if (-not (Get-SidebarList)) {
                Write-UiaState "before retry $try of $TypeLabel"
                Wait-FileQuiet -Path $PadForgeXml -QuietMs 2200 | Out-Null
                if (Reset-PadForgeUia -ExePath $PadForgeExe) {
                    if ((Get-Count @(Find-AllSlots -Retries 1)) -gt $startCount) {
                        Write-Host "  the $TypeLabel slot was made before the tree broke" -ForegroundColor Yellow
                        return $true
                    }
                }
            }
        }
        [Win32]::ForceFG($script:hwnd)
        Start-Sleep -Milliseconds 200
        $r = @(Add-SlotViaDialogOnce -TypeBtnAid $TypeBtnAid -TypeLabel $TypeLabel)[-1]
        if ($r -eq $true) { return $true }
        if ($r -eq "disabled") { return $false }
    }
    return $false
}

# What UI Automation reads of PadForge's window, for a log line when a tree
# stops answering: the window itself, each child's type, name and id, and
# the exception a read throws.
function Write-UiaState {
    param([string]$When)
    Write-Host "  UIA state $When :" -ForegroundColor Yellow
    try {
        $wc = $script:uiaWin.Current
        Write-Host ("    window '{0}' class '{1}' enabled {2} pid {3}" -f $wc.Name, $wc.ClassName, $wc.IsEnabled, $wc.ProcessId)
    } catch { Write-Host "    window read threw $($_.Exception.GetType().Name): $($_.Exception.Message)" }
    try {
        $kids = $script:uiaWin.FindAll($TC, [System.Windows.Automation.Condition]::TrueCondition)
        Write-Host "    $($kids.Count) children"
        foreach ($k in $kids) {
            try { $kc = $k.Current; Write-Host ("    - {0} '{1}' #{2} [{3}]" -f $kc.ControlType.ProgrammaticName, $kc.Name, $kc.AutomationId, $kc.ClassName) }
            catch { Write-Host "    - read threw $($_.Exception.GetType().Name): $($_.Exception.Message)" }
        }
    } catch { Write-Host "    children threw $($_.Exception.GetType().Name): $($_.Exception.Message)" }
    try {
        $fresh = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        $nav = $fresh.FindFirst([System.Windows.Automation.TreeScope]::Children, (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "NavigationItems")))
        Write-Host "    a fresh root finds NavigationItems: $([bool]$nav)"
    } catch { Write-Host "    a fresh root threw $($_.Exception.GetType().Name): $($_.Exception.Message)" }
    # The process object holds a handle from the moment it was found
    # (Wait-PadForgeReady), so an exit leaves its code to read.
    try {
        if ($script:proc.HasExited) {
            Write-Host ("    PadForge pid {0} EXITED at {1:HH:mm:ss.fff}, exit code {2} (0x{2:X8})" -f $script:proc.Id, $script:proc.ExitTime, $script:proc.ExitCode) -ForegroundColor Red
        } else {
            Write-Host "    PadForge pid $($script:proc.Id) is running, responding $($script:proc.Responding)"
        }
    } catch { Write-Host "    the process could not be read: $($_.Exception.Message)" }
}

# Add a Controller is drawn inside PadForge's window (#574), over the page
# area. It is looked for among the window's children first, as the message
# line is, and anywhere under the window after that, and waited for, since it
# reaches the UI Automation tree a moment after the click that opens it. A
# tile is then looked up inside it, never over the page under it.
function Find-AddControllerDialog {
    param([int]$TimeoutMs = 3000)
    $cond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "AddControllerDialog")
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    do {
        try {
            $found = $script:uiaWin.FindFirst([System.Windows.Automation.TreeScope]::Children, $cond)
            if (-not $found) { $found = $script:uiaWin.FindFirst($TD, $cond) }
            if ($found) { return $found }
        } catch { }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50
    } while ($sw.ElapsedMilliseconds -lt $TimeoutMs)
    return $null
}

# A part of Add a Controller by its AutomationId, or $null.
function Find-InAddController {
    param($Dialog, [string]$Aid)
    if (-not $Dialog) { return $null }
    try {
        return $Dialog.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Aid)))
    } catch { return $null }
}

function Add-SlotViaDialogOnce {
    param([string]$TypeBtnAid, [string]$TypeLabel)
    # Click "Add Controller" in sidebar
    $addNav = Find-SidebarEntry "Add Controller"
    if (-not $addNav) { $addNav = Find-UIARetry -Name "Add Controller" }
    if (-not $addNav) { Write-Host "  !! Add Controller nav not found" -ForegroundColor Red; return $false }
    # Out-Null, and it is load-bearing. An uncaptured Click-El return joins
    # this function's OUTPUT, so "return $false" comes back as a two-element
    # array and `if ($ok)` reads TRUE. That is how a gated MIDI/VR button
    # logged "NO NEW SLOT appeared" and "Created MIDI" one line apart, and
    # how the abort guard written for exactly this case never fired.
    Click-El $addNav -Label "Add Controller" -Delay 600 | Out-Null
    $dialog = Find-AddControllerDialog
    if (-not $dialog) {
        Write-Host "  !! Add a Controller did not open" -ForegroundColor Red
        [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
        Start-Sleep -Milliseconds 300
        return $false
    }
    # Driven By picks a connected pad by default. The staged slots take no
    # device here: the Devices page's toggles assign them later, and one
    # assigned now would be unassigned by them.
    $later = Find-InAddController $dialog "AddController_ChooseLater"
    if ($later) { Select-El $later -Label "Choose Later" -Delay 200 | Out-Null }
    # Find and click the type tile
    $typeBtn = Find-InAddController $dialog $TypeBtnAid
    if (-not $typeBtn) {
        Write-Host "  !! Type tile '$TypeBtnAid' not found in Add a Controller" -ForegroundColor Red
        [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
        Start-Sleep -Milliseconds 300
        return $false
    }
    # A DISABLED tile is found, clicks, and does nothing. The VR tile
    # reports itself unavailable when SteamVR is absent, and on 2026-08-19
    # this function returned $true for that click, the caller printed
    # "Created VR", and the ENTIRE screenshot set shipped with six slots
    # in the always-visible left rail instead of seven. Report it here.
    try {
        if (-not $typeBtn.Current.IsEnabled) {
            Write-Host "  !! Type tile '$TypeBtnAid' is DISABLED (prerequisite missing)" -ForegroundColor Red
            [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
            Start-Sleep -Milliseconds 300
            return "disabled"
        }
    } catch {}
    $before = Get-Count @(Find-AllSlots -Retries 1)
    Click-El $typeBtn -Label $TypeLabel -Delay 1500 | Out-Null
    # VERIFY, never assume. The click is not the creation: poll until the
    # slot list actually grows.
    for ($w = 0; $w -lt 10; $w++) {
        if ((Get-Count @(Find-AllSlots -Retries 1)) -gt $before) { return $true }
        Start-Sleep -Milliseconds 400
    }
    Write-Host "  !! '$TypeLabel' click landed but NO NEW SLOT appeared (was $before)" -ForegroundColor Red
    [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
    Start-Sleep -Milliseconds 300
    return $false
}

# STAGING, not capture: tail mode needs the slots created and the
# devices assigned, or it lands on an empty Home. Gating this on
# -not $SkipToTail meant a tail run injected the synthetic devices and
# then created NO virtual controllers, so every card index was out of
# range and nothing could be photographed.
if ($script:doSetup) {
# Delete all existing slots to ensure a clean start
Write-Host "  Removing any existing slots..."
for ($delPass = 0; $delPass -lt 16; $delPass++) {
    $existingSlots = @(Find-AllSlots)
    if ((Get-Count $existingSlots) -eq 0) { break }
    # Select the first slot
    Select-El $existingSlots[0] -Label "Select for delete" -Delay 500
    # The slot card's own X, found by its AutomationId inside the card. A
    # name match over the controller page clicked whatever button came first
    # once every button there is named from its tooltip.
    $delBtn = $existingSlots[0].FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "Nav_DeleteSlot")))
    if ($delBtn) {
        Click-El $delBtn -Label "Delete slot" -Delay 800
    } else {
        Write-Host "  !! No delete button found, breaking" -ForegroundColor Red
        break
    }
}
$remainingSlots = @(Find-AllSlots)
Write-Host "  Slots remaining after cleanup: $(Get-Count $remainingSlots)"

# Create one slot of EVERY VirtualControllerType. SlotNumber and dashboard-card
# order follow VirtualControllerGroups.InOrder regardless of creation order:
# Xbox 1, PlayStation 2, Nintendo 3, Extended 4, KBM 5, MIDI 6, VR 7.
# AutomationIds AddXbox360Btn / AddDS4Btn are kept verbatim from v2 for stable
# automation hookup, and Add a Controller's tiles keep them (#574). 4.1.0
# renamed the Extended button's id to AddRawBtn and added the Nintendo type
# (virtual Switch Pro, #246); 4.2.0 added VR (#49).
$slotTypes = @(
    @{ Aid = "AddXbox360Btn"; Label = "Xbox" },
    @{ Aid = "AddDS4Btn"; Label = "PlayStation" },
    @{ Aid = "AddNintendoBtn"; Label = "Nintendo" },
    @{ Aid = "AddKeyboardMouseBtn"; Label = "Keyboard+Mouse" },
    @{ Aid = "AddRawBtn"; Label = "Extended" },
    @{ Aid = "AddMidiBtn"; Label = "MIDI" },
    # VR (#49, 4.2.0) completes the set: every VirtualControllerType the
    # dialog can create is represented here. The dialog's tile DISABLES
    # itself when SteamVR is absent (HMaestroVRController.IsAvailable), so
    # the capture machine MUST carry the Steam-free SteamVR runtime. This
    # is not optional and it is not a machine-specific nicety: the slot
    # rail is visible in EVERY screenshot the harness takes, so a missing
    # type makes the whole set wrong, not one image.
    @{ Aid = "AddVrBtn"; Label = "VR" }
)
$failedTypes = @()
foreach ($st in $slotTypes) {
    Write-Host "  Creating $($st.Label) slot..."
    # Take the LAST emitted value, never the whole stream: a helper that
    # leaks one uncaptured return turns this boolean into an array, and an
    # array is always truthy. Belt to the Out-Null braces inside.
    $ok = @(Add-SlotViaDialog -TypeBtnAid $st.Aid -TypeLabel $st.Label)[-1] -eq $true
    if ($ok) { Write-Host ("  Created {0} at {1:N1} s" -f $st.Label, $script:RunClock.Elapsed.TotalSeconds) -ForegroundColor Green }
    else { $failedTypes += $st.Label }
    Start-Sleep -Milliseconds 500
}
if ($failedTypes.Count -gt 0) {
    # ABORT, loudly. Continuing produces a full set of screenshots that all
    # carry a wrong slot rail, which is worse than no screenshots: the run
    # LOOKS successful and every image ships a missing controller type.
    # 2026-08-19 shipped exactly that with VR absent, twice.
    Write-Host ""
    Write-Host "!! SLOT TYPES FAILED TO CREATE: $($failedTypes -join ', ')" -ForegroundColor Red
    Write-Host "!! The slot rail appears in EVERY screenshot, so the whole set" -ForegroundColor Red
    Write-Host "!! would be wrong. Refusing to capture." -ForegroundColor Red
    if ($failedTypes -contains "VR") {
        Write-Host "!! VR needs the Steam-free SteamVR runtime:" -ForegroundColor Yellow
        Write-Host "!!   C:\SteamVR\bin\win64\vrpathreg.exe present, and" -ForegroundColor Yellow
        Write-Host "!!   HKLM\SOFTWARE\HIDMaestro\SteamVRPath naming that dir." -ForegroundColor Yellow
        Write-Host "!!   Settings > SteamVR installs it (steamcmd, app 250820)." -ForegroundColor Yellow
    }
    # NO EXEMPTION, INCLUDING -Only. A short rail is a screenshot OMISSION,
    # and an omission is never allowed to ship. An earlier version of this
    # let a scoped run continue with a warning, on the theory that the
    # operator had named the shots and could judge the rail themselves.
    # That reasoning is wrong: the rail is in every image, so a scoped run
    # produces images that silently disagree with the rest of the set, and
    # "I checked" is not a property the next person inherits. Install the
    # missing prerequisite and run again.
    throw "Slot type creation failed: $($failedTypes -join ', ')"
}

# Wait for type-group reorder to fully settle before querying slots
Write-Host "  Waiting 3s for type-group reorder to settle..."
Start-Sleep -Milliseconds 3000

# Verify slots appeared. The UIA tree can go stale right after the
# type-group reorder: run 8 of the 5.0.0 prep logged "Operation is not
# valid due to the current state of the object" from the window's
# FindFirst, then every lookup came back empty, Nav 'Devices' included, and
# the run refused every shot after it. A fresh process gets a fresh tree,
# and the slots are on disk by now (this wait outlasts the 2 s autosave).
$slots = @(Find-AllSlots)
Write-Host "  Slots after creation: $(Get-Count $slots)"
if ((Get-Count $slots) -ne $slotTypes.Count) {
    Write-Host "  !! expected $($slotTypes.Count) slots, refreshing the UIA tree" -ForegroundColor Yellow
    if (Reset-PadForgeUia -ExePath $PadForgeExe) {
        $slots = @(Find-AllSlots)
        Write-Host "  Slots after the refresh: $(Get-Count $slots)"
    }
    if ((Get-Count $slots) -ne $slotTypes.Count) {
        throw "Expected $($slotTypes.Count) slots after creation, found $(Get-Count $slots)"
    }
}
$script:ExpectedSlots = $slotTypes.Count

# ----------------------------------------------------------------------
# Assign a DualSense to the Xbox + PlayStation slots so their PadPages
# expose the conditional tabs:
#   - Force Feedback group is gated on a gamepad-class device being assigned
#   - Adaptive Triggers + Lighting groups are gated on a DualSense (or
#     DualSense Edge) device being assigned, per PadPage.xaml.cs:255-283
# Without this step those tabs stay Visibility=Collapsed and capture
# can't reach them.
# ----------------------------------------------------------------------
Write-Host ""
Write-Host "--- Assign DualSense to Xbox + PlayStation slots ---" -ForegroundColor Yellow
Nav "Devices"; Start-Sleep -Milliseconds 1500
}

# UIA's FindAll throws a transient "Unrecognized error" COM fault under load,
# and an unguarded call is TERMINATING: it killed a targeted run outright
# (2026-08-19) after the staging pass had already created the slots. Same
# family as the Get-Count trap above, one layer out: the call itself rather
# than what it returns. Retry, then hand back an empty result so the caller
# degrades instead of the run dying.
function Find-AllSafe {
    param($Element, $Condition, [int]$Retries = 4, [int]$DelayMs = 400)
    for ($i = 0; $i -lt $Retries; $i++) {
        try { return $Element.FindAll($TD, $Condition) }
        catch {
            if ($i -eq $Retries - 1) {
                Write-Host "  !! FindAll failed $Retries times: $($_.Exception.Message)" -ForegroundColor Yellow
                return @()
            }
            Start-Sleep -Milliseconds $DelayMs
        }
    }
    return @()
}

function Reset-DeviceFilters {
    # The Devices page (#574) shows its lists through the Show segments and
    # the search box, and a filter a recipe left set hides rows from the next
    # find. Each find starts from All and an empty search: the All segment
    # takes SelectionItemPattern.Select(), and the box is emptied through
    # ValuePattern, as the Workshop search is filled.
    $done = $true
    $all = Find-UIA -Aid "Devices_Filter_All"
    try { $all.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() } catch { $done = $false }
    $search = Find-UIA -Aid "Devices_Search"
    try { $search.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("") } catch { $done = $false }
    Start-Sleep -Milliseconds 300
    return $done
}

# Puts the device list back at its top through its own scroll pattern, for
# the page's own frames: a pick brings its row into view and leaves the
# list there, and the 6.0.0 run's devices frame opened on the list's end.
# Set-DeviceListAt 100.0 puts it at its end, for the Hidden fold's frame.
function Set-DeviceListAt {
    param([double]$Percent)
    $list = Find-UIA -Aid "Devices_ListScroll"
    if (-not $list) { return }
    try {
        $sp = $list.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if ($sp.Current.VerticallyScrollable) {
            $sp.SetScrollPercent([System.Windows.Automation.ScrollPattern]::NoScroll, $Percent)
            Start-Sleep -Milliseconds 300
        }
    } catch { }
}
function Set-DeviceListTop { Set-DeviceListAt 0.0 }

# The Devices page folds the devices PadForge remembers into a line under
# the connected rows (#574). A row in a closed fold has no place on screen,
# so a find opens it first. A recipe closes it after its shots: a fold's
# state is saved in the staged settings file's OpenCards, so one left open
# would show in every later Devices frame.
function Set-DeviceFolds {
    param([bool]$Open)
    foreach ($aid in @("Devices_Fold_NotConnected")) {
        $fold = Find-UIA -Aid $aid
        if (-not $fold) { continue }
        try {
            $pattern = $fold.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($Open) { $pattern.Expand() } else { $pattern.Collapse() }
        } catch {}
    }
    Start-Sleep -Milliseconds 300
}
function Open-DeviceFolds { Set-DeviceFolds -Open $true }
function Close-DeviceFolds { Set-DeviceFolds -Open $false }

# A device in SDL's gamepad layout shows its sticks, triggers and held
# buttons, and its full readout of every axis, button, hat and motion sensor
# opens under the Test Inputs card's More (#574). A shot meant to show the
# readout opens it before Cap and closes it after, as the folds are closed.
$script:DeviceReadoutShots = @("devices-dualsense", "devices-move")
function Set-TestInputsMore {
    param([bool]$Open)
    $more = Find-UIA -Aid "Devices_More_TestInputs"
    if (-not $more) { return $false }
    try {
        $pattern = $more.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        if ($Open) { $pattern.Expand() } else { $pattern.Collapse() }
        Start-Sleep -Milliseconds 400
        return $true
    } catch { return $false }
}

# Cap for a Devices frame: the readout open for the shots that show it.
# A Devices shot of the picked device. A readout shot opens the Test Inputs
# card's More row first. A shot with a row in $script:DevicePanelAnchors is
# framed there: the device's panel is brought, through its own scroll
# pattern, to where the named text stands near its top. The 6.0.0 run took
# devices-power and devices-move at the panel's top, where the Settings
# card's rows and the readout lay under the frame. The panel goes back to
# its top after the frame.
# The MIDI keyboard's two frames start at its Test Inputs card too: at the
# panel's top the CC Outputs bars lay under the frame in the 6.1.0 run.
$script:DevicePanelAnchors = @{
    "devices-power" = "Settings"
    "devices-sdl-mapping" = "SDL Mapping"
    "devices-move"  = "Test Inputs"
    "midi-input"    = "Test Inputs"
    "midi-input-mode-devices-page" = "Test Inputs"
}
function Set-DevicePanelScroll {
    param([string]$Anchor)
    $page = Find-UIA -Aid "DevicesPageView"
    $panel = if ($page) { Find-UIA -Parent $page -Aid "Devices_PanelScroll" } else { $null }
    if (-not $panel) { Write-Host "  !! the Devices page has no panel to scroll (Devices_PanelScroll)" -ForegroundColor Yellow; return $false }
    try {
        $sp = $panel.GetCurrentPattern([System.Windows.Automation.ScrollPattern]::Pattern)
        if (-not $sp.Current.VerticallyScrollable) { return $true }
        $noScroll = [System.Windows.Automation.ScrollPattern]::NoScroll
        if (-not $Anchor) { $sp.SetScrollPercent($noScroll, 0.0); Start-Sleep -Milliseconds 300; return $true }
        $head = Find-UIA -Parent $panel -Name $Anchor -CT ([System.Windows.Automation.ControlType]::Text)
        $pr = Get-Rect $panel
        $hr = Get-Rect $head
        if ($null -eq $pr -or $null -eq $hr) { Write-Host "  !! the panel shows no '$Anchor'" -ForegroundColor Yellow; return $false }
        $view = $sp.Current.VerticalViewSize
        if ($view -le 0 -or $view -ge 100) { return $true }
        $range = ($pr.Height * 100.0 / $view) - $pr.Height
        $cur = [math]::Max(0.0, $sp.Current.VerticalScrollPercent) / 100.0 * $range
        $want = ($cur + $hr.Y - ($pr.Y + 24)) / $range * 100.0
        $sp.SetScrollPercent($noScroll, [math]::Max(0.0, [math]::Min(100.0, $want)))
        Start-Sleep -Milliseconds 400
        return $true
    } catch {
        Write-Host "  !! the device's panel would not scroll ($($_.Exception.Message))" -ForegroundColor Yellow
        return $false
    }
}
function Cap-Device {
    param([string]$Shot)
    if (-not (Want $Shot)) { Cap $Shot; return }
    $readout = $Shot -in $script:DeviceReadoutShots
    if ($readout) { Set-TestInputsMore -Open $true | Out-Null }
    $anchored = $script:DevicePanelAnchors.ContainsKey($Shot)
    if ($anchored -and -not (Set-DevicePanelScroll -Anchor $script:DevicePanelAnchors[$Shot])) {
        Refuse-Shots @($Shot) "the device's panel did not come to its $($script:DevicePanelAnchors[$Shot]) card"
    } else {
        Cap $Shot
    }
    if ($anchored) { Set-DevicePanelScroll | Out-Null }
    if ($readout) { Set-TestInputsMore -Open $false | Out-Null }
}

function Get-DeviceListTop {
    # The top of the device list's own scroll viewer (Devices_ListScroll).
    # The page's title and filter row stay put above it (#574), and a row
    # whose rect starts above this line lies under them, where a click lands
    # on the filter row. A constant stands in when the viewer cannot be read.
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $r = Get-Rect (Find-UIA -Aid "Devices_ListScroll")
    if ($null -ne $r) { return [int]$r.Y }
    return [int]($wr.Top + 230)
}

# The list rows and buttons the device recipes find, and the picker they
# use. Both stand above Assign-DeviceToSlot, which the staging block calls:
# PowerShell resolves a function, and a variable a function reads, from what
# has already executed, not from the whole file.

$li36 = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::ListItem)
$btn36 = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)

function Select-DeviceByName36 {
    param([string]$NamePart)
    # All, an empty search and the fold open, so every row has its place
    # on screen (#574). The recipe closes the fold after its shots.
    Reset-DeviceFilters | Out-Null
    Open-DeviceFolds
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $midY  = [int](($wr.Top + $wr.Bottom) / 2)
    # Wheel at the card list's OWN center-x, read from any realized row, NOT at
    # a fixed Left+400. Assign-DeviceToSlot fixed exactly this in 4.1.0 ("the
    # old fixed Left+400 landed outside its scroll viewer, so every
    # below-the-fold device went unreachable") and this twin kept the broken
    # constant, so the wheel spun over the page instead of the list. On a
    # 35-device machine the search never realized anything past the H rows and
    # devices-move silently went stale: the run reported "not found after
    # scroll" while printing a diagnostic full of rows from the top of a list
    # it had never moved.
    $listX = [int]($wr.Left + 400)
    foreach ($it0 in (Find-AllSafe $script:uiaWin $li36)) {
        $r0 = Get-Rect $it0
        if ($null -ne $r0 -and $r0.Width -gt 0) { $listX = [int]($r0.X + $r0.Width / 2); break }
    }
    # Scroll the card list to the top first so a top-of-list target (e.g. the
    # "All Consumer Controls (Merged)" row) is realized even if a prior capture
    # left the list scrolled down. Then step down searching each realized page.
    [Win32]::ForceFG($script:hwnd)
    # Forty, not eight: eight wheel steps no longer reach the top of a list
    # left at its bottom once the owner's cache passed 40 devices.
    for ($u = 0; $u -lt 40; $u++) { [Win32]::ScrollAt($listX, $midY, 3); Start-Sleep -Milliseconds 40 }
    Start-Sleep -Milliseconds 300
    # Match the card's NAME first, then its child text. A device card shows the
    # product name on line one and its TYPE on line two, and the consumer
    # devices on this machine are named "USB Receiver" with CONSUMER CONTROL
    # only on the type line. A name-only match therefore could never find them,
    # which is why devices-consumer sat stale while two such devices were
    # enumerated three rows apart.
    $txtCond36 = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    # Only ever click a row that is actually ON SCREEN. A virtualized list hands
    # back rects for rows far below the fold, and clicking one lands nowhere:
    # the 19:27 run clicked "All Consumer Controls (Merged)" at y=2275 on a
    # 1550-tall window, the selection never moved, and devices-consumer shipped
    # showing whatever had been selected before. Same rule the assignment path
    # already uses: in view, click. Out of view, scroll toward it and re-find.
    $listTop36 = Get-DeviceListTop
    # 100, not 40: the list's viewport ended about 102 px above the window's
    # bottom, over the "Drag a device onto a sidebar controller card" hint
    # and the status bar PadForge had then. The status bar is gone since
    # PadForge 6 and the margin stays, the safe side. Run 6 of the 5.0.0
    # capture clicked the Razer row at y=1435 of 1550, inside the window but
    # under the viewport's clip, the selection stayed on the Head Tracker,
    # and devices-analog-keyboard photographed that instead.
    $winBot36 = $wr.Bottom - 100
    $inView36 = {
        param($el)
        $r = Get-Rect $el
        if ($null -eq $r) { return $false }
        return ($r.Y -ge $listTop36 -and ($r.Y + $r.Height) -le $winBot36)
    }
    # A row that matches by NAME but sits below the fold is not a miss, it is a
    # scroll. The wheel-scroll below moves the page, not this virtualized card
    # list: 16 steps of it left every row at the same y, so "NFC Reader" stayed
    # parked at y=1477 against a 1499 cutoff and reported "not found after
    # scroll" while sitting on screen the whole time. ScrollItemPattern is what
    # the assignment path already uses for exactly this, so ask the list to
    # bring the row up before deciding anything.
    $scrollIntoView36 = {
        param($el)
        try {
            $el.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView()
            Start-Sleep -Milliseconds 400
            return $true
        } catch { return $false }
    }
    # The row's own patterns first (PadForge 6): every row of the list is
    # in the tree with the folds open, so the row is found by its name, or
    # by its type line, brought into the list's view and selected, with the
    # pointer left parked. The click path below needs the row inside a
    # viewport this script can only estimate, and the estimate left out the
    # list's last rows: the list brings a row up to its lower edge, which
    # lies under the estimate's, so Xbox Series X GIP, Balance Board, MIDI
    # Keyboard, NFC Reader and Razer Huntsman V3 Pro were "not found after
    # scroll" in the 6.0.0 run while each sat on screen.
    $picked36 = $null
    foreach ($it in (Find-AllSafe $script:uiaWin $li36)) {
        $nm = ""
        try { $nm = "$($it.Current.Name)" } catch { continue }
        if ($nm -like "*$NamePart*") { $picked36 = $it; break }
    }
    if (-not $picked36) {
        foreach ($it in (Find-AllSafe $script:uiaWin $li36)) {
            $hit = $false
            try { foreach ($t in (Find-AllSafe $it $txtCond36 -Retries 1)) { if ($t.Current.Name -like "*$NamePart*") { $hit = $true; break } } } catch { }
            if ($hit) { $picked36 = $it; break }
        }
    }
    if ($picked36) {
        try {
            & $scrollIntoView36 $picked36 | Out-Null
            $sel36 = $picked36.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern)
            $sel36.Select()
            Start-Sleep -Milliseconds 900
            if ($sel36.Current.IsSelected) {
                & $scrollIntoView36 $picked36 | Out-Null
                Write-Host "  Device '$NamePart' selected (SelectionItemPattern): $($picked36.Current.Name)"
                return $true
            }
            Write-Host "  .. device '$NamePart' did not select by pattern, clicking" -ForegroundColor DarkGray
        } catch {
            Write-Host "  .. device '$NamePart' offers no selection ($($_.Exception.Message)), clicking" -ForegroundColor DarkGray
        }
    }
    # 60, matching the sibling: a 60-row list walked end to end. Sixteen
    # pages of a 35-device list did not reach the bottom once the owner's
    # own cached rows were merged in, and 24 no longer did at 43.
    for ($try = 0; $try -lt 60; $try++) {
        $items = @(Find-AllSafe $script:uiaWin $li36)
        # Re-read the list's center-x each pass: the first pass may have run
        # before any row was realized.
        foreach ($it0 in $items) {
            $r0 = Get-Rect $it0
            if ($null -ne $r0 -and $r0.Width -gt 0) { $listX = [int]($r0.X + $r0.Width / 2); break }
        }
        foreach ($it in $items) {
            if (($it.Current.Name -like "*$NamePart*") -and -not (& $inView36 $it)) {
                & $scrollIntoView36 $it | Out-Null
            }
        }
        $items = @(Find-AllSafe $script:uiaWin $li36)
        foreach ($it in $items) {
            if (($it.Current.Name -like "*$NamePart*") -and (& $inView36 $it)) {
                Click-El $it -Label "Device '$NamePart'" -Delay 900 | Out-Null
                return $true
            }
        }
        foreach ($it in $items) {
            $hit = $false
            foreach ($t in (Find-AllSafe $it $txtCond36 -Retries 1)) {
                if ($t.Current.Name -like "*$NamePart*") { $hit = $true; break }
            }
            if ($hit -and (& $inView36 $it)) {
                Click-El $it -Label "Device '$NamePart' (matched on type line)" -Delay 900 | Out-Null
                return $true
            }
        }
        [Win32]::ForceFG($script:hwnd); [Win32]::ScrollAt($listX, $midY, -3); Start-Sleep -Milliseconds 350
    }
    Write-Host "  !! device '$NamePart' not found after scroll" -ForegroundColor Yellow
    Write-Host "  Diagnostic: realized device rows at the end of the search:" -ForegroundColor Yellow
    foreach ($it in (Find-AllSafe $script:uiaWin $li36)) {
        $rr = Get-Rect $it
        $yy = if ($null -eq $rr) { "no-rect" } else { "y=$($rr.Y)" }
        Write-Host "    [$($it.Current.Name)] $yy"
    }
    return $false
}

# A lit chip beside Used By asks before it takes its device off, so this
# presses the question's own button. The question is looked up in PadForge's
# windows by handle, since the root's scan never lists these dialogs, and its
# button is invoked, which needs neither the pointer nor the foreground.
function Answer-UnassignQuestion {
    param([string]$Label, [int]$Retries = 20, [int]$DelayMs = 200)
    $action = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "ActionButton")
    for ($i = 0; $i -lt $Retries; $i++) {
        foreach ($h in [Win32]::WindowsForPid([uint32]$script:proc.Id)) {
            if ([IntPtr]$h -eq [IntPtr]$script:hwnd -or -not [Win32]::IsWindowVisible($h)) { continue }
            try {
                $btn = [System.Windows.Automation.AutomationElement]::FromHandle($h).FindFirst($TD, $action)
                if (-not $btn) { continue }
                $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                Start-Sleep -Milliseconds 700
                return $true
            } catch {}
        }
        Start-Sleep -Milliseconds $DelayMs
    }
    Write-Host "  !! the question over taking $Label off did not come up" -ForegroundColor Red
    return $false
}

function Assign-DeviceToSlot {
    param([string]$DeviceNamePart, [string]$SlotNumberLabel, [switch]$Unassign, [switch]$Reassert)
    # The device is picked as every Devices recipe picks one, and the chips
    # under Used By in its panel act on the device the page has picked
    # (#574), so the pick is checked before a chip is touched. The folds the
    # find opened are closed on every way out.
    try {
        if (-not (Select-DeviceByName36 $DeviceNamePart)) {
            Write-Host "  !! Device matching '$DeviceNamePart' not found" -ForegroundColor Yellow
            return $false
        }
        $liCond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::ListItem)
        $isSelected = $false
        foreach ($it in (Find-AllSafe $script:uiaWin $liCond)) {
            try {
                if ($it.Current.Name -notlike "*$DeviceNamePart*") { continue }
                if ($it.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected) { $isSelected = $true; break }
            } catch {}
        }
        if (-not $isSelected) {
            Write-Host "  !! '$DeviceNamePart' is not the selected device, so its chips are not touched" -ForegroundColor Red
            return $false
        }
        # Each chip carries Devices_UsedBy_<n>, n its slot's place among the
        # created slots, so it is found by that id under the page, where the
        # sidebar's power switches cannot match. The panel can realize its
        # chips a beat after the pick, so a miss looks again after a wait.
        $page = Find-UIA -Aid "DevicesPageView"
        $btn = $null
        for ($tenum = 0; $tenum -lt 3 -and -not $btn; $tenum++) {
            if ($tenum -gt 0) { Start-Sleep -Milliseconds 1500 }
            if ($page) { $btn = Find-UIA -Parent $page -Aid ("Devices_UsedBy_" + $SlotNumberLabel) }
        }
        if (-not $btn) {
            Write-Host "  !! Slot $SlotNumberLabel chip not found for $DeviceNamePart" -ForegroundColor Yellow
            return $false
        }
        # Reading ToggleState is fine; it's the Toggle() ACTION that's unreliable.
        # Assign: skip if already ON. Unassign: skip if already OFF. Otherwise the
        # single Click below flips it (assign turns on, unassign turns off).
        $isOn = $false
        try { $isOn = ($btn.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern).Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On) } catch {}
        if ($Unassign -and -not $isOn) {
            Write-Host "  Slot $SlotNumberLabel already unassigned from $DeviceNamePart"
            return $true
        }
        if (-not $Unassign -and $isOn -and -not $Reassert) {
            Write-Host "  Slot $SlotNumberLabel already assigned to $DeviceNamePart"
            return $true
        }
        # A chip reading ON only proves the SETTINGS say assigned. For an
        # injected dummy device it does NOT mean the device is live, because
        # what makes it live is ToggleSlotCommand, and that runs on Click. The
        # Xbox GIP dummy came pre-assigned, the shortcut above skipped the
        # click, the device never appeared in the pad page's device dropdown,
        # and pad-impulse-triggers plus pad-lighting-guide-led stayed stale
        # while the log cheerfully reported "already assigned". Re-assert by
        # clicking twice: off, then on. It ends in the same state, having
        # actually run the command.
        $reassertOff = ($Reassert -and $isOn -and -not $Unassign)
        # Bring the chip into view first, then use a real coordinate CLICK, not
        # TogglePattern.Toggle(). The chip's IsChecked is OneWay-bound to
        # IsAssigned and the actual assignment is done by ToggleSlotCommand,
        # which fires on Click. UIA Toggle() only flips IsChecked (immediately
        # overwritten by the OneWay binding) and never runs the command, so the
        # assignment silently no-ops -- which is exactly why every slot read
        # "No device mapped" on the dashboard.
        try { $btn.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView(); Start-Sleep -Milliseconds 300 } catch {}
        $verb = if ($Unassign) { "Unassigned" } else { "Assigned" }
        if ($reassertOff) {
            if ((Click-El $btn -Label "Slot $SlotNumberLabel chip OFF (re-assert $DeviceNamePart)" -Delay 900) -ne $true) {
                Write-Host "  !! the re-assert click did not land for $DeviceNamePart" -ForegroundColor Red
                return $false
            }
            if (-not (Answer-UnassignQuestion $DeviceNamePart)) { return $false }
        }
        if ((Click-El $btn -Label "Slot $SlotNumberLabel chip ($DeviceNamePart)" -Delay 900) -ne $true) {
            Write-Host "  !! the slot $SlotNumberLabel click did not land for $DeviceNamePart" -ForegroundColor Red
            return $false
        }
        if ($Unassign -and -not (Answer-UnassignQuestion $DeviceNamePart)) { return $false }
        Write-Host "  $verb $DeviceNamePart $(if ($Unassign) { 'from' } else { 'to' }) slot $SlotNumberLabel" -ForegroundColor Green
        return $true
    } finally {
        Close-DeviceFolds
    }
}

# STAGING, not capture: tail mode needs the slots created and the
# devices assigned, or it lands on an empty Home. Gating this on
# -not $SkipToTail meant a tail run injected the synthetic devices and
# then created NO virtual controllers, so every card index was out of
# range and nothing could be photographed.
#
# -Only skips this block. Slot-to-device assignment exists for the PAD pages,
# and every one of those is UI-driven: scroll the card list, realize the detail
# pane, hunt the toggle, click it twice. A request for three Devices-page and
# Settings-page images was spending minutes mapping a racing wheel and a merged
# mouse to slots that none of those images show. The devices themselves are
# already in the list from STEP 0's XML injection, which is all a Devices-page
# shot needs. A focused target that DOES need an assignment adds it beside its
# own recipe in the focused pass.
if ($script:doSetup -and ($Only.Count -eq 0 -or $StageAll)) {
# The full name: a bare "DualSense" also matches the web-controller lane's
# "DualSense Web Controller 1" rows, which sort ahead of the pad.
Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "DualSense Wireless Controller" -SlotNumberLabel "1") "assigning DualSense Wireless Controller to slot 1" | Out-Null
Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "DualSense Wireless Controller" -SlotNumberLabel "2") "assigning DualSense Wireless Controller to slot 2" | Out-Null
# Also put the Xbox Series X and the synthetic G29 wheel on the Xbox slot
# (SlotNumber 1), beside the DualSense. DualSense stays the default selection
# (alphabetically first), so the main Xbox-slot captures are unchanged; the
# Impulse-Triggers and Wheel captures at the end of that section switch the
# mapped-device dropdown to the Xbox pad / the wheel to surface their tabs.
# Best effort: Ensure-DeviceAssigned below writes this one, and that is checked.
Assign-DeviceToSlot -DeviceNamePart "Xbox Series X GIP" -SlotNumberLabel "1" -Reassert | Out-Null
Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "Logitech G29" -SlotNumberLabel "1") "assigning Logitech G29 to slot 1" | Out-Null
# Mouse on the KBM slot (SlotNumber 5) for the #200 Mouse gestures. The Mouse
# group gates on the SELECTED device being IsMouse (CapType == Mouse == 18); a KBM
# slot with no device assigned surfaces no Mouse group. "All Mice (Merged)" is a
# first-class UserDevice (CapType 18) in the cache, so assigning + selecting it
# shows the Mouse group, the same shape the Wheel group uses (assign G29, select it).
# Best effort: Ensure-DeviceAssigned below writes this one, and that is checked.
Assign-DeviceToSlot -DeviceNamePart "All Mice (Merged)" -SlotNumberLabel "5" | Out-Null
# WHEN THIS KEEPS FAILING, STOP DRIVING THE UI. A device assignment is
# nothing but `UserSetting.MapTo = slotIndex` in PadForge.xml: clone an
# existing <Setting>, override InstanceGuid / ProductGuid / MapTo, and
# append it under <UserSettings>. That skips the whole flaky chain (device
# card scroll, detail-pane realize, toggle enumeration) which stranded
# pad-pointer and wii-pointer-mode across four runs on 2026-07-30. It
# cannot live in STEP 0 as written, because the slots are created through
# the UI afterwards, so a targeted recapture script is the place for it.
#
# Assign the Wii Remote to the Extended slot so its Pointer / Gyro groups are
# reachable for the 3.6.0 Pointer group capture (issue #146). SlotNumber follows
# DevicesViewModel.RefreshSlotButtons, which walks slots in TYPE-GROUP order
# (VirtualControllerGroups.InOrder) to match the Home cards, NOT
# creation/PadIndex order. With one slot of each of the seven types that is
# SlotNumber 1=Xbox, 2=PlayStation, 3=Nintendo, 4=Extended, 5=KBM, 6=MIDI,
# 7=VR, so the Extended slot is SlotNumber 4. A KBM slot hides the capability
# groups: before the Nintendo type came in 4.1.0 the KBM slot was 4 and the
# Extended slot 3, and a Wii Remote on the KBM slot left the Pointer group
# unreachable.
# The Wii Remote's IR-camera capability is identity-derived (VID 0x057E + name),
# so the group is offered whether the placeholder device is online or not.
# Best effort: Ensure-DeviceAssigned below writes this one, and that is checked.
Assign-DeviceToSlot -DeviceNamePart "Wii Remote" -SlotNumberLabel "4" | Out-Null
# The 3 Wii source-picker devices are NOT assigned here. They must NOT ride the
# Xbox slot during STEP 3, or auto-map would combine every slot device into
# multi-source rows and busy the pad-mappings shot. The source-picker block in
# STEP 3b swaps them onto slot 1 ALONE (after the Xbox captures are done) so each
# gets a clean single-source grid.

# Give the Devices page time to write the assignment back to the VMs and
# for the PadPage's hasForceFeedback / hasAdaptiveTriggers / hasLightbar
# gating to flip on for the affected slots.
Start-Sleep -Milliseconds 2000

# The app saves 2 s after its last change, and Ensure-DeviceAssigned below
# kills it first thing, which would lose whatever was not saved yet: the
# assignments above and the mapping rows auto-map made for them. Wait until
# the clicked assignments are in the file and it has gone quiet.
Assert-Staged (Wait-SavedAssignments -LastClick (Get-Date) -Pairs @(
    @("DualSense Wireless Controller", 0), @("DualSense Wireless Controller", 1),
    @("Logitech G29", 0))) "saving the staged assignments" | Out-Null

# The Xbox GIP dummy is the one assignment the UI chain never lands, and two
# shots depend on it: the Impulse Triggers group gates on HasRumbleTriggers and
# the Guide Button LED card wants an Xbox pad selected. Write the mapping
# instead of clicking for it. This runs at a clean boundary, before any
# capture, so the restart costs nothing and the full multi-slot topology the
# rest of the gallery shows is untouched.
Assert-Staged (Ensure-DeviceAssigned -DeviceNamePart "Xbox Series X GIP" -PadIndex 0 -SlotType 0 `
    -XmlPath $PadForgeXml -ExePath $PadForgeExe) "writing the Xbox Series X GIP assignment" | Out-Null

# Same treatment for the mouse. The Mouse group gates on the SELECTED device
# being IsMouse, so pad-mouse-gestures needs "All Mice (Merged)" reachable in
# the KBM slot's device dropdown. The UI toggle assigned it and the dropdown
# still did not list it, exactly as with the Xbox GIP, and the shot has never
# been captured as a result.
#
# PAD INDEX IS CREATION ORDER, AND $slotTypes ABOVE CREATES KBM BEFORE
# EXTENDED: Xbox 0, PlayStation 1, Nintendo 2, KBM 3, Extended 4. The comment
# here said Extended 3 / KBM 4, which is the Home CARD order, and the
# number followed the comment: the 4.4.0 run wrote the mouse onto pad 4 and
# the Extended slot grew a Mouse group while the KBM slot had no mouse to
# select. The SlotType argument is meant to catch exactly this, and it did
# not fire, so do not lean on it. Read the creation list above.
Assert-Staged (Ensure-DeviceAssigned -DeviceNamePart "All Mice (Merged)" -PadIndex 3 -SlotType 4 `
    -XmlPath $PadForgeXml -ExePath $PadForgeExe) "writing the All Mice (Merged) assignment" | Out-Null

# The Wii Remote, by the same route and for the same reason. Its UI toggle
# reported "Assigned Wii Remote to slot 4" in the 4.4.0 run and wrote NO
# UserSetting row at all, so the Pointer group was unreachable on every slot
# and pad-pointer, wii-pointer-mode and pad-gyro-grip were all skipped. That
# is the fourth device to lose the card-scroll / detail-realize / toggle
# chain, and the answer has been the same every time: an assignment is one
# XML field, so write it. Extended is pad index 4 in creation order.
Assert-Staged (Ensure-DeviceAssigned -DeviceNamePart "Wii Remote" -PadIndex 4 -SlotType 2 `
    -XmlPath $PadForgeXml -ExePath $PadForgeExe) "writing the Wii Remote assignment" | Out-Null

# PlayStation is pad index 1 in creation order (Xbox 0, PlayStation 1).
# A focused run's PlayStation recipe seeds it for the audio shots, and the
# seed restarts the app, so -StageAll leaves it to that recipe.
if ($Only.Count -eq 0) {
    Seed-AudioDsp -DeviceGuid "bbbb2222-3333-4444-5555-666677778888" -DeviceNamePart "DualSense Wireless Controller" -PadIndex 1 `
        -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
}

# Macros, written AFTER the slots exist. STEP 0 clears SlotCreated to all-false
# and saves, and LoadMacros skips any macro whose slot is not created, so five
# macros injected in STEP 0 are discarded the moment the app reads that file.
# The slots are created through the UI afterwards, by which point the macros
# are already gone from memory and the next save writes <Macros /> back. That
# is why every macro shot came out as an empty pane while the injection step
# cheerfully logged success. Writing them here, with the topology already
# persisted, is the same state that loads them correctly by hand.
Ensure-MacrosLoaded -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null

# Keep what this staging built, so a later -Only run loads it directly. The
# app saves 2 s after its last change, so let it go quiet first.
#
# Only a staging that did all it asked is kept. A later -Only run loads the
# snapshot as staged and skips its own staging, so one saved after a failed
# step would put a slot short of a device, or a synthetic row with a real
# row's serial, under every targeted shot taken from it.
Start-Sleep -Seconds 3
if ($script:StagingFailed) {
    $earlier = if (Test-Path $script:SnapshotXml) { "The snapshot of an earlier staging stays as it was." } else { "There is none yet, so a targeted run builds its own." }
    Write-Host "  !! A staging step failed, so this staging is not saved as the snapshot for targeted runs. $earlier" -ForegroundColor Red
} else {
    Copy-Item $PadForgeXml $script:SnapshotXml -Force
    Write-Host "  Saved the staged settings for later targeted runs: $script:SnapshotXml"
}

# Web controller server is enabled via XML injection in Step 0. No UI click needed.
}

# Scroll the content pane down until $Anchor is inside the window, then stop
# with it comfortably in frame. Returns false rather than capturing a page
# that does not contain what the shot is named after.
function Scroll-ToAnchor {
    param([string]$Anchor, [int]$MaxSteps = 30, [int]$ClicksPerStep = 4)
    if (-not (Test-WheelSafe)) { return $false }
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $top = $wr.Top + 80
    $bot = $wr.Bottom - 80
    # The anchor is found once and its rectangle read at each step. A page
    # such as Settings holds every card from the start, and a search for a
    # title by name costs about 2 s there while the engine runs, where a
    # rectangle is one call. An anchor that reads no rectangle for six steps
    # running is looked up again, in case its element was rebuilt.
    $el = $null
    $blank = 0
    for ($i = 0; $i -le $MaxSteps; $i++) {
        if (-not $el -or $blank -ge 6) { $el = Find-UIA -Name $Anchor; $blank = 0 }
        if ($el) {
            $r = Get-Rect $el
            if ($null -eq $r) { $blank++ }
            elseif ($r.Y -ge $top -and ($r.Y + $r.Height) -le $bot) {
                Write-Host "  anchor '$Anchor' in view after $i step(s)"
                Start-Sleep -Milliseconds 500
                return $true
            }
        }
        ScrollContent -Clicks (-1 * $ClicksPerStep)
        Start-Sleep -Milliseconds 250
    }
    return $false
}

# Scroll until EVERY named anchor is inside the window at the same time.
# Scroll-ToAnchor answers "has this card reached the screen", which is the
# wrong question for a shot that frames two neighboring sections: stopping at
# the first anchor ships the pair with its second half below the fold. The
# 4.4.0 Dashboard put Lightbar Mirrors and Razer Sensa HD Haptics next to
# each other and one docs page showed both, so the gate has to be "all of
# them", and a run that cannot get there says so by name instead of
# photographing whatever it reached.
function Scroll-ToAnchors {
    param([string[]]$Anchors, [int]$MaxSteps = 40, [int]$ClicksPerStep = 3)
    if (-not (Test-WheelSafe)) { return $false }
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $top = $wr.Top + 80
    $bot = $wr.Bottom - 80
    $want = (Get-Count $Anchors)
    # Each anchor is found once, then read by rectangle, as Scroll-ToAnchor
    # does.
    $found = @{}
    for ($i = 0; $i -le $MaxSteps; $i++) {
        $seen = 0
        foreach ($a in $Anchors) {
            if (-not $found[$a]) { $found[$a] = Find-UIA -Name $a }
            $r = Get-Rect $found[$a]
            if ($null -ne $r -and $r.Y -ge $top -and ($r.Y + $r.Height) -le $bot) { $seen++ }
        }
        if ($seen -eq $want) {
            Write-Host "  all $want anchor(s) in view after $i step(s): $($Anchors -join ' + ')"
            Start-Sleep -Milliseconds 500
            return $true
        }
        ScrollContent -Clicks (-1 * $ClicksPerStep)
        Start-Sleep -Milliseconds 200
    }
    Write-Host "  !! never got all of [$($Anchors -join ', ')] into one frame" -ForegroundColor Red
    return $false
}

# The Updates card (#457). Its status line stays empty until a check has run,
# so the shot clicks Check Now and waits for GitHub's answer first. The frame
# must hold the whole card, from its title to the Check Now button. A check
# that never answers skips the shot rather than photographing "Checking".
$script:UpdateAnswers = @("PadForge * is up to date.", "PadForge * is available.",
    "Pre-release * is available.", "Could not check for updates: *",
    "GitHub is limiting requests from this network. Try again later.",
    "The newest version has no build for this PC’s processor yet.")
function Capture-UpdatesCard {
    if (-not (Want "settings-updates")) { return }
    if (-not (Open-SettingsGroup "General")) { Refuse-Shots @("settings-updates") "the General group did not open"; return }
    if (-not (Scroll-ToAnchors -Anchors @("Updates", "Check Now"))) {
        Refuse-Shots @("settings-updates") "the Updates card and its Check Now button did not come into view"
        return
    }
    $btn = Find-UIA -Name "Check Now" -CT ([System.Windows.Automation.ControlType]::Button)
    if (-not $btn) {
        Refuse-Shots @("settings-updates") "no Check Now button"
        return
    }
    Click-El $btn -Label "Check Now" -Delay 500 | Out-Null
    $textCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $answer = $null
    $sw = [Diagnostics.Stopwatch]::StartNew()
    while (-not $answer -and $sw.Elapsed.TotalSeconds -lt 30) {
        foreach ($t in (Find-AllSafe $script:uiaWin $textCond)) {
            try { $name = $t.Current.Name } catch { continue }
            if (@($script:UpdateAnswers | Where-Object { $name -like $_ }).Count -gt 0) { $answer = $name; break }
        }
        if (-not $answer) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 500 }
    }
    if (-not $answer) {
        Refuse-Shots @("settings-updates") "the update check never answered in 30 s"
        return
    }
    Write-Host "  update check answered: $answer"
    # The answer adds a line above the button, so frame the card again. Stop
    # on a card boundary, one wheel notch at a time from the top, with the
    # Window title just under the top edge: Window and the whole Updates
    # card then sit in the frame. The 6.1.0 run framed from the Appearance
    # title, and the theme gallery under it pushed Check Now out of the
    # frame. ScrollContent moves three notches per step, and stopping on
    # that grid cut the Language title in half at the top edge.
    ScrollContent -Clicks 90
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $cx = [int](($wr.Left + $wr.Right) / 2 + 100)
    $cy = [int](($wr.Top + $wr.Bottom) / 2)
    $textType = [System.Windows.Automation.ControlType]::Text
    for ($i = 0; $i -lt 60; $i++) {
        $a = Get-Rect (Find-UIA -Name "Window" -CT $textType)
        if ($null -eq $a -or $a.Y -le ($wr.Top + 150)) { break }
        [Win32]::ScrollAt($cx, $cy, -1)
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 150
    }
    Park-Pointer
    Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 500
    $a = Get-Rect (Find-UIA -Name "Window" -CT $textType)
    $b = Get-Rect (Find-UIA -Name "Check Now" -CT ([System.Windows.Automation.ControlType]::Button))
    $title = Get-Rect (Find-UIA -Name "Updates")
    if ($null -ne $a -and $a.Y -ge ($wr.Top + 90) -and $null -ne $title -and
        $null -ne $b -and ($b.Y + $b.Height) -le ($wr.Bottom - 80)) {
        Cap "settings-updates"
    } else {
        Write-Host "  !! the Window title at $a, Check Now at $b, in a window from $($wr.Top) to $($wr.Bottom)" -ForegroundColor Yellow
        Refuse-Shots @("settings-updates") "the Updates card never fit one frame"
    }
}

# Wheel over a chosen fraction of the window width instead of its center.
# WPF routes the wheel to whatever the pointer is over, and the Devices page
# is two independent scroll viewers while it is wide: the device list on the
# left, the selected device's panel of cards on the right (#574), the right
# 372 of the page, where 0.86 of the window's width lands. ScrollContent
# hovers the center, which is the LIST, so a control low in the panel's
# cards could never be reached by it no matter how many clicks were spent.
function ScrollPane {
    param([double]$XFraction = 0.86, [int]$Clicks = -6)
    if (-not (Test-WheelSafe)) { return }
    $sr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$sr) | Out-Null
    $cx = [int]($sr.Left + $XFraction * ($sr.Right - $sr.Left))
    $cy = [int](($sr.Top + $sr.Bottom) / 2)
    [Win32]::ForceFG($script:hwnd)
    [Win32]::MoveTo($cx, $cy)
    Start-Sleep -Milliseconds 300
    $step = if ($Clicks -lt 0) { -3 } else { 3 }
    $count = [math]::Abs([math]::Ceiling($Clicks / $step))
    for ($i = 0; $i -lt $count; $i++) {
        [Win32]::ScrollAt($cx, $cy, $step)
        Start-Sleep -Milliseconds 50
    }
    Park-Pointer
    Start-Sleep -Milliseconds 500
}

# Scroll-ToAnchor for a side pane. Same contract: the shot is taken only
# once the thing it is named after is on screen.
function Scroll-PaneToAnchor {
    param([string]$Anchor, [double]$XFraction = 0.86,
          [int]$MaxSteps = 25, [int]$ClicksPerStep = 3)
    if (-not (Test-WheelSafe)) { return $false }
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $top = $wr.Top + 80
    $bot = $wr.Bottom - 80
    for ($i = 0; $i -le $MaxSteps; $i++) {
        $r = Get-Rect (Find-UIA -Name $Anchor)
        if ($null -ne $r -and $r.Y -ge $top -and ($r.Y + $r.Height) -le $bot) {
            Write-Host "  pane anchor '$Anchor' in view after $i step(s)"
            Start-Sleep -Milliseconds 400
            return $true
        }
        ScrollPane -XFraction $XFraction -Clicks (-1 * $ClicksPerStep)
    }
    Write-Host "  !! pane anchor '$Anchor' never came into view" -ForegroundColor Red
    return $false
}

# The Menus part's shots, each off a menu picked in the Menus list by its
# name (the three menus are Write-SlotStructures'). pad-menus is the Combat
# Wheel's editor as it opens. menu-macro-cell opens the cell whose label is
# Quick Combo, the macro it runs, and frames the cells. menu-open-menu-cell
# does the same with the Abilities cell, whose action opens the Ability Bar
# (#630). menu-icon-packs opens the menu's More row and the Icon Packages card under it, frames the
# card, and folds both again so later frames show the editor as it opens.
# pad-menus-keyboard and pad-menus-hotbar are the other two styles' editors.
# Every scroll is the section's own scroll pattern.
function Capture-MenuShots {
    $wanted = @(@("pad-menus", "menu-macro-cell", "menu-open-menu-cell", "menu-icon-packs", "pad-menus-keyboard", "pad-menus-hotbar") | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    if (-not (Tab "Menus")) { Refuse-Shots $wanted "the Menus part did not open"; return }
    Dismiss-AssignBanner | Out-Null
    if (@(@("pad-menus", "menu-macro-cell", "menu-open-menu-cell", "menu-icon-packs") | Where-Object { Want $_ }).Count -gt 0) {
        if (Select-PadListItem -ListAid "MenuList" -Name "Combat Wheel") {
            Set-PadScroll "MacrosSectionScroll"
            if (Want "pad-menus") { Start-Sleep -Milliseconds 500; Cap "pad-menus" }
            if (Want "menu-macro-cell") {
                if ((Select-PadListItem -ListAid "CellsList" -Name "Quick Combo") -and (Show-PadAnchor "menu-macro-cell")) {
                    Start-Sleep -Milliseconds 600
                    Cap "menu-macro-cell"
                } else { Refuse-Shots @("menu-macro-cell") "the Quick Combo cell did not open" }
            }
            if (Want "menu-open-menu-cell") {
                if ((Select-PadListItem -ListAid "CellsList" -Name "Abilities") -and (Show-PadAnchor "menu-open-menu-cell")) {
                    Start-Sleep -Milliseconds 600
                    Cap "menu-open-menu-cell"
                } else { Refuse-Shots @("menu-open-menu-cell") "the Abilities cell did not open" }
            }
            if (Want "menu-icon-packs") {
                $folds = @()
                foreach ($aid in @("Pad_More_Menu", "IconPackagesFoldCard")) {
                    $pp = Find-UIA -Aid "PadPageView"
                    $fold = if ($pp) { Find-UIA -Parent $pp -Aid $aid } else { $null }
                    if (-not $fold) { break }
                    try {
                        $fold.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
                        $folds += $fold
                        Start-Sleep -Milliseconds 500
                    } catch { break }
                }
                if ($folds.Count -eq 2 -and (Show-PadAnchor "menu-icon-packs")) {
                    Start-Sleep -Milliseconds 600
                    Cap "menu-icon-packs"
                } else { Refuse-Shots @("menu-icon-packs") "the Icon Packages card did not open" }
                [array]::Reverse($folds)
                foreach ($fold in $folds) {
                    try { $fold.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() } catch { }
                }
                Start-Sleep -Milliseconds 400
            }
            Set-PadScroll "MacrosSectionScroll"
        } else {
            Refuse-Shots @("pad-menus", "menu-macro-cell", "menu-open-menu-cell", "menu-icon-packs") "the Menus list holds no Combat Wheel"
        }
    }
    foreach ($m in $script:MenuStyleShots) {
        if (-not (Want $m.Shot)) { continue }
        if (Select-PadListItem -ListAid "MenuList" -Name $m.Name) {
            Set-PadScroll "MacrosSectionScroll"
            Start-Sleep -Milliseconds 500
            Cap $m.Shot
        } else {
            Refuse-Shots @($m.Shot) "the Menus list holds no $($m.Name)"
        }
    }
}

# ==============================================================================
# 5.0.0 RECIPES. Each one is a function so the full pass and the focused pass
# run the same steps. A shot that misses is retaken with -Only instead of a
# whole run.
# ==============================================================================

# Scroll the content pane one wheel notch at a time until $Anchor sits within
# $TopPx of the window's top edge, so a section that runs long below its
# heading fills the frame instead of starting halfway down it. The Updates
# card's framing (Capture-UpdatesCard), made general. False when the anchor
# never reached the screen or scrolled off the top.
function Scroll-AnchorToTop {
    param([string]$Anchor, [int]$TopPx = 160, [int]$MaxNotches = 90)
    if (-not (Test-WheelSafe)) { return $false }
    if (-not (Scroll-ToAnchor -Anchor $Anchor)) { return $false }
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $cx = [int](($wr.Left + $wr.Right) / 2 + 100)
    $cy = [int](($wr.Top + $wr.Bottom) / 2)
    [Win32]::MoveTo($cx, $cy)
    $anchorEl = Find-UIA -Name $Anchor
    for ($i = 0; $i -lt $MaxNotches; $i++) {
        $r = Get-Rect $anchorEl
        if ($null -eq $r -or $r.Y -le ($wr.Top + $TopPx)) { break }
        [Win32]::ScrollAt($cx, $cy, -1)
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 120
    }
    Park-Pointer
    Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 400
    $r = Get-Rect $anchorEl
    return ($null -ne $r -and $r.Y -ge ($wr.Top + 60))
}

# True when the named element's whole rect is inside the window, clear of
# its lower edge.
function Test-InFrame {
    param([string]$Name)
    $wr = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
    $r = Get-Rect (Find-UIA -Name $Name)
    return ($null -ne $r -and $r.Y -ge ($wr.Top + 60) -and ($r.Y + $r.Height) -le ($wr.Bottom - 60))
}

# A group of the Settings page (PadForge 6, #574): General, Input, Hardware,
# Drivers or Data. The page shows one group's cards at a time, and a group
# that is not shown is out of the UI Automation tree, so every Settings
# recipe opens its group first. This opens the page, selects the group's
# button by its AutomationId, Settings_Group_ plus the group, through its
# selection pattern, which raises the button's Checked as a click does and
# empties the search box, and scrolls the page to its top. Both are UI
# Automation calls, so the pointer stays parked. False when the button is
# not there or does not read selected.
function Open-SettingsGroup {
    param([ValidateSet("General", "Input", "Hardware", "Drivers", "Data")][string]$Group)
    Nav "Settings" | Out-Null
    Start-Sleep -Milliseconds 700
    $btn = Find-UIARetry -Aid ("Settings_Group_" + $Group)
    if (-not $btn) { Write-Host "  !! no Settings group button for $Group" -ForegroundColor Red; return $false }
    try {
        $btn.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
    } catch {
        Write-Host "  !! the $Group group would not open: $($_.Exception.Message)" -ForegroundColor Red
        return $false
    }
    Start-Sleep -Milliseconds 400
    ScrollContent -Clicks 90
    try { return [bool]$btn.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Current.IsSelected }
    catch { return $false }
}

# HidHide Options, the fold at the foot of the Drivers card, open or closed
# through its expand pattern. The fold is there only while HidHide is
# installed. False when it is not there or did not move.
function Set-HidHideOptions {
    param([bool]$Open)
    $fold = Find-UIA -Aid "Settings_HidHideOptions"
    if (-not $fold) { Write-Host "  !! no HidHide Options fold" -ForegroundColor Red; return $false }
    try {
        $p = $fold.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        if ($Open) { $p.Expand() } else { $p.Collapse() }
    } catch {
        Write-Host "  !! HidHide Options would not move: $($_.Exception.Message)" -ForegroundColor Red
        return $false
    }
    Start-Sleep -Milliseconds 500
    return $true
}

# The Settings page's search (PadForge 6, #574): the box holds "notify", and
# the page shows the matching rows of every group under its group's name,
# with Battery Alerts' More row open while the search lasts. The box is set
# through its value pattern, as the Workshop search is, and emptied after,
# which closes the More row again.
function Capture-SettingsSearch {
    if (-not (Want "settings-search")) { return }
    Write-Host "[6.0.0] Settings: search"
    Nav "Settings" | Out-Null
    Start-Sleep -Milliseconds 900
    $box = Find-UIARetry -Aid "Settings_Search"
    if (-not $box) { Refuse-Shots @("settings-search") "no Settings search box"; return }
    # The page goes to its top before the query is set, and nothing is
    # sent after it: ScrollContent presses Escape first, and Escape in this
    # box empties it (SettingsPage.SearchBox_PreviewKeyDown). The 6.0.0
    # run's frame showed the General group with an empty box for that
    # reason. A change of the query brings the page to its top by itself.
    ScrollContent -Clicks 90
    $read = ""
    try {
        $vp = $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)
        $vp.SetValue("notify")
        Start-Sleep -Milliseconds 700
        $read = "$($vp.Current.Value)"
    } catch { Refuse-Shots @("settings-search") "the Settings search box took no value: $($_.Exception.Message)"; return }
    if ($read -ne "notify") { Refuse-Shots @("settings-search") "the Settings search box reads '$read', not the query"; return }
    # The frame waits beside the run's log until the box is read again, so
    # a frame whose query was lost never lands over the published picture.
    $held = Join-Path $logDir "settings-search.held.png"
    Remove-Item $held -Force -EA SilentlyContinue
    Cap "settings-search" -SavePath $held
    try { $read = "$($vp.Current.Value)" } catch { $read = "" }
    if ($read -ne "notify") {
        Refuse-Shots @("settings-search") "the Settings search box lost its query before the frame was done (it reads '$read')"
        Remove-Item $held -Force -EA SilentlyContinue
    } elseif (Test-Path $held) {
        Move-Item $held (Join-Path $script:OutputDir "settings-search.png") -Force
        Write-Host "  >> settings-search.png, the held frame, after its last check" -ForegroundColor Green
    }
    try { $box.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("") } catch {}
    Start-Sleep -Milliseconds 300
}

# An extra's own page (PadForge 6, #574). The Dashboard's ten service cards
# became a catalog on the Extras page with a page for each extra, and a
# card's less-used rows sit under the More row at its foot. This opens the
# Extras page (its sidebar item always lands on the catalog), invokes the
# extra's tile by its AutomationId, Extras_Open_ plus the key, and with -More
# opens the page's More row, Extras_More_ plus the key, through its expand
# pattern. Both are UI Automation calls, so the pointer stays parked. The
# page opens at its top (ExtrasPage scrolls PageScroll there on every page
# change) and is scrolled by that view's scroll pattern alone, never by the
# wheel (Show-ExtraAnchors). The
# open More row is saved to the staged settings file, which the run restores
# at its end like every other change. The keys are ExtrasPage.Keys:
# WebController, RemotePlay, HeadTracking, GameTelemetry, TwitchChat, RemoteLink,
# MotionServer, GameMods, Overlays, TouchpadOverlay, TouchController, ScreenOverlay,
# Crosshair, Magnifier, Automation, Plugins. A page's
# way back, Extras_Back_ plus the key, is in the tree only while that page
# shows, so finding it proves the page opened. False when the tile, the page
# or the More row is not there.
function Open-Extra {
    param([string]$Key, [switch]$More)
    # The Extras entry shows the catalog from one of the extras' own pages
    # too (MainWindow.ActivateNavItem).
    Nav "Extras" | Out-Null
    Start-Sleep -Milliseconds 700
    $tile = Find-UIA -Aid ("Extras_Open_" + $Key)
    if (-not $tile) { Write-Host "  !! no Extras tile for $Key" -ForegroundColor Red; return $false }
    try {
        $tile.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
    } catch {
        Write-Host "  !! the Extras tile for $Key would not open: $($_.Exception.Message)" -ForegroundColor Red
        return $false
    }
    Start-Sleep -Milliseconds 700
    if (-not (Find-UIA -Aid ("Extras_Back_" + $Key))) {
        Write-Host "  !! the $Key page did not open" -ForegroundColor Red
        return $false
    }
    # The page gives its first control the focus as it opens, and a wheel
    # over a focused picker changes its choice (Test-WheelSafe).
    $script:WheelUnsafe = "an extra's page"
    if ($More) {
        $row = Find-UIA -Aid ("Extras_More_" + $Key)
        if (-not $row) { Write-Host "  !! no More row on the $Key page" -ForegroundColor Red; return $false }
        try {
            $row.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
        } catch {
            Write-Host "  !! the More row of the $Key page would not open: $($_.Exception.Message)" -ForegroundColor Red
            return $false
        }
        Start-Sleep -Milliseconds 500
    }
    return $true
}

# Search (#574) over Home. Search reads the controller whose page was opened
# last as it opens, and every other controller once its panel has drawn
# (MainWindow.OpenSearch, SearchService.ReadOtherControllersLater). The
# Xbox slot's page is opened first so that one controller is read first in
# every run and the frame's results come in the same order. When Search read
# only that controller, the 6.0.0 run's last page was the VR slot's, a page
# with no stick or trigger settings, and the query "deadzone" answered
# "Nothing in PadForge matches". The query
# is one that finds a section among Pages and settings under Settings, so
# the frame shows two groups with their second lines over the footer's
# keys. It is set through the box's ValuePattern, so no key is typed, and
# the Esc label closes Search after the frame. A dialog left open would
# stand over the frame, so the frame is refused while the main window is
# disabled.
function Capture-Search {
    if (-not (Want "search")) { return }
    Write-Host "  Search"
    if (-not [Win32]::IsWindowEnabled([IntPtr]$script:hwnd)) {
        Refuse-Shots @("search") "a dialog is open over the main window"
        return
    }
    if (-not (Open-SlotPage -Type 0 -Label "Xbox slot (Search)")) {
        Refuse-Shots @("search") "the Xbox slot's page did not open, so Search would not read it first"
        return
    }
    Nav "Dashboard" | Out-Null
    $box = Find-UIA -Aid "TitleSearchBox"
    if (-not $box) { Refuse-Shots @("search") "no search box in the title bar"; return }
    try { $box.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    catch { Refuse-Shots @("search") "the search box would not open Search"; return }
    $query = $null
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while (-not $query -and $clock.Elapsed.TotalSeconds -lt 3) {
        $query = Find-UIA -Aid "SearchQueryBox"
        if (-not $query) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100 }
    }
    try {
        if (-not $query) { Refuse-Shots @("search") "Search did not open"; return }
        $query.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern).SetValue("trigger")
        Start-Sleep -Milliseconds 600
        # The results are the rows of SearchResultsList: with none, the
        # panel says nothing matches, and that frame is not the shot.
        $panel = Find-UIA -Aid "SearchResultsList"
        $rows = 0
        if ($panel) {
            try {
                $rowCond = New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
                $rows = @($panel.FindAll($TD, $rowCond)).Count
            } catch { }
        }
        Write-Host "  Search shows $rows result row(s) for 'trigger'"
        if ($rows -ge 3) { Cap "search" -AllowModal }
        else { Refuse-Shots @("search") "Search shows $rows result row(s) for 'trigger', where a section and settings were expected" }
    } finally {
        $close = Find-UIA -Aid "SearchCloseChip"
        if ($close) { try { $close.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { } }
        else { [System.Windows.Forms.SendKeys]::SendWait("{ESC}") }
        Start-Sleep -Milliseconds 300
    }
}

# Frames an extra's page or the catalog: the first anchor placed near the
# top of the page's own scrolled view, PageScroll, through that view's
# scroll pattern, then every anchor checked to lie in the frame. False when
# an anchor is not on the page or the anchors do not fit one frame.
function Show-ExtraAnchors {
    param([string[]]$Anchors, [double]$At = 0.08)
    if (-not (Scroll-PadGroupToTop -PageAid "ExtrasPageView" -ColumnAid "PageScroll" -Name $Anchors[0] -At $At -Label "Extras")) { return $false }
    foreach ($a in $Anchors) {
        if (-not (Test-InFrame $a)) {
            Write-Host "  !! '$a' is not in the frame" -ForegroundColor Yellow
            return $false
        }
    }
    return $true
}

# The three extras' pages the docs showed as Dashboard sections: Remote
# Link, Head Tracking and the Motion Server's port box. Each is its own page
# now, taken with its More row open so the frame holds what the section
# held. A frame is gated on BOTH ends of what it means to show, as the
# Dashboard sections were: the 4.4.0 run anchored dashboard-head-tracking on
# its heading alone and shipped four fifths Remote Link. Each recipe checks
# Want, so the full run and -Only both come through here.
#
# A row with More = $false opens its page with the More row closed: the
# Overlays page has none, and the Automation cards are framed as the page
# opens. Settle is a wait in milliseconds before the frame, for a card that
# reads its state after the page shows: the Assistants card checks this
# PC's assistant programs, and the Scripts card each language's installed
# copy, each time the page shows.
#
# The 6.1.0 rows: the Overlays page's two cards (#623), What Shows from its
# title down to Device Kinds under the Unmapped Device Overlay row, and
# Duration and Output down to the note under Output. The staged file has
# every overlay off, so the kind boxes read dimmed and no overlay shows over
# a frame. The Automation page's Assistants and Scripts cards (#600), as
# this PC's assistant programs and installed libraries leave them: no
# program is added, connected or installed for the frame.
#
# The 7.0.0 rows: the Remote Play page as it opens, from its description to
# its Devices card, with the devices Set-StagedRemotePlay wrote. Then its
# Connect card on ZeroTier, whose choice is there only while this PC has a
# ZeroTier address, and its More row open. At is where the first anchor
# lands, as a part of the view's height. Pick names a choice of the page by
# its AutomationId, taken through its selection pattern for the frame, and
# Back the one that is put back after it.
function Capture-ExtrasPages {
    $pages = @(
        @{ Shot = "remote-link";             Key = "RemoteLink";   Anchors = @("Paired PCs", "Connect by Address") },
        @{ Shot = "dashboard-head-tracking"; Key = "HeadTracking"; Anchors = @("Set Neutral", "Per-Axis Range. Zero follows the range above.") },
        @{ Shot = "dsu-port-box";            Key = "MotionServer"; Anchors = @("Enable DSU Motion Server (CemuHook Motion Provider Protocol)", "Motion Server Port") },
        @{ Shot = "extras-remote-play";              Key = "RemotePlay"; More = $false; Settle = 1500; At = 0.12; Anchors = @("See and hear this PC on another device and play from there. Nothing to install on it.", "Connect a Phone, Tablet or PC", "Watch Another PC", "Devices") },
        @{ Shot = "extras-remote-play-zerotier";     Key = "RemotePlay"; More = $false; Settle = 1500; Pick = "RemotePlay_Way_ZeroTier"; Back = "RemotePlay_Way_Network"; Anchors = @("Connect a Phone, Tablet or PC", "Join the device to the same ZeroTier network as this PC.", "Press Allow on this PC when it asks.") },
        @{ Shot = "extras-remote-play-more";         Key = "RemotePlay"; Settle = 1500; Anchors = @("Automatic Virtual Controller", "Mute This PC While Streaming", "Remote Play uses the web controller$([char]0x2019)s port: TCP for the page, UDP for the picture.") },
        @{ Shot = "extras-overlays-what-shows";      Key = "Overlays";   More = $false; Anchors = @("What Shows", "Device Kinds") },
        @{ Shot = "extras-overlays-duration-output"; Key = "Overlays";   More = $false; Anchors = @("Duration and Output", "RivaTuner Statistics Server draws the overlays inside a game, exclusive fullscreen included. The Menu Overlay always shows in PadForge$([char]0x2019)s window.") },
        @{ Shot = "extras-automation-assistants";    Key = "Automation"; More = $false; Settle = 1500; Anchors = @("Assistants", "Add puts PadForge, with its skill, into that assistant. It then works at the level above, and its words show beside what it points at, under its name.") },
        @{ Shot = "extras-automation-scripts";       Key = "Automation"; More = $false; Settle = 1500; Anchors = @("Scripts", "Install puts PadForge$([char]0x2019)s library where that language finds it. A script that loads it reads devices and drives mappings at the level above.") }
    )
    foreach ($p in $pages) {
        if (-not (Want $p.Shot)) { continue }
        Write-Host "[extras] $($p.Key) page: $($p.Shot)"
        $more = -not ($p.ContainsKey("More") -and -not $p.More)
        $opened = Open-Extra $p.Key -More:$more
        if ($opened -and $p.ContainsKey("Settle")) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds $p.Settle }
        if ($opened -and $p.ContainsKey("Pick")) {
            if (-not (Select-El (Find-UIA -Aid $p.Pick) -Label $p.Pick)) {
                Refuse-Shots @($p.Shot) "the $($p.Key) page has no $($p.Pick) on this PC"
                continue
            }
            Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 800
        }
        $at = if ($p.ContainsKey("At")) { [double]$p.At } else { 0.08 }
        if ($opened -and (Show-ExtraAnchors -Anchors $p.Anchors -At $at)) {
            Cap $p.Shot
        } else {
            Refuse-Shots @($p.Shot) "the $($p.Key) page never framed [$($p.Anchors -join ', ')]"
        }
        if ($p.ContainsKey("Back") -and -not (Select-El (Find-UIA -Aid $p.Back) -Label $p.Back)) {
            $script:StateFailures += "the $($p.Key) page did not go back to $($p.Back)"
            Write-Host "  !! the $($p.Key) page did not go back to $($p.Back)" -ForegroundColor Red
        }
    }
}

# The Extras catalog (#574): the sixteen tiles in their four groups, Remote
# Play's (7.0.0) among them, from the first tile to the last. The page's
# title does not fit above them since 6.1.0, so the first group's heading
# goes to the top of the page's view, one pixel under it. When the last tile
# then ends below the view, the first tile goes there in place of the
# heading. In the 6.1.0 run heading to last tile measured 1447 pixels in a
# view of 1450. With Remote Play's tile the build's own drawing of the page,
# as wide as the capture's and at its scale, measures 1466 from the heading
# and 1425 from the first tile. Each tile's button covers its whole card,
# and WPF gives a part out of view its whole rectangle, so the frame is the
# two buttons' rectangles inside the view's.
function Capture-ExtrasCatalog {
    if (-not (Want "extras-catalog")) { return }
    Write-Host "[6.0.0] Extras: the catalog"
    Nav "Extras"; Start-Sleep -Milliseconds 700
    $framed = $false
    foreach ($top in @("heading", "tile")) {
        $there = if ($top -eq "heading") {
            Scroll-PadGroupToTop -PageAid "ExtrasPageView" -ColumnAid "PageScroll" -Name "More Ways to Play" -Type "Text" -Margin 1 -Label "Extras"
        } else {
            Scroll-PadGroupToTop -PageAid "ExtrasPageView" -ColumnAid "PageScroll" -GroupAid "Extras_Open_WebController" -Margin 1 -Label "Extras"
        }
        if (-not $there) { continue }
        Park-Pointer
        Start-Sleep -Milliseconds 300
        $page = Find-UIA -Aid "ExtrasPageView"
        $view = if ($page) { Get-Rect (Find-UIA -Parent $page -Aid "PageScroll") } else { $null }
        $first = Get-Rect (Find-UIA -Aid "Extras_Open_WebController")
        $last = Get-Rect (Find-UIA -Aid "Extras_Open_Plugins")
        $framed = $null -ne $view -and $null -ne $first -and $null -ne $last -and
            $first.Y -ge $view.Y -and ($last.Y + $last.Height) -le ($view.Y + $view.Height)
        if ($framed) { break }
        Write-Host "  !! with the $top at the top: the view at $view, the first tile at $first, the last at $last" -ForegroundColor Yellow
    }
    if ($framed) { Cap "extras-catalog" }
    else { Refuse-Shots @("extras-catalog") "the Extras catalog never framed its first and last tile" }
}

# The web controller's plain HTTP address (5.0.0): its two switches, its
# port, the access code, the address and its QR. STEP 0 turns it on. The
# access code is the capture file's own (see STEP 0). It sits under the Web
# Controller page's More card, whose rows run from the main port down to
# the address.
function Capture-WebPlainSection {
    if (-not (Want "dashboard-web-plain")) { return }
    Write-Host "[5.0.0] Extras: Web Controller, plain HTTP address"
    if ((Open-Extra "WebController" -More) -and (Show-ExtraAnchors -Anchors @("Web Controller Port", "Plain HTTP Address"))) {
        Cap "dashboard-web-plain"
    } else {
        Refuse-Shots @("dashboard-web-plain") "the Plain HTTP Address section never framed"
    }
}

# The Settings Input Engine card, in the Input group: its two switches and
# its two numbers. The analog keyboard and Bliss-Box readers it held in 5.0.0
# are in the Hardware group's Hardware Support card now (#574).
function Capture-InputEngineCard {
    if (-not (Want "settings-input-engine")) { return }
    Write-Host "[5.0.0] Settings: Input Engine card"
    if (-not (Open-SettingsGroup "Input")) { Refuse-Shots @("settings-input-engine") "the Input group did not open"; return }
    if ((Scroll-AnchorToTop -Anchor "Input Engine") -and (Test-InFrame "Inactivity Timeout")) {
        Cap "settings-input-engine"
    } else {
        Refuse-Shots @("settings-input-engine") "the Input Engine card never fit one frame"
    }
    ScrollContent -Clicks 90
}

# The Devices page Light Gun section (#485), on the Wii Remote: an IR camera
# is all its gate reads (ComputeShowGunCalibration), so the cached or
# synthetic remote shows it offline. Calibrate stays disabled without the
# remote connected, which is what the docs say about it.
function Capture-LightGunSection {
    if (-not (Want "devices-light-gun")) { return }
    Write-Host "[5.0.0] Devices: Light Gun section"
    Nav "Devices"; Start-Sleep -Milliseconds 700
    if (-not (Select-DeviceByName36 "Nintendo Wii Remote")) {
        Refuse-Shots @("devices-light-gun") "no Nintendo Wii Remote row"
        return
    }
    # The gun's rows stand in the Settings card (#574), its Calibrate button
    # the anchor.
    if (Scroll-PaneToAnchor -Anchor "Calibrate") {
        Cap "devices-light-gun"
    } else {
        Refuse-Shots @("devices-light-gun") "the gun's rows never came into view"
    }
    ScrollPane -Clicks 40
    Close-DeviceFolds
}

# The previews the Uninstall buttons of the HIDMaestro and BthPS3 cards open
# (#518): what removing it would take off this PC, read before anything is
# removed. The button takes an Invoke, and the dialog closes by WM_CLOSE,
# which removes nothing: both dialogs make Cancel their default and cancel
# button, and their Uninstall waits for a preview.
$script:UninstallPreviews = @(
    @{ Shot = "settings-hidmaestro-uninstall"; Anchor = "HIDMaestro";       Button = "HIDMaestro: Uninstall" },
    @{ Shot = "settings-bthps3-uninstall";     Anchor = "BthPS3 Bluetooth"; Button = "BthPS3 Bluetooth: Uninstall" }
)
function Capture-UninstallPreviews {
    foreach ($u in $script:UninstallPreviews) {
        if (-not (Want $u.Shot)) { continue }
        Write-Host "[5.1.0] Settings: $($u.Shot)"
        if (-not (Open-SettingsGroup "Drivers")) { Refuse-Shots @($u.Shot) "the Drivers group did not open"; continue }
        if (-not (Scroll-ToAnchor -Anchor $u.Anchor)) { Refuse-Shots @($u.Shot) "the '$($u.Anchor)' card never came into view"; continue }
        $btn = Find-UIA -Name $u.Button -CT ([System.Windows.Automation.ControlType]::Button)
        if (-not $btn) { Refuse-Shots @($u.Shot) "no '$($u.Button)' button"; continue }
        try { $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
        catch { Refuse-Shots @($u.Shot) "'$($u.Button)' took no Invoke: $($_.Exception.Message)"; continue }
        $dlg = Find-DialogHwndByEnum -MinH 200 -Retries 10 -DelayMs 500
        if ($dlg -eq [IntPtr]::Zero) { Refuse-Shots @($u.Shot) "its preview did not open"; Close-AnyModal | Out-Null; continue }
        # The preview reads the PC on a worker. Its busy line, "Reading what
        # ... left on this PC", goes when the list is filled.
        $dlgEl = $null
        try { $dlgEl = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$dlg) } catch { }
        $txC = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text)
        $readClock = [System.Diagnostics.Stopwatch]::StartNew()
        while ($dlgEl -and $readClock.ElapsedMilliseconds -lt 15000) {
            $busy = $false
            try { foreach ($tx in $dlgEl.FindAll($TD, $txC)) { if ($tx.Current.Name -like 'Reading what * left on this PC*') { $busy = $true; break } } } catch { }
            if (-not $busy) { break }
            Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
        }
        Start-Sleep -Milliseconds 300
        Cap $u.Shot -AllowModal
        Close-DialogHwnd $dlg
        Close-AnyModal | Out-Null
        if (-not [Win32]::IsWindowEnabled([IntPtr]$script:hwnd)) {
            $script:ViewUnknown = $true
            $script:StateFailures += "the $($u.Shot) preview did not close"
            Write-Host "  !! the preview is still open. No more PadForge shots are saved." -ForegroundColor Red
            return
        }
        ScrollContent -Clicks 90
    }
}

# A mouse takes its controller's lighting and rumble (#494): the G502
# HERO's Lighting group, with the Control This Device's Lighting box, the
# Lighting Hold row and the lightbar's mode card, and the Rival 710's Force
# Feedback group. Both go on the Xbox slot with the record of what PadForge
# found on them: the G502 HERO lit over HID++ with its lighting power hold
# (2 + 4, HidppUnits), the Rival 710 lit and rumbling (2 + 1). Two restarts,
# so it runs after every other shot of that slot.
$script:PeripheralTabShots = @("pad-lighting-peripheral", "pad-forcefeedback-peripheral")
function Capture-PeripheralTabs {
    $wanted = @($script:PeripheralTabShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[5.1.0] Xbox slot: a mouse's Lighting and Force Feedback tabs"
    $okG = Ensure-DeviceAssigned -DeviceNamePart "G502 HERO" -PadIndex 0 -SlotType 0 -PeripheralOutputs 6 `
        -XmlPath $PadForgeXml -ExePath $PadForgeExe
    $okR = Ensure-DeviceAssigned -DeviceNamePart "Rival 710" -PadIndex 0 -SlotType 0 -PeripheralOutputs 3 `
        -XmlPath $PadForgeXml -ExePath $PadForgeExe
    if (-not ((@($okG)[-1] -eq $true) -and (@($okR)[-1] -eq $true))) {
        Refuse-Shots $wanted "the two mice were not staged on the Xbox slot"
        return
    }
    Start-Sleep -Milliseconds 2000
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    $ppM = Open-SlotPage -Type 0 -Label "Xbox slot (mice)"
    if (-not $ppM) { Refuse-Shots $wanted "the Xbox slot did not open"; return }
    Dismiss-AssignBanner | Out-Null
    if (Want "pad-lighting-peripheral") {
        $box = "Control This Device$([char]0x2019)s Lighting"
        if ((Select-MappedDevice "G502 HERO") -and (Tab "Lighting")) {
            Start-Sleep -Milliseconds 800
            if ((Show-PadAnchor "pad-lighting-peripheral") -and (Find-UIA -Name $box)) { Cap "pad-lighting-peripheral" }
            else { Refuse-Shots @("pad-lighting-peripheral") "the G502 HERO's Lighting tab has no '$box' box" }
        } else { Refuse-Shots @("pad-lighting-peripheral") "the G502 HERO's Lighting tab did not open" }
    }
    if (Want "pad-forcefeedback-peripheral") {
        if ((Select-MappedDevice "Rival 710") -and (Tab "Force Feedback")) {
            Start-Sleep -Milliseconds 800
            Cap "pad-forcefeedback-peripheral"
        } else { Refuse-Shots @("pad-forcefeedback-peripheral") "the Rival 710's Force Feedback tab did not open" }
    }
}

# The 5.2.0 cards. Game Mods (#529) with its port, and Game Telemetry
# (#531) with its game, ports and Full Speed, each on its own Extras page
# with its More row open (Open-Extra), since the port rows sit under it.
# The Novint Falcon (#521) and Keyboard Screens (#519) cards in Settings,
# whose library lines say no library loaded on a PC without one. STEP 0
# turns all four on.
function Capture-GameModsCard {
    if (-not (Want "dashboard-game-mods")) { return }
    Write-Host "[5.2.0] Extras: Game Mods page"
    if ((Open-Extra "GameMods" -More) -and (Test-InFrame "Game Mod Port")) {
        Cap "dashboard-game-mods"
    } else {
        Refuse-Shots @("dashboard-game-mods") "the Game Mods page never fit one frame"
    }
}

function Capture-GameTelemetryCard {
    if (-not (Want "dashboard-game-telemetry")) { return }
    Write-Host "[5.2.0] Extras: Game Telemetry page"
    if ((Open-Extra "GameTelemetry" -More) -and (Test-InFrame "Custom Formats$([char]0x2026)")) {
        Cap "dashboard-game-telemetry"
    } else {
        Refuse-Shots @("dashboard-game-telemetry") "the Game Telemetry page never fit one frame"
    }
}

# The Custom Formats window (#531), open on the format STEP 0 adds. It is a
# modal FluentWindow, found by its own HWND, and it closes by WM_CLOSE with
# nothing saved.
function Capture-TelemetryFormatEditor {
    if (-not (Want "telemetry-format-editor")) { return }
    Write-Host "[5.2.0] Extras: Custom Formats window"
    $label = "Custom Formats$([char]0x2026)"
    # The button sits under the Game Telemetry page's More row.
    if (-not ((Open-Extra "GameTelemetry" -More) -and (Test-InFrame $label))) {
        Refuse-Shots @("telemetry-format-editor") "the Custom Formats button never came into view"
        return
    }
    $r = Get-Rect (Find-UIA -Name $label)
    if ($null -eq $r) {
        Refuse-Shots @("telemetry-format-editor") "the Custom Formats button has no rectangle"
        return
    }
    [Win32]::ForceFG($script:hwnd); Start-Sleep -Milliseconds 150
    Click-At ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2))
    Start-Sleep -Milliseconds 1500
    $dlg = Find-DialogHwndByEnum -MinW 300 -MinH 200 -Retries 6
    if ($dlg -eq [IntPtr]::Zero) {
        Refuse-Shots @("telemetry-format-editor") "the Custom Formats window did not open"
    } else {
        [Win32]::SetForegroundWindow([IntPtr]$dlg) | Out-Null; Start-Sleep -Milliseconds 700
        Cap "telemetry-format-editor" -AllowModal
        Close-DialogHwnd $dlg
    }
    Close-AnyModal | Out-Null
}

# The Novint Falcon and Keyboard Screens rows of the Hardware Support card
# (#574), each with its line of buttons while its switch is on.
function Capture-FalconSettingsCard {
    if (-not (Want "settings-novint-falcon")) { return }
    Write-Host "[5.2.0] Settings: Novint Falcon row"
    if (-not (Open-SettingsGroup "Hardware")) { Refuse-Shots @("settings-novint-falcon") "the Hardware group did not open"; return }
    if ((Scroll-AnchorToTop -Anchor "Hardware Support") -and (Test-InFrame "Choose dhd64.dll$([char]0x2026)")) {
        Cap "settings-novint-falcon"
    } else {
        Refuse-Shots @("settings-novint-falcon") "the Novint Falcon card never fit one frame"
    }
    ScrollContent -Clicks 90
}

function Capture-KeyboardScreensCard {
    if (-not (Want "settings-keyboard-screens")) { return }
    Write-Host "[5.2.0] Settings: Keyboard Screens row"
    if (-not (Open-SettingsGroup "Hardware")) { Refuse-Shots @("settings-keyboard-screens") "the Hardware group did not open"; return }
    if ((Scroll-AnchorToTop -Anchor "Hardware Support") -and (Test-InFrame "Download Strike7API.dll")) {
        Cap "settings-keyboard-screens"
    } else {
        Refuse-Shots @("settings-keyboard-screens") "the Keyboard Screens card never fit one frame"
    }
    ScrollContent -Clicks 90
}

# The Xbox slot's Force Feedback group twice: the Novint Falcon card (#521) on
# the stand-in Falcon STEP 0 injects, and the Steering Angle Rumble card
# with its motor picker (#510) on the Xbox pad. The Falcon goes on the slot
# by its settings record and a restart, so this runs after every other shot
# of that slot, as the mice's tabs do.
$script:FalconPadShots = @("pad-forcefeedback-falcon", "pad-steering-angle-rumble")
function Capture-FalconPadShots {
    $wanted = @($script:FalconPadShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[5.2.0] Xbox slot: the Novint Falcon card and Steering Angle Rumble"
    $okF = Ensure-DeviceAssigned -DeviceNamePart "Novint Falcon" -PadIndex 0 -SlotType 0 `
        -XmlPath $PadForgeXml -ExePath $PadForgeExe
    if (-not (@($okF)[-1] -eq $true)) {
        Refuse-Shots $wanted "the stand-in Falcon was not staged on the Xbox slot"
        return
    }
    Start-Sleep -Milliseconds 2000
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    $ppF = Open-SlotPage -Type 0 -Label "Xbox slot (Falcon)"
    if (-not $ppF) { Refuse-Shots $wanted "the Xbox slot did not open"; return }
    Dismiss-AssignBanner | Out-Null
    if (Want "pad-forcefeedback-falcon") {
        if ((Select-MappedDevice "Novint Falcon") -and (Tab "Force Feedback")) {
            Start-Sleep -Milliseconds 800
            if (Find-UIA -Name "Novint Falcon") { Cap "pad-forcefeedback-falcon" }
            else { Refuse-Shots @("pad-forcefeedback-falcon") "the Force Feedback tab shows no Novint Falcon card" }
        } else { Refuse-Shots @("pad-forcefeedback-falcon") "the Falcon's Force Feedback tab did not open" }
    }
    if (Want "pad-steering-angle-rumble") {
        if ((Select-MappedDevice "Xbox Series X GIP") -and (Tab "Force Feedback")) {
            Start-Sleep -Milliseconds 800
            # The Steering Angle Rumble switch, with its motor picker under
            # it, framed from the anchor table. The picker shows only while
            # the switch is on, and the 6.0.0 run's frame showed the switch
            # off with nothing under it: it is turned on through its own
            # pattern for the frame and off again after.
            $sarOn = $null
            try {
                $sarPage = Find-UIA -Aid "PadPageView"
                $sar = Find-UIA -Parent $sarPage -Aid "SteeringAngleRumbleToggle"
                $sarPat = $sar.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                if ($sarPat.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { $sarPat.Toggle(); $sarOn = $sarPat; Start-Sleep -Milliseconds 600 }
            } catch {
                Write-Host "  .. the Steering Angle Rumble switch would not turn on ($($_.Exception.Message)), so the frame shows it off" -ForegroundColor Yellow
            }
            if (Show-PadAnchor "pad-steering-angle-rumble") { Start-Sleep -Milliseconds 400; Cap "pad-steering-angle-rumble" }
            else { Refuse-Shots @("pad-steering-angle-rumble") "the Steering Angle Rumble switch did not come into view" }
            if ($sarOn) { try { $sarOn.Toggle(); Start-Sleep -Milliseconds 400 } catch { } }
        } else { Refuse-Shots @("pad-steering-angle-rumble") "the Xbox pad's Force Feedback tab did not open" }
    }
}

# The Extended slot's three frames, the Keyboard + Mouse slot's four, the
# MIDI slot's one and the VR slot's three, each slot a recipe both passes
# call. They were blocks of the full run alone until the 6.0.0 prep, where a
# dialog left open spoiled every one of them and a retake had no way to
# reach them. Each recipe takes the shots that were asked for and opens its
# slot's page itself.
$script:ExtendedSlotShots = @("pad-extended-configbar", "pad-extended-schematic", "pad-extended-clone-device")
function Capture-ExtendedSlot {
    $wanted = @($script:ExtendedSlotShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "  Extended slot: $($wanted -join ', ')"
    # The Clone Device 1:1 frame names the slot's device, the Wii Remote,
    # which a run with no staging writes onto the slot first.
    if ($Only.Count -gt 0 -and -not $script:Staged -and (Want "pad-extended-clone-device")) {
        Ensure-DeviceAssigned -DeviceNamePart "Wii Remote" -PadIndex 4 -SlotType 2 `
            -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
        Start-Sleep -Milliseconds 2000
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    }
    $padPage = Open-SlotPage -Type 2 -Label "Extended slot"
    if (-not $padPage) {
        Refuse-Shots $wanted "the Extended slot's page did not open"
        return
    }
    Tab "Preview" | Out-Null
    Start-Sleep -Milliseconds 600
    Dismiss-AssignBanner | Out-Null

    # The Custom preset shows the Extended card with its axis, button and
    # POV counts. A new Extended slot opens on it, and the frames are taken
    # only while the Preset picker reads it: the picker's third choice was
    # Custom once and is Amazon Luna Controller now, and a pick by place put
    # that name on the slot in the 6.0.0 run. A slot found on another preset
    # gets Custom by its name.
    # The picker reads a preset by the name it shows (PadViewModel.
    # PresetChoices), so Custom reads "Custom" in the English run.
    $customPreset = "Custom"
    $presetNow = Get-PresetText
    if ("$presetNow" -ne $customPreset) {
        $profileCombo = Find-UIA -Parent $padPage -Aid "HMaestroProfileCombo"
        if ($profileCombo -and (Select-ComboItem $profileCombo $customPreset)) { Write-Host "  Switched to the Custom preset" -ForegroundColor Green }
        $presetNow = Get-PresetText
    }
    if ("$presetNow" -ne $customPreset) {
        Refuse-Shots $wanted "the Extended slot's Preset reads '$presetNow', not $customPreset"
        return
    }
    # The Extended card stands under the picture's card, and the Custom
    # preset turns Customize on, so the card is long: the frame starts at
    # the card's title.
    if (Want "pad-extended-configbar") {
        if (Show-PadAnchor "pad-extended-configbar") { Start-Sleep -Milliseconds 400; Cap "pad-extended-configbar" }
        else { Refuse-Shots @("pad-extended-configbar") "the Extended Controller card did not come into view" }
    }

    # The schematic. A custom Extended slot shows the schematic as its
    # picture and hides the 2D/3D button (PadPage.ApplyViewMode), so there
    # is nothing to toggle: the view goes back to its top, where the
    # picture is.
    if (Want "pad-extended-schematic") {
        Set-PadScroll "ButtonsScroll"
        Start-Sleep -Milliseconds 600
        Cap "pad-extended-schematic"
    }

    # The Clone Device 1:1 confirm (features/mappings.md). The Extended
    # card's Clone Device 1:1 button opens a confirm that lists the axis,
    # button and POV counts the slot would take. The slot carries the Wii
    # Remote, so it is selected, the button clicked, the confirm
    # photographed and then declined: never its primary Clone button, which
    # would rewrite the slot's mapping.
    if (Want "pad-extended-clone-device") {
        Select-MappedDevice "Wii Remote" | Out-Null
        Start-Sleep -Milliseconds 500
        $cloneBtn = Find-UIA -Aid "ExtendedCloneBtn"
        if (-not $cloneBtn) { $cloneBtn = Find-UIA -Name "Clone Device 1:1" -CT ([System.Windows.Automation.ControlType]::Button) }
        if ($cloneBtn) {
            # The button is in the Extended card, which can lie below the
            # window: a click needs it in view.
            $null = Scroll-PadGroupToTop -ColumnAid "ButtonsScroll" -Element $cloneBtn -At 0.4 -Label "Clone Device 1:1"
            Click-El $cloneBtn -Label "Clone Device 1:1" -Delay 1400 | Out-Null
            # The confirm is one of PadForge 6's own dialog windows, which
            # the root's window scan does not list, so Close-AnyModal alone
            # never found it: in the 6.0.0 run it stayed over the next 28
            # frames. It is found among the process's windows and closed by
            # WM_CLOSE, which declines as its Cancel does, and a dialog that
            # will not close stops the PadForge shots after it.
            $cloneDlg = Find-DialogHwndByEnum -MinW 300 -MinH 150 -Retries 6 -DelayMs 400
            if ([IntPtr]$cloneDlg -eq [IntPtr]::Zero) {
                Refuse-Shots @("pad-extended-clone-device") "the Clone Device 1:1 confirm did not open"
            } else {
                Cap "pad-extended-clone-device" -AllowModal
                Close-DialogHwnd $cloneDlg
            }
            Close-AnyModal | Out-Null
            Assert-MainWindowBack "the Clone Device 1:1 confirm" | Out-Null
        } else {
            Refuse-Shots @("pad-extended-clone-device") "the Extended card shows no Clone Device 1:1 button"
        }
        Set-PadScroll "ButtonsScroll"
    }
}

$script:KbmSlotShots = @("pad-kbm-preview", "pad-kbm-socd", "pad-sticks-momentum", "pad-mouse-gestures")
function Capture-KbmSlot {
    $wanted = @($script:KbmSlotShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "  Keyboard + Mouse slot: $($wanted -join ', ')"
    # The stick's Momentum row and the Mouse group show for a mouse on the
    # slot, which a run with no staging writes onto it first. Keyboard +
    # Mouse is pad index 3 in creation order.
    if ($Only.Count -gt 0 -and -not $script:Staged) {
        Ensure-DeviceAssigned -DeviceNamePart "All Mice (Merged)" -PadIndex 3 -SlotType 4 `
            -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
        Start-Sleep -Milliseconds 2000
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    }
    if (-not (Open-SlotPage -Type 4 -Label "Keyboard + Mouse slot")) {
        Refuse-Shots $wanted "the Keyboard + Mouse slot's page did not open"
        return
    }
    Dismiss-AssignBanner | Out-Null
    if (Want "pad-kbm-preview") {
        Tab "Preview" | Out-Null
        Start-Sleep -Milliseconds 800
        Cap "pad-kbm-preview"
    }

    # SOCD cleaning (#205): the Snap Tap card is one of the output cards under
    # the keyboard and mouse picture, folded to a line until it is opened.
    if (Want "pad-kbm-socd") {
        if ((Tab "Output") -and (Show-PadAnchor "pad-kbm-socd")) {
            Start-Sleep -Milliseconds 400
            Cap "pad-kbm-socd"
        } else {
            Refuse-Shots @("pad-kbm-socd") "the output cards were not reached"
        }
    }

    # Stick trackball momentum (#291, 4.3.0). The row is Visibility-bound to
    # IsMouseStick, so it exists ONLY on the KBM slot's mouse stick (stick 0)
    # and never on a gamepad slot. An earlier version scrolled a PlayStation
    # slot's Sticks group looking for it and framed the Range section instead.
    if (Want "pad-sticks-momentum") {
        Select-MappedDevice "All Mice (Merged)" | Out-Null
        if ((Tab "Sticks") -and (Show-PadAnchor "pad-sticks-momentum")) {
            Start-Sleep -Milliseconds 400
            Cap "pad-sticks-momentum"
        } else {
            Refuse-Shots @("pad-sticks-momentum") "the mouse stick's Momentum row did not come into view"
        }
    }

    # Mouse gestures (#200): hold a mouse button, flick, an action fires. The
    # gesture card is the Mouse group itself (#574), which gates on the
    # SELECTED device being a mouse (IsMouse) and which Tab brings to the top
    # of its column.
    if (Want "pad-mouse-gestures") {
        Select-MappedDevice "All Mice (Merged)" | Out-Null
        Start-Sleep -Milliseconds 500
        if (Tab "Mouse") {
            Start-Sleep -Milliseconds 700
            Cap "pad-mouse-gestures"
        } else {
            Refuse-Shots @("pad-mouse-gestures") "the Keyboard + Mouse slot shows no Mouse group for the selected device"
        }
    }
}

function Capture-MidiSlot {
    if (-not (Want "pad-midi-configbar")) { return }
    Write-Host "  MIDI slot: pad-midi-configbar"
    if (-not (Open-SlotPage -Type 3 -Label "MIDI slot")) {
        Refuse-Shots @("pad-midi-configbar") "the MIDI slot's page did not open"
        return
    }
    Tab "Preview" | Out-Null
    Start-Sleep -Milliseconds 600
    # The MIDI card's less-used rows sit under its More row: opened for the
    # frame, with the view brought to its end, and folded again after.
    $midiMore = $null
    $midiPage = Find-UIA -Aid "PadPageView"
    $midiRow = if ($midiPage) { Find-UIA -Parent $midiPage -Aid "Pad_More_Midi" } else { $null }
    if ($midiRow) {
        try {
            $midiMore = $midiRow.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $midiMore.Expand()
            Start-Sleep -Milliseconds 500
        } catch { $midiMore = $null }
    }
    Set-PadScroll "ButtonsScroll" 100
    Cap "pad-midi-configbar"
    if ($midiMore) { try { $midiMore.Collapse() } catch { } }
    Set-PadScroll "ButtonsScroll"
}

# Slot creation aborts the run when the VR type fails, so the slot is there.
# Nothing is captured unless its page opened: on 2026-08-19 a miss shipped
# the Dashboard under two VR names.
$script:VrSlotShots = @("pad-vr-preview", "pad-vr-configbar", "pad-vr-mappings")
function Capture-VrSlot {
    $wanted = @($script:VrSlotShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "  VR slot: $($wanted -join ', ')"
    if (-not (Open-SlotPage -Type 6 -Label "VR slot")) {
        Refuse-Shots $wanted "the VR slot's page did not open"
        return
    }
    if ((Want "pad-vr-preview") -or (Want "pad-vr-configbar")) {
        Tab "Preview" | Out-Null
        Start-Sleep -Milliseconds 800
        # The picture is the hand-controller preview, the lead image of
        # features/vr-controllers.md.
        Cap "pad-vr-preview"
        Cap "pad-vr-configbar"
    }
    # The List view shows the VR source family (both hands' sticks,
    # triggers, grips and clicks) that the preview mirrors.
    if (Want "pad-vr-mappings") {
        if (Tab "Mappings") {
            Start-Sleep -Milliseconds 800
            Cap "pad-vr-mappings"
        } else {
            Refuse-Shots @("pad-vr-mappings") "the VR slot's List view did not open"
        }
    }
}

# The In front now line (#574) of the Profiles page's Automatic Switching
# card. It shows only while Switch Profiles by Game is on, so the switch is
# turned on, the line waited for, the frame taken and the switch turned
# back off. The line names whatever program is in front (PadForge during a
# capture, so no profile loads for it): a line that names a profile needs
# the profile's game in front, which a capture cannot stage. Turning it
# back off keeps switching off for the rest of the run. The switch and the
# line are found by their AutomationIds.
function Capture-ForegroundReadout {
    if (-not (Want "profiles-foreground-readout")) { return }
    Write-Host "  Profiles: the In front now line"
    Nav "Profiles"; Start-Sleep -Milliseconds 700
    $autoSw = Find-UIA -Aid "Profiles_AutoSwitch"
    if (-not $autoSw) { Refuse-Shots @("profiles-foreground-readout") "the Profiles page shows no Switch Profiles by Game switch"; return }
    Click-El $autoSw -Label "Auto-switch checkbox" -Delay 800 | Out-Null
    # The page reads the program in front on a timer, so the line lands a
    # beat after the switch: the 6.0.0 run's frame came before it.
    $line = $null
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt 8) {
        $line = Find-UIA -Aid "Profiles_InFront"
        if ($line) { $lr = Get-Rect $line; if ($null -ne $lr -and $lr.Height -gt 0) { break } }
        $line = $null
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 300
    }
    if ($line) { Cap "profiles-foreground-readout" }
    else { Refuse-Shots @("profiles-foreground-readout") "the In front now line did not show within 8 s of the switch" }
    Click-El $autoSw -Label "Auto-switch checkbox (off)" -Delay 600 | Out-Null
}

# The Mode picker of the Wheel group's Centering card (#588). The picker
# takes its row's label as its name. The Wheel card above it holds no
# picker, so the group's first picker is the same one.
function Find-CenteringModePicker {
    $pp = Find-UIA -Aid "PadPageView"
    $group = if ($pp) { Find-UIA -Parent $pp -Aid "TabWheel" } else { $null }
    if (-not $group) { return $null }
    $combo = [System.Windows.Automation.ControlType]::ComboBox
    $named = Find-UIA -Parent $group -Name "Mode" -CT $combo
    if ($named) { return $named }
    return (Find-UIA -Parent $group -CT $combo)
}

# What the Release Test window shows when the Centering card's foot opens it
# on the staged wheel: a picture beside the log and the window's lines in
# the log. It is not a docs image. The staged wheel is offline, so no pass
# polls it and a test started here ends with no measurement, which is why
# wheel-release-test is drawn from a simulated wheel
# (Capture-WheelReleaseTest). Nothing in the window is pressed, and it is
# closed by WM_CLOSE.
function Show-ReleaseTestLive {
    $pp = Find-UIA -Aid "PadPageView"
    $foot = if ($pp) { Find-UIA -Parent $pp -Aid "Pad_Centering_ReleaseTest" } else { $null }
    if (-not $foot) { Write-Host "  .. the Centering card shows no Release Test row" -ForegroundColor DarkGray; return }
    $null = Scroll-PadGroupToTop -ColumnAid "RumbleSectionScroll" -Element $foot -At 0.5 -Label "Release Test row"
    # A click, not an Invoke: the window is modal, and an Invoke waits until
    # it closes.
    if (-not (Click-El $foot -Label "Release Test" -Delay 1200)) { return }
    $dlg = Find-PadForgeWindow -Title "Release Test" -Retries 12
    if ($dlg -eq [IntPtr]::Zero) {
        Write-Host "  .. the Release Test window did not open on the staged wheel" -ForegroundColor Yellow
        Close-AnyModal | Out-Null
        return
    }
    Start-Sleep -Milliseconds 700
    try {
        $dlgEl = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$dlg)
        $textCond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Text)
        $btnCond = New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
            [System.Windows.Automation.ControlType]::Button)
        $lines = @($dlgEl.FindAll($TD, $textCond) | ForEach-Object { "$($_.Current.Name)" } | Where-Object { $_ })
        $buttons = @($dlgEl.FindAll($TD, $btnCond) | Where-Object { -not $_.Current.IsOffscreen } | ForEach-Object { "$($_.Current.Name)" } | Where-Object { $_ })
        Write-Host ("  the Release Test window on the staged wheel reads: {0}" -f ($lines -join " | "))
        Write-Host ("  its buttons: {0}" -f ($buttons -join " | "))
        $lr = New-Object Win32+RECT
        [Win32]::GetWindowRect([IntPtr]$dlg, [ref]$lr) | Out-Null
        $lw = $lr.Right - $lr.Left; $lh = $lr.Bottom - $lr.Top
        if ($lw -gt 0 -and $lh -gt 0) {
            $lbmp = New-Object System.Drawing.Bitmap($lw, $lh)
            $lg = [System.Drawing.Graphics]::FromImage($lbmp)
            $lg.CopyFromScreen($lr.Left, $lr.Top, 0, 0, [System.Drawing.Size]::new($lw, $lh))
            $lg.Dispose()
            $lp = Join-Path (Join-Path $env:TEMP "PadForge_Capture") "release-test-live.png"
            $lbmp.Save($lp, [System.Drawing.Imaging.ImageFormat]::Png)
            $lbmp.Dispose()
            Write-Host "  .. the window as it opened: $lp" -ForegroundColor DarkGray
        }
    } catch {
        Write-Host "  .. the Release Test window could not be read ($($_.Exception.Message))" -ForegroundColor DarkGray
    }
    Close-DialogHwnd $dlg
    Close-AnyModal | Out-Null
    Assert-MainWindowBack "the Release Test window" | Out-Null
}

# The Wheel group's Centering card (#588) on the Xbox slot's stand-in
# Logitech G29: Vehicle picked in the card's Mode picker, its More rows
# open, the card's title near the top of the section's column. The picker
# is worked through its own patterns, so the pointer stays parked. The
# wheel is offline, so the chart draws the car's curve with no live mark.
# Spring goes back once the frame is taken, so pad-wheel shows the card as
# it opens whichever of the two is taken first. The card with More open is
# taller than the section's column on a 1600-line screen, so it is two
# frames: pad-wheel-centering from the card's title down, and
# pad-wheel-centering-more from the More row down to the Release Test row at
# the card's foot. -OnPage is the full run's call, which stands on the G29's
# Wheel group already. A focused run opens the slot itself, and writes the
# G29 onto it first when no staging did.
$script:WheelCenteringShots = @("pad-wheel-centering", "pad-wheel-centering-more")
function Capture-WheelCentering {
    param([switch]$OnPage)
    $wanted = @($script:WheelCenteringShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[6.0.0] Xbox slot: the Centering card in Vehicle mode"
    if (-not $OnPage) {
        if (-not $script:Staged) {
            $okW = Ensure-DeviceAssigned -DeviceNamePart "Logitech G29" -PadIndex 0 -SlotType 0 `
                -XmlPath $PadForgeXml -ExePath $PadForgeExe
            if (-not (@($okW)[-1] -eq $true)) {
                Refuse-Shots $wanted "the stand-in G29 was not staged on the Xbox slot"
                return
            }
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        }
        if (-not (Open-SlotPage -Type 0 -Label "Xbox slot (Centering)")) {
            Refuse-Shots $wanted "the Xbox slot did not open"
            return
        }
        Dismiss-AssignBanner | Out-Null
        if (-not ((Select-MappedDevice "Logitech G29") -and (Tab "Wheel"))) {
            Refuse-Shots $wanted "the G29's Wheel group did not open"
            return
        }
    }
    $mode = Find-CenteringModePicker
    if (-not $mode -or -not (Select-ComboItem $mode "Vehicle")) {
        Refuse-Shots $wanted "the Centering card's Mode picker did not take Vehicle"
        return
    }
    # The card's More row is in the tree once Vehicle shows its rows.
    $null = Open-PadCards -GroupAid "TabWheel" -Label "Centering" -Tries 2 -Quiet
    foreach ($shot in $wanted) {
        if (Show-PadAnchor $shot) { Start-Sleep -Milliseconds 600; Cap $shot }
        else { Refuse-Shots @($shot) "its part of the Centering card did not come into view" }
    }
    Show-ReleaseTestLive
    $mode = Find-CenteringModePicker
    if (-not $mode -or -not (Select-ComboItem $mode "Spring")) {
        $script:StateFailures += "the Centering card's Mode did not go back to Spring"
        Write-Host "  !! the Centering card's Mode did not go back to Spring" -ForegroundColor Red
    }
    Set-PadScroll "RumbleSectionScroll"
}

# An empty folder beside the log for what the build draws.
function New-RenderFolder {
    param([string]$Name)
    $folder = Join-Path (Join-Path $env:TEMP "PadForge_Capture") $Name
    if (Test-Path -LiteralPath $folder) { Get-ChildItem -LiteralPath $folder -File | Remove-Item -Force -EA SilentlyContinue }
    else { New-Item -ItemType Directory -Path $folder | Out-Null }
    return $folder
}

# Runs one drawing of the build (PageRenderDumpPages in PadForge.Tests) into
# a folder, off every screen and at this window's scale, and returns the exit
# code of dotnet test. dotnet test builds the test project first when it is
# not up to date.
function Invoke-BuildDrawing {
    param([string]$Filter, [string]$RenderDir)
    $project = Join-Path (Split-Path $PSScriptRoot -Parent) "PadForge.Tests\PadForge.Tests.csproj"
    if (-not (Test-Path -LiteralPath $project)) {
        Write-Host "  !! the test project is not beside this script ($project)" -ForegroundColor Red
        return -1
    }
    $scale = 1.5
    if ($script:hwnd) { $scale = Get-WindowScale }
    $renderLog = Join-Path $RenderDir "dotnet-test.txt"
    $wasDir = $env:PADFORGE_PAGE_RENDER_DIR
    $wasScale = $env:PADFORGE_PAGE_RENDER_SCALE
    $exit = -1
    try {
        $env:PADFORGE_PAGE_RENDER_DIR = $RenderDir
        $env:PADFORGE_PAGE_RENDER_SCALE = ([double]$scale).ToString([System.Globalization.CultureInfo]::InvariantCulture)
        $run = Start-Process -FilePath "dotnet" -NoNewWindow -PassThru `
            -RedirectStandardOutput $renderLog -RedirectStandardError "$renderLog.err" -ArgumentList @(
            "test", "`"$project`"", "-c", "Release", "--nologo", "-v", "q",
            "--filter", $Filter)
        # The handle is read now, so the exit code can be read once the
        # process has gone. The wait is for dotnet itself: -Wait would also
        # wait for the build servers it leaves running, for minutes.
        $null = $run.Handle
        if ($run.WaitForExit(20 * 60 * 1000)) { $exit = $run.ExitCode }
        else {
            Write-Host "  !! dotnet test ran past 20 minutes and was stopped" -ForegroundColor Red
            try { $run.Kill() } catch { }
        }
    } catch {
        Write-Host "  !! dotnet test did not start: $($_.Exception.Message)" -ForegroundColor Red
    } finally {
        $env:PADFORGE_PAGE_RENDER_DIR = $wasDir
        $env:PADFORGE_PAGE_RENDER_SCALE = $wasScale
    }
    return $exit
}

# The Release Test window after a run (#588). A run needs a wheel that a
# pass polls, and the staged G29 is offline, so the build draws the window:
# PageRenderDumpPages.DrawCentering (PadForge.Tests) steps a simulated wheel
# through the test the engine runs and pictures the window with both
# releases on its chart, its three figures and its result sentence. Its
# picture of the finished run is copied under the shot's name. The frame is
# the window alone, so it shows no slot rail and does not go through Cap.
function Capture-WheelReleaseTest {
    if (-not (Want "wheel-release-test")) { return }
    Write-Host "[6.0.0] The Release Test window after a run, drawn by the build"
    $renderDir = New-RenderFolder "release-test-render"
    $exit = Invoke-BuildDrawing -Filter "FullyQualifiedName~PageRenderDumpPages.DrawCentering" -RenderDir $renderDir
    $drawn = Join-Path $renderDir "dialog-release-test-done.png"
    if ($exit -ne 0 -or -not (Test-Path -LiteralPath $drawn)) {
        Refuse-Shots @("wheel-release-test") "the build did not draw the window (dotnet test ended with $exit, see $renderDir)"
        return
    }
    $p = Join-Path $script:OutputDir "wheel-release-test.png"
    Copy-Item -LiteralPath $drawn -Destination $p -Force
    (Get-Item -LiteralPath $p).LastWriteTime = Get-Date
    $kb = [math]::Round((Get-Item -LiteralPath $p).Length / 1024)
    Write-Host ("  >> wheel-release-test.png ({0}KB) at {1:N1} s" -f $kb, $script:RunClock.Elapsed.TotalSeconds) -ForegroundColor Green
}

# The Gyro card's Engage line on the Xbox slot's DualSense, with the rows
# that say when the gyro works: Layer, which shows because the slot holds
# the Aim shift layer, Gyro On set to While Held, Gyro On Buttons with its
# first two boxes checked, Needs, and Re-Center When Gyro Turns On. The
# picker and the boxes are worked through their own patterns. Gyro On goes
# back to Always On once the frame is taken, which drops the checked
# buttons with it. -OnPage is the full run's call, which stands on the
# slot's page. A focused run opens the slot itself, and writes the DualSense
# and the Aim layer onto it first when no staging did.
function Set-GyroOnButtons {
    param([int]$Count = 2)
    $pp = Find-UIA -Aid "PadPageView"
    $card = if ($pp) { Find-UIA -Parent $pp -Aid "GyroEngageCard" } else { $null }
    if (-not $card) { return 0 }
    $liCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::ListItem)
    $cbCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty, [System.Windows.Automation.ControlType]::CheckBox)
    $on = 0
    $names = @()
    try {
        foreach ($item in $card.FindAll($TD, $liCond)) {
            if ($on -ge $Count) { break }
            # A picker's choice is a list item too, and holds no box.
            $box = $item.FindFirst($TD, $cbCond)
            if (-not $box) { continue }
            $tp = $box.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
            if ($tp.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { $tp.Toggle() }
            $names += "$($box.Current.Name)"
            $on++
        }
    } catch {
        Write-Host "  .. Gyro On Buttons would not be checked ($($_.Exception.Message))" -ForegroundColor DarkGray
    }
    if ($on -gt 0) { Start-Sleep -Milliseconds 400; Write-Host "  Gyro On Buttons checked: $($names -join ' | ')" -ForegroundColor Green }
    return $on
}
function Capture-GyroEngage {
    param([switch]$OnPage)
    if (-not (Want "pad-gyro-engage")) { return }
    Write-Host "[6.0.0] Xbox slot: the Gyro card's Engage line"
    if (-not $OnPage) {
        if (-not $script:Staged) {
            $okG = Ensure-DeviceAssigned -DeviceNamePart "DualSense Wireless Controller" -PadIndex 0 -SlotType 0 `
                -XmlPath $PadForgeXml -ExePath $PadForgeExe
            if (-not (@($okG)[-1] -eq $true)) {
                Refuse-Shots @("pad-gyro-engage") "the DualSense was not staged on the Xbox slot"
                return
            }
            Ensure-MacrosLoaded -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        }
        if (-not (Open-SlotPage -Type 0 -Label "Xbox slot (Gyro Engage)")) {
            Refuse-Shots @("pad-gyro-engage") "the Xbox slot did not open"
            return
        }
        Dismiss-AssignBanner | Out-Null
    }
    if (-not ((Select-MappedDevice "DualSense") -and (Tab "Gyro") -and (Show-PadAnchor "pad-gyro-engage"))) {
        Refuse-Shots @("pad-gyro-engage") "the DualSense's Engage line did not come into view"
        return
    }
    if (-not (Select-PadComboItem -ComboName "Gyro On" -ItemName "While Held")) {
        Refuse-Shots @("pad-gyro-engage") "the Gyro On picker did not take While Held"
        return
    }
    # The frame is the card with buttons to choose from. The list is filled
    # when the controller's page is built (PadViewModel's constructor calls
    # ShowGyroActivationLayer). In the 6.0.0 prep it came up empty the first
    # time While Held was picked on a device with no Gyro On setting saved,
    # and filled only once the Layer picker had moved, until b2114432a built
    # it with the page. The recipe still never moves the Layer picker to get
    # its picture: an empty list is refused.
    if ((Set-GyroOnButtons -Count 2) -eq 0) {
        Refuse-Shots @("pad-gyro-engage") "Gyro On Buttons lists no button to check after While Held was picked"
        Select-PadComboItem -ComboName "Gyro On" -ItemName "Always On" | Out-Null
        Set-PadScroll "MotionSectionScroll"
        return
    }
    # The line grew by two rows, so it is framed again.
    if (Show-PadAnchor "pad-gyro-engage") { Start-Sleep -Milliseconds 600; Cap "pad-gyro-engage" }
    else { Refuse-Shots @("pad-gyro-engage") "the Engage line did not come back into view" }
    if (-not (Select-PadComboItem -ComboName "Gyro On" -ItemName "Always On")) {
        $script:StateFailures += "Gyro On did not go back to Always On"
        Write-Host "  !! Gyro On did not go back to Always On" -ForegroundColor Red
    }
    Set-PadScroll "MotionSectionScroll"
}

# The DualShock 3's Gyro card, its Devices row and its Details card (v4). The
# DS3 rides slot 1 ALONE for these shots, so the Xbox pad, the wheel and the
# anchoring DualSense come off the slot first (the Gyro group and the Details
# card follow the selected device either way, but a solo slot makes the
# selection deterministic). A device already off the slot stays off, so the
# tail, whose source pickers took the Xbox pad and the wheel off before it,
# and the focused pass, which calls it last because it changes the slot, run
# the same steps.
$script:Ds3Shots = @("pad-ds3-gyro", "devices-ds3", "devices-dossier")
function Capture-Ds3Shots {
    if (@($script:Ds3Shots | Where-Object { Want $_ }).Count -eq 0) { return }
    Nav "Devices"; Start-Sleep -Milliseconds 600
    foreach ($other in @("Xbox Series X GIP", "Logitech G29", "DualSense Wireless Controller")) {
        Assert-Staged (Assign-DeviceToSlot -DeviceNamePart $other -SlotNumberLabel "1" -Unassign) "unassigning $other from slot 1" | Out-Null
    }
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "DualShock 3" -SlotNumberLabel "1") "assigning DualShock 3 to slot 1" | Out-Null
    Start-Sleep -Milliseconds 800
    if (Want "pad-ds3-gyro") {
        if (Open-SlotPage -Type 0 -Label "Xbox slot (DS3)") {
            Select-MappedDevice "DualShock 3" | Out-Null
            if (Tab "Gyro") { Start-Sleep -Milliseconds 700; Cap "pad-ds3-gyro" }
            else { Refuse-Shots @("pad-ds3-gyro") "the Gyro tab is not on the DS3's page" }
        } else { Refuse-Shots @("pad-ds3-gyro") "the Xbox slot's page did not open" }
    }
    Nav "Devices"; Start-Sleep -Milliseconds 700
    if (Select-DeviceByName36 "DualShock 3") {
        Cap "devices-ds3"
        # The Details card (Devices.md): the DS3's is a rich example, a bridged
        # Bluetooth path with the Link and Serial Number rows. Details folds to a
        # line at the foot of the panel (#574), so it is opened and brought into
        # view for the frame, and closed after.
        if (Want "devices-dossier") {
            $details = Find-UIA -Aid "Devices_Details"
            $opened = $false
            try {
                $details.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Expand()
                $opened = $true
                Start-Sleep -Milliseconds 500
            } catch {}
            if ($opened -and (Scroll-PaneToAnchor -Anchor "Copy Details")) { Cap "devices-dossier" }
            else { Refuse-Shots @("devices-dossier") "the Details card never opened in view" }
            if ($opened) { try { $details.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern).Collapse() } catch {} }
        }
        ScrollPane -Clicks 40
    } else {
        Refuse-Shots @(@("devices-ds3", "devices-dossier") | Where-Object { Want $_ }) "the DualShock 3's row was not found"
    }
    Close-DeviceFolds
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "DualShock 3" -SlotNumberLabel "1" -Unassign) "unassigning DualShock 3 from slot 1" | Out-Null
}

# The interface in 112 languages (#505, #590): the Language list open on the
# languages' own names, then Settings laid out right to left in Arabic.
# Every anchor this script finds is English, so the shots run late in either
# pass. Only the colorways come after them, which pick by English names once
# the list is back on American English, and in the focused pass the
# DualShock 3's frames too. The list goes back to American English at once,
# and a run that cannot put it back saves no more shots.
$script:LanguageShots = @("settings-language-list", "settings-language-rtl")
function Find-LanguageCombo {
    $page = Find-UIA -Aid "SettingsPageView"
    if (-not $page) { return $null }
    $cbL = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ComboBox)
    foreach ($cb in (Find-AllSafe $page $cbL)) {
        try {
            $icp = $cb.GetCurrentPattern([System.Windows.Automation.ItemContainerPattern]::Pattern)
            if ($icp.FindItemByProperty($null, [System.Windows.Automation.AutomationElement]::NameProperty, "English (United States)")) { return $cb }
        } catch {}
    }
    return $null
}
# Picks a combo box's row by the name it reads under, and reads the choice
# back: a language by its own name, a colorway by its display name. A list
# realizes only the rows in view (the language list holds 112), so the row
# is found through the list's item container and realized before it is
# selected.
function Select-ComboItem {
    param($Combo, [string]$Name)
    $expL = $null
    try { $expL = $Combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern); $expL.Expand() } catch { return $false }
    Start-Sleep -Milliseconds 700
    try {
        $icp = $Combo.GetCurrentPattern([System.Windows.Automation.ItemContainerPattern]::Pattern)
        $row = $icp.FindItemByProperty($null, [System.Windows.Automation.AutomationElement]::NameProperty, $Name)
        if ($row) {
            try { $row.GetCurrentPattern([System.Windows.Automation.VirtualizedItemPattern]::Pattern).Realize() } catch {}
            Start-Sleep -Milliseconds 400
            $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
        }
    } catch { Write-Host "  .. language '$Name' by UIA failed: $($_.Exception.Message)" -ForegroundColor DarkGray }
    Start-Sleep -Milliseconds 300
    try { $expL.Collapse() } catch {}
    Start-Sleep -Milliseconds 1500
    try {
        $sel = $Combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
        return ((Get-Count $sel) -gt 0 -and $sel[0].Current.Name -eq $Name)
    } catch { return $false }
}
function Capture-LanguageShots {
    $wanted = @($script:LanguageShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[5.1.0] Settings: the language list and a right-to-left layout"
    if (-not (Open-SettingsGroup "General")) { Refuse-Shots $wanted "the General group did not open"; return }
    $combo = Find-LanguageCombo
    if (-not $combo) { Refuse-Shots $wanted "the Language list was not found"; return }
    if (Want "settings-language-list") {
        $expL = $null
        try {
            $expL = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $expL.Expand(); Start-Sleep -Milliseconds 900
            Cap "settings-language-list"
        } catch { Refuse-Shots @("settings-language-list") "the Language list did not open" }
        try { $expL.Collapse() } catch {}
        Start-Sleep -Milliseconds 500
    }
    if (Want "settings-language-rtl") {
        $arabic = -join ([char[]]@(0x0627, 0x0644, 0x0639, 0x0631, 0x0628, 0x064A, 0x0629))
        $switchedAt = Get-Date
        if (Select-ComboItem $combo $arabic) {
            # The switch saves 2 s later, and Cap waits out the message.
            [void](Wait-SettingsSaved -Since $switchedAt -TimeoutMs 5000)
            Cap "settings-language-rtl"
        } else { Refuse-Shots @("settings-language-rtl") "Arabic could not be selected" }
        $back = Find-LanguageCombo
        if (-not $back) { $back = $combo }
        if (-not (Select-ComboItem $back "English (United States)")) {
            $script:ViewUnknown = $true
            $script:StateFailures += "the interface did not go back to English after settings-language-rtl"
            Write-Host "  !! the interface is not back in English. No more PadForge shots are saved." -ForegroundColor Red
        }
        Start-Sleep -Milliseconds 600
    }
}

# --- The web controller's pages ----------------------------------------------
# One row per page: the home page, four layouts and the custom builder. A
# page the web controller gains is one more row. Wait is the most a page may
# take to finish drawing. Cap-Web takes the frame as soon as it holds still.
# These were a separate script (capture_web.ps1) and a two-page copy of it
# here, and the copy's address probe fell behind the script's twice, so four
# of the six shipped stale in 5.0.0. One recipe now serves both passes.
$script:WebShots = @(
    @{ Name = 'web-landing';    Path = '/';                                  Wait = 9000;  W = 430;  H = 932 },
    @{ Name = 'web-controller'; Path = '/controller.html?layout=xbox360';    Wait = 12000 },
    @{ Name = 'web-dualsense';  Path = '/controller.html?layout=dualsense';  Wait = 12000 },
    @{ Name = 'web-steamdeck';  Path = '/controller.html?layout=steamdeck';  Wait = 12000 },
    @{ Name = 'web-switch2pro'; Path = '/controller.html?layout=switch2pro'; Wait = 12000 },
    @{ Name = 'web-custom';     Path = '/custom.html';                       Wait = 10000 }
)
$script:EdgePath = "C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe"
if (-not (Test-Path $script:EdgePath)) { $script:EdgePath = "C:\Program Files\Microsoft\Edge\Application\msedge.exe" }
# A temporary Edge profile, so the owner's own browser profile is never
# touched. STEP 4 deletes it.
$script:EdgeProfile = Join-Path $env:TEMP "PadForge_EdgeCapture"

# The browser process of the Edge this run started, while one is up.
$script:EdgePid = 0

# True while an Edge runs on a temporary profile: Chromium's browser
# process holds the profile's lockfile open, exclusively, for as long as it
# runs. Measured 2026-10-23: the file is free 0.3 to 0.6 s after the browser
# process is stopped, and no Edge process of the profile is left by then.
function Test-CaptureEdgeUp {
    param([string]$Folder = $script:EdgeProfile)
    $lock = Join-Path $Folder "lockfile"
    if (-not (Test-Path -LiteralPath $lock)) { return $false }
    try {
        $fs = [System.IO.File]::Open($lock, 'Open', 'ReadWrite', 'None')
        $fs.Close()
        return $false
    } catch { return $true }
}

# Ends the Edge this run started: its browser process, whose renderers and
# helpers then exit on their own, and a wait for the profile to come free.
# An Edge the run lost track of, from a run that stopped mid-page, is found
# by the profile on its command line. That lookup goes through CIM, since
# Process objects carry no CommandLine on Windows PowerShell 5.1, and one
# CIM query took 8 to 9 s with 49 Edge processes up (2026-10-23), so it runs
# only when the profile is still held. Three of them a page made each web
# page take 26 s.
function Stop-CaptureEdge {
    if ($script:EdgePid) {
        Stop-Process -Id $script:EdgePid -Force -EA SilentlyContinue
        $script:EdgePid = 0
    }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ((Test-CaptureEdgeUp) -and $sw.ElapsedMilliseconds -lt 3000) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50 }
    if (-not (Test-CaptureEdgeUp)) { return }
    Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" -EA SilentlyContinue |
        Where-Object { $_.CommandLine -like "*PadForge_EdgeCapture*" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -EA SilentlyContinue }
    $sw.Restart()
    while ((Test-CaptureEdgeUp) -and $sw.ElapsedMilliseconds -lt 3000) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50 }
}

# True when the URL answers HTTP 200. curl.exe, not Invoke-WebRequest: the
# server's certificate is self-signed, curl -k accepts it, and Windows
# PowerShell 5.1's client cannot finish that handshake.
function Probe-Web {
    param([string]$Url)
    $code = & curl.exe -sk -o NUL -w '%{http_code}' --connect-timeout 2 --max-time 4 $Url 2>$null
    return ($code -eq '200')
}

# The server's base address, or nothing when no address answers. It serves
# https on loopback and on each LAN address (measured 2026-10-23: 200 from
# https://localhost:8080 and from every LAN address). Loopback goes first;
# the LAN addresses follow for a build that binds them alone. Link-local
# addresses are skipped, since no server binds them and each costs a
# timeout.
function Get-WebBase {
    param([int]$Port = 8080)
    $webHosts = @('localhost')
    try {
        $webHosts += @(Get-NetIPAddress -AddressFamily IPv4 -EA SilentlyContinue |
            Where-Object { $_.IPAddress -ne '127.0.0.1' -and $_.IPAddress -notlike '169.254.*' } |
            Select-Object -ExpandProperty IPAddress)
    } catch { }
    foreach ($webHost in $webHosts) {
        foreach ($scheme in @('https', 'http')) {
            if (Probe-Web "${scheme}://${webHost}:${Port}/") { return "${scheme}://${webHost}:${Port}" }
        }
    }
    return $null
}

# The same address for a recipe that needs one. A server that answers on no
# address gets one fresh PadForge process, which starts it, and up to 30 s to
# listen. -Minimized puts that process's window aside, as the caller had it.
function Wait-WebBase {
    param([switch]$Minimized)
    $base = Get-WebBase
    if ($base) { return $base }
    Write-Host "  .. the web controller answered on no address, so PadForge restarts" -ForegroundColor Yellow
    Reset-PadForgeUia -ExePath $PadForgeExe | Out-Null
    if ($Minimized) { [Win32]::ShowWindow([IntPtr]$script:hwnd, 6) | Out-Null }
    $listen = [System.Diagnostics.Stopwatch]::StartNew()
    while (-not $base -and $listen.Elapsed.TotalSeconds -lt 30) {
        $base = Get-WebBase
        if (-not $base) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 500 }
    }
    return $base
}

# One page in Edge's app mode, photographed once it has finished drawing.
# The page draws its layout after its WebSocket connects, so the frame is
# taken when it has held still for half a second, at most WaitMs after the
# launch. A window whose title is a host name or an error is Edge's own
# error page, since the served pages set a real title: refused, never saved.
function Cap-Web {
    param([string]$Url, [string]$Name, [int]$WaitMs = 12000, [int]$Width = 1280, [int]$Height = 720)
    if (-not (Want $Name)) { return $false }
    Stop-CaptureEdge
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    # Started from this elevated run, Edge starts itself again unelevated
    # and the process started here exits, so the window is looked for, not
    # taken from that process: the window of an msedge.exe process that
    # started from now on. Its browser process is the one Stop-CaptureEdge
    # stops.
    $launchedAt = [DateTime]::UtcNow.AddMilliseconds(-500)
    Start-Process $script:EdgePath "--user-data-dir=`"$($script:EdgeProfile)`" --no-first-run --disable-sync --disable-session-crashed-bubble --disable-features=msEdgeSyncService,msEdgeAccountSSO --no-default-browser-check --ignore-certificate-errors --allow-insecure-localhost --test-type --app=$Url"
    $edge = $null
    $ehwnd = [IntPtr]::Zero
    while (-not $edge -and $sw.ElapsedMilliseconds -lt $WaitMs) {
        $edgeId = 0
        $ehwnd = [UiSettle]::NewEdgeWindow($launchedAt, [ref]$edgeId)
        if ($ehwnd -ne [IntPtr]::Zero) {
            $script:EdgePid = $edgeId
            $edge = Get-Process -Id $edgeId -EA SilentlyContinue
        }
        if (-not $edge) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50 }
    }
    if (-not $edge) {
        Refuse-Shots @($Name) "no Edge window opened for $Url"
        Stop-CaptureEdge
        return $false
    }
    # DWM draws a see-through border round the window and rounds its
    # corners, so whatever sits behind the window shows in its outer pixels:
    # the 6.1.0 run's web frames carried specks of the desktop down their
    # edges. The window is made $edgeInset px larger on each side and the
    # frame taken $edgeInset px inside its visible frame, so the frame keeps
    # its size and holds Edge's own pixels alone. A corner's radius is 8 px
    # at 100 percent and 16 at 200, and 6 px in clears both the border and
    # a 16 px arc.
    $edgeInset = 6
    [Win32]::SetWindowPos($ehwnd, [IntPtr]::Zero, 200, 200, ($Width + 2 * $edgeInset), ($Height + 2 * $edgeInset), 0x0040) | Out-Null  # SWP_SHOWWINDOW
    [Win32]::ForceFG($ehwnd)
    # The pointer off the Edge window, so no control of the page shows its
    # hover state and Edge opens no tooltip: parked on its title bar, it
    # opened the tab title's tooltip over the page's top right in
    # web-landing of the 6.1.0 retake. It rests 40 px right of the window,
    # or left of it when the screen ends first, outside the frame. The
    # stillness wait below outlasts any fade.
    $er0 = New-Object Win32+RECT
    if ([Win32]::GetWindowRect($ehwnd, [ref]$er0)) {
        $scr = [System.Windows.Forms.Screen]::FromHandle([IntPtr]$ehwnd).Bounds
        $px = if (($er0.Right + 40) -lt $scr.Right) { $er0.Right + 40 } else { [math]::Max($scr.Left, $er0.Left - 40) }
        [Win32]::MoveTo([int]$px, [int]($er0.Top + 20))
    }
    # The served pages set a title of their own ("PadForge - Controller"), so
    # a page whose window carries one has loaded. Its layout images arrive
    # over its WebSocket a moment later: the frame is then taken once the
    # page has held still for 400 ms, or after 3 s for a page that animates.
    $title = ""
    while ($sw.ElapsedMilliseconds -lt $WaitMs) {
        $edge.Refresh()
        $title = $edge.MainWindowTitle
        if ($title -like "PadForge*") { break }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
    }
    [void][UiSettle]::WaitStable($ehwnd, 3000, 400)
    $edge.Refresh()
    $title = $edge.MainWindowTitle
    if ($title -match '^\s*localhost' -or $title -match '^\s*(\d{1,3}\.){3}\d{1,3}' -or
        $title -match "can't be reached" -or $title -match 'refused' -or $title -match 'not private') {
        Refuse-Shots @($Name) "Edge shows an error page (title '$title')"
        Stop-CaptureEdge
        return $false
    }
    # GetWindowRect counts the invisible resize border, so a frame taken
    # from it carries about 11 px of whatever sits behind the window down
    # its left and bottom edges. DWM's extended frame bounds
    # (DWMWA_EXTENDED_FRAME_BOUNDS, 9) is the visible frame. capture_web.ps1
    # took it this way, and the frames of 2026-10-23 that came from this
    # recipe before it did showed the desktop down two edges.
    $er = New-Object Win32+RECT
    $erSize = [System.Runtime.InteropServices.Marshal]::SizeOf([type][Win32+RECT])
    if ([Win32]::DwmGetWindowAttribute($ehwnd, 9, [ref]$er, $erSize) -ne 0) {
        [Win32]::GetWindowRect($ehwnd, [ref]$er) | Out-Null
    }
    $er.Left += $edgeInset; $er.Top += $edgeInset; $er.Right -= $edgeInset; $er.Bottom -= $edgeInset
    $ew = $er.Right - $er.Left; $eh = $er.Bottom - $er.Top
    if ($ew -le 100 -or $eh -le 100) {
        Refuse-Shots @($Name) "the Edge window is ${ew}x${eh}"
        Stop-CaptureEdge
        return $false
    }
    $bmp = New-Object System.Drawing.Bitmap($ew, $eh)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($er.Left, $er.Top, 0, 0, [System.Drawing.Size]::new($ew, $eh))
    $g.Dispose()
    $p = Join-Path $script:OutputDir "$Name.png"
    $bmp.Save($p, [System.Drawing.Imaging.ImageFormat]::Png)
    $bmp.Dispose()
    $kb = [math]::Round((Get-Item $p).Length / 1024)
    Write-Host ("  >> {0}.png ({1}KB) at {2:N1} s, title '{3}'" -f $Name, $kb, $script:RunClock.Elapsed.TotalSeconds, $title) -ForegroundColor Green
    Stop-CaptureEdge
    return $true
}

# Every web shot asked for. PadForge steps aside, minimized, while Edge is
# in front, and comes back restored (SW_RESTORE, maximized again) whatever
# happens: ForceFG's SW_SHOW leaves a minimized window minimized, and on
# 2026-10-23 every recipe after the web shots clicked a minimized window
# and saved nothing.
function Capture-WebShots {
    $wanted = @($script:WebShots | Where-Object { Want $_.Name })
    if ($wanted.Count -eq 0) { return }
    Write-Host "  web controller pages: $(($wanted | ForEach-Object { $_.Name }) -join ', ')"
    try {
        [Win32]::ShowWindow([IntPtr]$script:hwnd, 6) | Out-Null  # SW_MINIMIZE
        $base = Wait-WebBase -Minimized
        if (-not $base) {
            $listening = @(netstat -ano | Select-String ":8080 .*LISTENING").Count
            Refuse-Shots @($wanted | ForEach-Object { $_.Name }) "the web controller answered on no address (sockets listening on 8080: $listening)"
            return
        }
        Write-Host "  web controller at $base" -ForegroundColor Cyan
        foreach ($s in $wanted) {
            $w = if ($s.ContainsKey('W')) { $s.W } else { 1280 }
            $h = if ($s.ContainsKey('H')) { $s.H } else { 720 }
            [void](Cap-Web -Url "$base$($s.Path)" -Name $s.Name -WaitMs $s.Wait -Width $w -Height $h)
        }
    } finally {
        Stop-CaptureEdge
        if ([Win32]::IsIconic([IntPtr]$script:hwnd)) { [Win32]::ShowWindow([IntPtr]$script:hwnd, 9) | Out-Null }
        [Win32]::ForceFG($script:hwnd)
        Start-Sleep -Milliseconds 300
    }
}

# --- The page a phone opens for Remote Play ----------------------------------
# One row per picture of /play, the page a phone or another PC opens to see
# and play this PC (PadForge 7). It is the page the running PadForge serves,
# with its own scripts and the run's theme, in an Edge that has no window. The
# picture is taken through the browser's DevTools port, so none of it crosses
# the screen, and PadForge's own window stays as it was.
#
# The PC at the other end is a stand-in ($script:PlayStandIns). In that
# browser alone it takes the place of the page's two sockets and of its video
# connection: it lets the device in at once, or asks first, and sends a scene.
# One scene is a race, a picture of our own beside this script (Get-PlayRace).
# The other is a desktop with this run's own dashboard.png on it, so nobody's
# game and nobody's desktop is in a frame. PadForge never sees a device, so Remote Play's list,
# its card and the rail stay as they are.
#   On      the shape of the device, a row of $script:PlayDevices
#   Scene   drive or desk
#   State   what the page's body says once it is ready. playing by itself.
#   First   what the PC answers first. It allows the device by itself.
#   Kept    what the browser kept of the page's settings
#   Press   one click on the picture, as a computer's browser wants one
#           before it plays sound. The page asks for it until then.
#   Do      what is pressed before the picture, by the page's own buttons
#   Typing  the height of the phone's own keyboard. A browser on a PC has
#           none, so the stand-in draws plain keys in its place.
#   Shows   what must be true of the page, or the picture is refused
$script:PlayShots = @(
    @{ Name = 'remote-play-page-start';       On = 'upright';  State = 'idle'; Kept = @{ view = @{ playOnOpen = $false } }; Shows = "!at('act').hidden" },
    @{ Name = 'remote-play-page-waiting';     On = 'upright';  State = 'waiting'; First = 'waiting'; Shows = "at('title').textContent.length > 0" },
    @{ Name = 'remote-play-phone';            On = 'sideways'; Scene = 'drive'; Shows = "padShown() && inSight('padButton') && inSight('keyButton') && inSight('menuButton')" },
    @{ Name = 'remote-play-phone-upright';    On = 'upright';  Scene = 'drive'; Shows = "padShown() && inSight('menuButton')" },
    @{ Name = 'remote-play-menu';             On = 'tablet';   Scene = 'drive'; Do = @('menuButton'); Shows = "inSight('pcName') && inSight('fsMount')" },
    @{ Name = 'remote-play-menu-upright';     On = 'upright';  Scene = 'drive'; Do = @('menuButton'); Shows = "inSight('pcName')" },
    @{ Name = 'remote-play-touchpad';         On = 'sideways'; Scene = 'desk'; Kept = @{ view = @{ touch = 'touchpad' } }; Do = @('padButton'); Shows = "!padShown() && inSight('menuButton')" },
    @{ Name = 'remote-play-keyboard';         On = 'upright';  Scene = 'desk'; Do = @('menuButton', 'keysOpen'); Typing = 350; Shows = "!at('keys').hidden && inSight('keys')" },
    @{ Name = 'remote-play-keyboard-sideways'; On = 'sideways'; Scene = 'desk'; Do = @('keyButton'); Typing = 200; Shows = "!at('keys').hidden && inSight('keys')" },
    @{ Name = 'remote-play-computer';         On = 'computer'; Scene = 'drive'; Press = $true; Shows = "!padShown() && inSight('menuButton') && at('note').hidden" },
    @{ Name = 'remote-play-computer-menu';    On = 'computer'; Scene = 'desk'; Do = @('menuButton'); Shows = "inSight('pcName') && inSight('fsMount')" }
)
# The devices: the room the page gets, in its own pixels, and how many of the
# picture's pixels stand in one of them. The phone is held upright or sideways
# with the page in full screen, where the browser's bars are gone.
$script:PlayDevices = @{
    'upright'  = @{ W = 412;  H = 915; Scale = 2.625; Phone = $true }
    'sideways' = @{ W = 915;  H = 412; Scale = 2.625; Phone = $true }
    'tablet'   = @{ W = 1180; H = 820; Scale = 2;     Phone = $true }
    'computer' = @{ W = 1280; H = 800; Scale = 1.5;   Phone = $false }
}
# What the page is told it runs on, so that it names its device as a phone's
# browser would.
$script:PlayAgent = @{
    userAgent = 'Mozilla/5.0 (Linux; Android 16; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/143.0.0.0 Mobile Safari/537.36'
    platform = 'Linux armv81'
    userAgentMetadata = @{ platform = 'Android'; platformVersion = '16.0.0'; architecture = ''; model = 'Pixel 8'; mobile = $true }
}
# A temporary Edge profile of its own, which STEP 4 deletes.
$script:PlayProfile = Join-Path $env:TEMP "PadForge_EdgePlay"
# The Edge with no window while one is up: its DevTools port and the address
# of its browser.
$script:PlayEdge = $null

$script:PlayStandIns = @'
(function () {
    var how = window.how = __HOW__;
    var W = 1920, H = how.tall || 1080, frame = 0;
    var canvas = document.createElement('canvas'), c = canvas.getContext('2d');
    var still = document.createElement('canvas'), s = still.getContext('2d');
    canvas.width = still.width = W; canvas.height = still.height = H;
    function fill(color, points) {
        s.fillStyle = color; s.beginPath();
        points.forEach(function (p, i) { if (i) s.lineTo(p[0], p[1]); else s.moveTo(p[0], p[1]); });
        s.closePath(); s.fill();
    }
    function down(y0, y1, stops) {
        var g = s.createLinearGradient(0, y0, 0, y1);
        stops.forEach(function (t) { g.addColorStop(t[0], t[1]); });
        return g;
    }
    function box(x, y, w, h, r, color) { s.fillStyle = color; s.beginPath(); s.roundRect(x, y, w, h, r); s.fill(); }
    function word(text, x, y, size, color) {
        s.font = '700 ' + size + 'px "Segoe UI", sans-serif'; s.textAlign = 'center'; s.textBaseline = 'middle';
        s.fillStyle = color; s.fillText(text, x, y);
    }

    // The desktop: PadForge's own window over it, as this run took it, or a
    // plain window where the run has no frame yet.
    function desk(picture) {
        var bar = 54, i;
        s.fillStyle = down(0, H, [[0, '#1d5fa8'], [1, '#e9c9a0']]); s.fillRect(0, 0, W, H);
        if (picture) s.drawImage(picture, 0, 0, W, H - bar);
        else {
            box(340, 120, 1180, 700, 14, '#f6f8fb'); box(340, 120, 1180, 56, 14, '#26303d');
            for (i = 0; i < 9; i++) box(400, 230 + i * 58, 420 + (i * 7 % 5) * 130, 18, 9, '#5a6675');
        }
        s.fillStyle = '#141a24'; s.fillRect(0, H - bar, W, bar);
        for (i = 0; i < 6; i++) box(W / 2 - 150 + i * 52, H - bar + 13, 28, 28, 7, ['#4aa3ff', '#e5b53a', '#7ac74f', '#d5526a', '#c9ced6', '#8a63d2'][i]);
        word('10:24 AM', W - 78, H - bar / 2, 20, '#e6eaf0');
        // The PC's pointer, which the touchpad moves.
        var px = W * 0.56, py = H * 0.4, arrow = [[0, 0], [0, 40], [9, 31], [16, 46], [23, 43], [16, 28], [29, 28]].map(function (q) { return [px + q[0], py + q[1]]; });
        fill('#ffffff', arrow); s.strokeStyle = '#10151f'; s.lineWidth = 2.5; s.stroke();
    }
    if (how.scene === 'desk') {
        desk(null);
        if (how.picture) { var own = new Image(); own.onload = function () { desk(own); window.sceneReady = true; }; own.src = how.picture; }
        else window.sceneReady = true;
    } else if (how.scene === 'drive') {
        var race = new Image(); race.onload = function () { s.drawImage(race, 0, 0, W, H); window.sceneReady = true; }; race.src = how.picture;
    } else window.sceneReady = true;
    window.sceneAsPng = function () { return still.toDataURL('image/png'); };
    // One pixel changes at each turn, so the stream goes on.
    function show() { c.drawImage(still, 0, 0); c.fillStyle = 'rgba(255,255,255,0.02)'; c.fillRect((frame++) % W, 0, 1, 1); }
    show(); setInterval(show, 100);

    // The two sockets of the page: the PC allows this device at once, or asks
    // first, answers the offer, and says where its pointer is.
    function Socket(url) {
        var me = this;
        me.url = url; me.readyState = 0; me.bufferedAmount = 0; me.pad = url.indexOf('/play/pad') >= 0;
        setTimeout(function () { me.readyState = 1; if (me.onopen) me.onopen({}); }, 5);
    }
    Socket.OPEN = 1;
    Socket.prototype.close = function () { this.readyState = 3; };
    Socket.prototype.hear = function (m) {
        var me = this;
        setTimeout(function () { if (me.readyState === 1) me.onmessage({ data: JSON.stringify(m) }); }, 5);
    };
    Socket.prototype.send = function (text) {
        if (this.pad) return;
        var m = JSON.parse(text);
        if (m.type === 'ask') this.hear({ type: how.first || 'allowed', input: true, pc: 'STUDY-PC', seconds: 60, resume: 'r1', pad: 'd1', view: {},
            displays: [{ id: '\\\\.\\DISPLAY1', width: 2560, height: 1440, main: true }, { id: '\\\\.\\DISPLAY2', width: 1920, height: 1080, main: false }] });
        if (m.type === 'offer') this.hear({ type: 'answer', turn: m.turn, sdp: 'x' });
        if (m.type === 'pointer') this.hear({ type: 'pointer', shown: true, x: 32768, y: 32768 });
    };
    window.WebSocket = Socket;
    var began = performance.now();
    function stats() {
        var now = performance.now(), came = Math.round((now - began) * 0.06);
        return Promise.resolve(new Map([['v', { type: 'inbound-rtp', timestamp: now, framesReceived: came, framesDecoded: came, nackCount: 0, packetsLost: 0 }]]));
    }
    window.RTCPeerConnection = function () { this.connectionState = 'new'; this.line = { state: 'connected', onstatechange: null }; };
    window.RTCPeerConnection.prototype = {
        addTransceiver: function () { },
        createOffer: function () { return Promise.resolve({ type: 'offer', sdp: 'a=rtpmap:102 H264/90000\r\n' }); },
        setLocalDescription: function (o) { this.localDescription = o; return Promise.resolve(); },
        setRemoteDescription: function () { this.ontrack({ streams: [this.stream = canvas.captureStream(20)] }); return Promise.resolve(); },
        getReceivers: function () { return [{ transport: this.line, getStats: stats }]; },
        close: function () { }
    };
    if (how.computer) Object.defineProperty(navigator, 'maxTouchPoints', { get: function () { return 0; } });
    if (how.kept) localStorage.setItem('padforge_play', JSON.stringify(how.kept)); else localStorage.removeItem('padforge_play');

    // What the recipe asks of the page.
    window.at = function (id) { return document.getElementById(id); };
    window.inSight = function (id) {
        var r = at(id).getBoundingClientRect();
        return r.width > 0 && r.height > 0 && r.top >= 0 && r.left >= 0 && r.bottom <= innerHeight + 1 && r.right <= innerWidth + 1;
    };
    window.padShown = function () {
        return !at('pad').classList.contains('away') && [].some.call(document.querySelectorAll('#pad .widget'), function (w) { return w.getBoundingClientRect().width > 0; });
    };

    // The phone's own keyboard, which a browser on a PC does not have: plain
    // keys in the room it takes, and the height the browser then reports.
    var view = new EventTarget(), taken = 0;
    Object.defineProperties(view, {
        width: { get: function () { return innerWidth; } }, height: { get: function () { return innerHeight - taken; } },
        offsetTop: { value: 0 }, offsetLeft: { value: 0 }, pageTop: { value: 0 }, scale: { value: 1 }
    });
    Object.defineProperty(window, 'visualViewport', { value: view });
    window.phoneKeyboard = function (height) {
        taken = height;
        var board = document.body.appendChild(document.createElement('div'));
        board.style.cssText = 'position:fixed;left:0;right:0;bottom:0;z-index:9;height:' + height + 'px;box-sizing:border-box;padding:10px 4px 26px;background:#202329;display:flex;flex-direction:column;gap:9px';
        ['1234567890', 'qwertyuiop', 'asdfghjkl', '\u21E7zxcvbnm\u232B', '\u2423'].forEach(function (keys) {
            var line = board.appendChild(document.createElement('div'));
            line.style.cssText = 'flex:1;display:flex;justify-content:center;gap:5px';
            keys.split('').forEach(function (k) {
                var key = line.appendChild(document.createElement('div')), wide = k === '\u2423', side = k === '\u21E7' || k === '\u232B';
                key.textContent = wide ? '' : k;
                key.style.cssText = 'flex:0 0 ' + (wide ? '58%' : side ? '13%' : '8.6%') + ';display:flex;align-items:center;justify-content:center;border-radius:6px;background:' + (side ? '#31353d' : '#454a54') + ';color:#e8eaed;font:20px "Segoe UI",sans-serif';
            });
        });
        view.dispatchEvent(new Event('resize'));
    };
})();
'@

# One command to a page over its DevTools socket, and the text of the reply.
# The reply is matched by its number: whatever else the browser says in the
# meantime is read over. An error or no reply in time throws, and the shot it
# was for is refused by name.
function Invoke-PlayPage {
    param($Page, [string]$Method, $With = @{}, [int]$TimeoutMs = 15000)
    $Page.Turn++
    $stop = New-Object System.Threading.CancellationTokenSource($TimeoutMs)
    try {
        $bytes = [System.Text.Encoding]::UTF8.GetBytes((@{ id = $Page.Turn; method = $Method; params = $With } | ConvertTo-Json -Depth 8 -Compress))
        [void]$Page.Socket.SendAsync([System.ArraySegment[byte]]::new($bytes), [System.Net.WebSockets.WebSocketMessageType]::Text, $true, $stop.Token).GetAwaiter().GetResult()
        $head = '{"id":' + $Page.Turn + ','
        do {
            $whole = New-Object System.IO.MemoryStream
            do {
                $part = $Page.Socket.ReceiveAsync([System.ArraySegment[byte]]::new($Page.Buffer), $stop.Token).GetAwaiter().GetResult()
                $whole.Write($Page.Buffer, 0, $part.Count)
            } until ($part.EndOfMessage)
            $reply = [System.Text.Encoding]::UTF8.GetString($whole.ToArray())
        } until ($reply.StartsWith($head))
    } finally { $stop.Dispose() }
    if ($reply.StartsWith($head + '"error"')) { throw "$Method was refused: $reply" }
    return $reply
}

# The value of an expression in the page.
function Read-PlayPage {
    param($Page, [string]$Expression)
    $reply = Invoke-PlayPage $Page 'Runtime.evaluate' @{ expression = $Expression; returnByValue = $true; awaitPromise = $true; userGesture = $true }
    $said = ($reply | ConvertFrom-Json).result
    if ($said.PSObject.Properties['exceptionDetails']) { throw "the page's script failed: $reply" }
    if ($said.result.PSObject.Properties['value']) { return $said.result.value }
    return $null
}

# Waits until an expression in the page is true.
function Wait-PlayPage {
    param($Page, [string]$Expression, [int]$TimeoutMs = 12000)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt $TimeoutMs) {
        if ((Read-PlayPage $Page $Expression) -eq $true) { return $true }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50
    }
    return $false
}

function Connect-PlayPage {
    param([string]$Url)
    $socket = New-Object System.Net.WebSockets.ClientWebSocket
    $stop = New-Object System.Threading.CancellationTokenSource(10000)
    try { [void]$socket.ConnectAsync([Uri]$Url, $stop.Token).GetAwaiter().GetResult() } finally { $stop.Dispose() }
    return @{ Socket = $socket; Turn = 0; Buffer = (New-Object byte[] 65536) }
}

# Starts the Edge with no window. It writes its DevTools port into its
# profile, which also finds it when Edge, started from this elevated run,
# starts itself again unelevated.
function Start-PlayEdge {
    Stop-PlayEdge
    $portFile = Join-Path $script:PlayProfile "DevToolsActivePort"
    if (Test-Path -LiteralPath $portFile) { Remove-Item -LiteralPath $portFile -Force -EA SilentlyContinue }
    Start-Process $script:EdgePath "--headless=new --remote-debugging-port=0 --user-data-dir=`"$($script:PlayProfile)`" --no-first-run --no-default-browser-check --disable-sync --disable-background-networking --disable-component-update --disable-extensions --disable-features=msEdgeSidebarV2,msEdgeSyncService,msEdgeAccountSSO,Translate --mute-audio --hide-scrollbars --use-angle=d3d11 --autoplay-policy=no-user-gesture-required --force-prefers-reduced-motion --ignore-certificate-errors --allow-insecure-localhost about:blank"
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($sw.ElapsedMilliseconds -lt 15000) {
        $lines = @(Get-Content -LiteralPath $portFile -EA SilentlyContinue)
        if ((Get-Count $lines) -ge 2) {
            $script:PlayEdge = @{ Port = [int]$lines[0]; Browser = "ws://127.0.0.1:$($lines[0])$($lines[1])" }
            return $true
        }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50
    }
    return $false
}

# Ends it by its own command, and one the run lost track of by the profile on
# its command line, as Stop-CaptureEdge does.
function Stop-PlayEdge {
    if ($script:PlayEdge) {
        try { [void](Invoke-PlayPage (Connect-PlayPage $script:PlayEdge.Browser) 'Browser.close') } catch { }
        $script:PlayEdge = $null
    }
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ((Test-CaptureEdgeUp $script:PlayProfile) -and $sw.ElapsedMilliseconds -lt 5000) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50 }
    if (-not (Test-CaptureEdgeUp $script:PlayProfile)) { return }
    Get-CimInstance Win32_Process -Filter "Name='msedge.exe'" -EA SilentlyContinue |
        Where-Object { $_.CommandLine -like "*PadForge_EdgePlay*" } |
        ForEach-Object { Stop-Process -Id $_.ProcessId -Force -EA SilentlyContinue }
    $sw.Restart()
    while ((Test-CaptureEdgeUp $script:PlayProfile) -and $sw.ElapsedMilliseconds -lt 3000) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 50 }
}

# A new page of that Edge in the shape of a device. A phone and a tablet have
# a phone's browser and touch, but for -NoTouch, and a computer has neither.
function New-PlayPage {
    param($Device, [switch]$NoTouch)
    $made = (& curl.exe -s -X PUT --max-time 10 "http://127.0.0.1:$($script:PlayEdge.Port)/json/new?about:blank" | Out-String) | ConvertFrom-Json
    $page = Connect-PlayPage $made.webSocketDebuggerUrl
    # A script for each new document runs only while this is on.
    [void](Invoke-PlayPage $page 'Page.enable')
    $wide = $Device.W -gt $Device.H
    [void](Invoke-PlayPage $page 'Emulation.setDeviceMetricsOverride' @{
            width = $Device.W; height = $Device.H; deviceScaleFactor = $Device.Scale; mobile = $Device.Phone
            screenOrientation = @{ type = $(if ($wide) { 'landscapePrimary' } else { 'portraitPrimary' }); angle = $(if ($wide) { 90 } else { 0 }) } })
    if ($Device.Phone) {
        [void](Invoke-PlayPage $page 'Emulation.setUserAgentOverride' $script:PlayAgent)
        if (-not $NoTouch) { [void](Invoke-PlayPage $page 'Emulation.setTouchEmulationEnabled' @{ enabled = $true; maxTouchPoints = 5 }) }
    }
    return $page
}

# The picture of a page, with every pixel the page drew.
function Save-PlayPage {
    param($Page, [string]$Name)
    $reply = Invoke-PlayPage $Page 'Page.captureScreenshot' @{ format = 'png' } 30000
    # Not through ConvertFrom-Json, which refuses a reply this long.
    $from = $reply.IndexOf('"data":"')
    if ($from -lt 0) { throw "the browser gave no picture" }
    $from += 8
    $png = [Convert]::FromBase64String($reply.Substring($from, $reply.IndexOf('"', $from) - $from))
    $p = Join-Path $script:OutputDir "$Name.png"
    [System.IO.File]::WriteAllBytes($p, $png)
    Write-Host ("  >> {0}.png ({1}KB) at {2:N1} s" -f $Name, [math]::Round($png.Length / 1024), $script:RunClock.Elapsed.TotalSeconds) -ForegroundColor Green
}

# The window on the drawn desktop: this run's own dashboard.png, which the
# folder of the frames holds by the time a pass comes here. Nothing when it
# does not, and the scene then draws a plain window. The desktop's height
# gives the frame its own shape above a taskbar of 54.
function Get-PlayDesktop {
    $file = Join-Path $script:OutputDir "dashboard.png"
    if (-not (Test-Path -LiteralPath $file)) { return @{ Picture = ''; Tall = 1200 } }
    $whole = [System.Drawing.Image]::FromFile($file)
    try {
        $tall = [int][math]::Round(1920 * $whole.Height / $whole.Width)
        $small = New-Object System.Drawing.Bitmap(1920, $tall)
        $g = [System.Drawing.Graphics]::FromImage($small)
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.DrawImage($whole, 0, 0, 1920, $tall)
        $g.Dispose()
        $out = New-Object System.IO.MemoryStream
        $small.Save($out, [System.Drawing.Imaging.ImageFormat]::Jpeg)
        $small.Dispose()
        return @{ Picture = 'data:image/jpeg;base64,' + [Convert]::ToBase64String($out.ToArray()); Tall = $tall + 54 }
    } finally { $whole.Dispose() }
}

# The race on the other PC. In the second picture the game's own display keeps
# out of the way of the pad that a phone or a tablet lays over the picture.
function Get-PlayRace {
    param([bool]$UnderPad)
    $file = Join-Path $PSScriptRoot $(if ($UnderPad) { 'capture-race-pad.jpg' } else { 'capture-race.jpg' })
    return 'data:image/jpeg;base64,' + [Convert]::ToBase64String([System.IO.File]::ReadAllBytes($file))
}

# Gives a page its stand-in and opens /play in it. How is what the stand-in
# reads: the scene, the PC's first answer and what the browser kept.
function Open-PlayScene {
    param($Page, [string]$Base, $How)
    if ($How['scene'] -eq 'desk') {
        $desk = Get-PlayDesktop
        $How['picture'] = $desk.Picture
        $How['tall'] = $desk.Tall
    }
    if ($How['scene'] -eq 'drive') { $How['picture'] = Get-PlayRace ([bool]$How['underPad']) }
    [void](Invoke-PlayPage $Page 'Page.addScriptToEvaluateOnNewDocument' @{ source = $script:PlayStandIns.Replace('__HOW__', ($How | ConvertTo-Json -Depth 6 -Compress)) })
    [void](Invoke-PlayPage $Page 'Page.navigate' @{ url = "$Base/play" })
}

function Capture-PlayPageShots {
    $wanted = @($script:PlayShots | Where-Object { Want $_.Name })
    if ($wanted.Count -eq 0) { return }
    Write-Host "  Remote Play's page: $(($wanted | ForEach-Object { $_.Name }) -join ', ')"
    $base = Wait-WebBase
    if (-not $base) {
        Refuse-Shots @($wanted | ForEach-Object { $_.Name }) "PadForge's web server answered on no address"
        return
    }
    if (-not (Probe-Web "$base/play")) {
        Refuse-Shots @($wanted | ForEach-Object { $_.Name }) "$base/play does not answer, so Remote Play is off in the staged settings"
        return
    }
    try {
        if (-not (Start-PlayEdge)) {
            Refuse-Shots @($wanted | ForEach-Object { $_.Name }) "Edge gave no DevTools port"
            return
        }
        foreach ($s in $wanted) {
            $device = $script:PlayDevices[$s.On]
            $how = @{ computer = (-not $device.Phone) }
            foreach ($k in @('Scene', 'First', 'Kept')) { if ($s.ContainsKey($k)) { $how[$k.ToLowerInvariant()] = $s[$k] } }
            $how['underPad'] = $s.On -in @('sideways', 'tablet')
            $state = if ($s.ContainsKey('State')) { $s.State } else { 'playing' }
            $page = $null
            try {
                $page = New-PlayPage $device
                Open-PlayScene $page $base $how
                $ready = "!!document.body && document.body.dataset.state === '$state'"
                if ($state -eq 'playing') { $ready += " && at('picture').videoWidth > 0 && window.sceneReady === true" }
                if (-not (Wait-PlayPage $page $ready)) {
                    Refuse-Shots @($s.Name) "the page never got to '$state'. It says '$(Read-PlayPage $page "document.body ? document.body.dataset.state : ''")'"
                    continue
                }
                if ($s.ContainsKey('Press')) {
                    foreach ($half in @('mousePressed', 'mouseReleased')) {
                        [void](Invoke-PlayPage $page 'Input.dispatchMouseEvent' @{ type = $half; x = $device.W / 2; y = $device.H / 2; button = 'left'; clickCount = 1 })
                    }
                }
                if ($s.ContainsKey('Do')) {
                    foreach ($id in $s.Do) {
                        [void](Read-PlayPage $page "at('$id').click()")
                        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 150
                    }
                }
                if ($s.ContainsKey('Typing')) { [void](Read-PlayPage $page "phoneKeyboard($($s.Typing))") }
                # The page's own pictures and type, and then a moment for its
                # layout, which follows the size of the video.
                [void](Read-PlayPage $page "Promise.all([document.fonts.ready].concat([].map.call(document.images, function (i) { return i.complete || i.decode().catch(function () { }); }))).then(function () { return true; })")
                Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 600
                if (-not (Wait-PlayPage $page $s.Shows 3000)) {
                    Refuse-Shots @($s.Name) "the page is not as the picture needs it: $($s.Shows)"
                    continue
                }
                Save-PlayPage $page $s.Name
            } catch {
                Refuse-Shots @($s.Name) "the page could not be taken: $($_.Exception.Message)"
            } finally {
                if ($page) {
                    try { [void](Invoke-PlayPage $page 'Page.close') } catch { }
                    $page.Socket.Dispose()
                }
            }
        }
    } finally {
        Stop-PlayEdge
    }
}

# Waits for a note of PadForge's on the screen to go: who started to watch, a
# device that connected, a new profile. A note stands at the lower edge of
# the screen, over the window, for up to twice the Overlays page's Duration,
# which is 10 s at most. It is the one window PadForge shows beside its own
# while no dialog and no card is open.
function Wait-NoteGone {
    param([int]$TimeoutMs = 22000)
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ((Find-PadForgeWindow -Retries 1 -DelayMs 1) -ne [IntPtr]::Zero) {
        if ($sw.ElapsedMilliseconds -gt $TimeoutMs) {
            Write-Host "  !! a second window of PadForge stayed on the screen, so the next frame may show it" -ForegroundColor Yellow
            return
        }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 100
    }
}

# Somebody asks to watch this PC, and then watches it (PadForge 7). Here
# /play opens for real, in the Edge with no window and with no stand-in, as a
# phone's browser. It is told of no touch: a device without touch gets no
# pad, so it brings no controller and the rail keeps its seven. PadForge puts
# up its card, which is answered through UI Automation with its box to
# remember the device left empty. The picture then goes to that Edge alone and
# is never saved. At the end the device is stopped, and a card nobody
# answered is refused, so nothing of it stays.
#   remote-play-card           the card that asks, over Remote Play's page
#   remote-play-watching       the card Watching Now on that page
#   remote-play-watching-mark  the title bar's mark, on another page
# The mark hides on Remote Play's own page and on Home, which say it
# themselves, so the card and the mark never share a frame. The tray icon's
# red dot lies in the taskbar, outside PadForge's window.
function Capture-RemotePlayLive {
    $wanted = @(@("remote-play-card", "remote-play-watching", "remote-play-watching-mark") | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[7.0.0] Remote Play: a device asks, and watches"
    if (-not (Wait-WebBase)) {
        Refuse-Shots $wanted "PadForge's web server answered on no address"
        return
    }
    # The address of the network this PC goes out by, as a phone at home
    # would open it, so the card names no virtual switch. Loopback is last.
    $address = $null
    $hosts = @(Get-NetRoute -DestinationPrefix '0.0.0.0/0' -AddressFamily IPv4 -EA SilentlyContinue |
        Sort-Object { $_.RouteMetric + $_.InterfaceMetric } |
        ForEach-Object { Get-NetIPAddress -InterfaceIndex $_.InterfaceIndex -AddressFamily IPv4 -EA SilentlyContinue } |
        Select-Object -ExpandProperty IPAddress) + @('localhost')
    foreach ($h in $hosts) { if (Probe-Web "https://${h}:8080/play") { $address = "https://${h}:8080/play"; break } }
    if (-not $address) {
        Refuse-Shots $wanted "/play does not answer, so Remote Play is off in the staged settings"
        return
    }
    $says = "document.body ? document.body.dataset.state : ''"
    $top = "See and hear this PC on another device and play from there. Nothing to install on it."
    $page = $null
    try {
        if (-not (Open-Extra "RemotePlay")) { Refuse-Shots $wanted "the Remote Play page did not open"; return }
        if (-not (Start-PlayEdge)) { Refuse-Shots $wanted "Edge gave no DevTools port"; return }
        $page = New-PlayPage $script:PlayDevices['upright'] -NoTouch
        [void](Invoke-PlayPage $page 'Page.navigate' @{ url = $address })
        if (-not (Wait-PlayPage $page "($says) === 'waiting'" 20000)) {
            Refuse-Shots $wanted "the page at $address never asked. It says '$(Read-PlayPage $page $says)'"
            return
        }
        $card = Find-PadForgeWindow -Title "Waiting for You"
        if ($card -eq [IntPtr]::Zero) { Refuse-Shots $wanted "the card that asks did not come up"; return }
        [void](Show-ExtraAnchors -Anchors @($top) -At 0.12)
        Cap "remote-play-card"
        $cardEl = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$card)
        $allow = Find-UIA -Parent $cardEl -Aid "RequestCard_Allow"
        $watching = @($wanted | Where-Object { $_ -ne "remote-play-card" })
        if (-not $allow) { if ($watching.Count) { Refuse-Shots $watching "the card has no Allow button" }; return }
        if ($watching.Count -eq 0) { return }
        $allow.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        if (-not (Wait-PlayPage $page "($says) === 'playing'" 20000)) {
            Refuse-Shots $watching "no picture reached the browser. The page says '$(Read-PlayPage $page $says)'"
            return
        }
        # PadForge has said on the screen who watches since Allow was pressed.
        Wait-NoteGone
        if (Want "remote-play-watching") {
            if (-not (Find-UIA -Name "Stop and Block")) { Write-Host "  !! the card Watching Now has no Stop and Block button" -ForegroundColor Yellow }
            if (Show-ExtraAnchors -Anchors @($top, "Watching Now", "Connect a Phone, Tablet or PC") -At 0.12) { Cap "remote-play-watching" }
            else { Refuse-Shots @("remote-play-watching") "the card Watching Now never framed" }
        }
        if (Want "remote-play-watching-mark") {
            Nav "Devices"; Start-Sleep -Milliseconds 900
            if (Find-UIA -Aid "Main_WatchedMark") { Cap "remote-play-watching-mark" }
            else { Refuse-Shots @("remote-play-watching-mark") "the title bar shows no mark while a device watches" }
        }
    } finally {
        $left = Find-PadForgeWindow -Title "Waiting for You" -Retries 1
        if ($left -ne [IntPtr]::Zero) {
            $deny = Find-UIA -Parent ([System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$left)) -Aid "RequestCard_Deny"
            if ($deny) { try { $deny.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { } }
        }
        if ($page) {
            if (Open-Extra "RemotePlay") {
                $stop = Find-UIA -Aid "RemotePlay_StopAll"
                if ($stop) { try { $stop.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() } catch { } }
            }
            $page.Socket.Dispose()
        }
        Stop-PlayEdge
        Start-Sleep -Milliseconds 800
        if (Find-UIA -Name "Watching Now") {
            $script:StateFailures += "the browser of the Remote Play shots still watches this PC"
            Write-Host "  !! the browser of the Remote Play shots still watches this PC" -ForegroundColor Red
        }
    }
}

# Another PC on this one (PadForge 7): the window that shows it, that window
# in full screen, and the paired PC to watch on the Remote Play page. They
# need a second PC that is on and linked, and one PC cannot be its own, so
# the build draws them, as it draws the Release Test window:
# PageRenderDumpPages.DrawWatchShots (PadForge.Tests) builds the real window
# and page in the capture's theme. What the other PC shows are the two
# scenes of Remote Play's page (Save-PlayScenes), so no game and nobody's
# desktop is in them. The frames show the window or the page alone, so they
# have no slot rail and do not go through Cap.
function Capture-WatchShots {
    $wanted = @(@("remote-play-watch-window", "remote-play-watch-fullscreen", "remote-play-watch-card") | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[7.0.0] Another PC on this one, drawn by the build"
    $renderDir = New-RenderFolder "watch-render"
    Save-PlayScenes $renderDir
    $exit = Invoke-BuildDrawing -Filter "FullyQualifiedName~PageRenderDumpPages.DrawWatchShots" -RenderDir $renderDir
    foreach ($shot in $wanted) {
        $drawn = Join-Path $renderDir "$shot.png"
        if ($exit -ne 0 -or -not (Test-Path -LiteralPath $drawn)) {
            Refuse-Shots @($shot) "the build did not draw it (dotnet test ended with $exit, see $renderDir)"
            continue
        }
        $p = Join-Path $script:OutputDir "$shot.png"
        Copy-Item -LiteralPath $drawn -Destination $p -Force
        (Get-Item -LiteralPath $p).LastWriteTime = Get-Date
        Write-Host ("  >> {0}.png ({1}KB) at {2:N1} s" -f $shot, [math]::Round((Get-Item -LiteralPath $p).Length / 1024), $script:RunClock.Elapsed.TotalSeconds) -ForegroundColor Green
    }
}

# The two scenes of Remote Play's page as files, watch-desk.png and
# watch-drive.png, for the pictures the build draws. The build draws a plain
# desktop where one is missing.
function Save-PlayScenes {
    param([string]$Folder)
    $base = Wait-WebBase
    if (-not $base) { Write-Host "  !! PadForge's web server answered on no address, so the other PC shows a plain desktop" -ForegroundColor Yellow; return }
    try {
        if (-not (Start-PlayEdge)) { Write-Host "  !! Edge gave no DevTools port, so the other PC shows a plain desktop" -ForegroundColor Yellow; return }
        foreach ($scene in @('desk', 'drive')) {
            $page = New-PlayPage $script:PlayDevices['computer']
            try {
                Open-PlayScene $page $base @{ computer = $true; scene = $scene }
                if (-not (Wait-PlayPage $page "window.sceneReady === true")) { throw "the scene was not drawn" }
                $reply = Invoke-PlayPage $page 'Runtime.evaluate' @{ expression = 'sceneAsPng()'; returnByValue = $true } 30000
                $from = $reply.IndexOf('data:image/png;base64,')
                if ($from -lt 0) { throw "the page gave no picture" }
                $from += 22
                [System.IO.File]::WriteAllBytes((Join-Path $Folder "watch-$scene.png"), [Convert]::FromBase64String($reply.Substring($from, $reply.IndexOf('"', $from) - $from)))
            } finally { $page.Socket.Dispose() }
        }
    } catch {
        Write-Host "  !! a scene for the other PC failed, so it shows a plain desktop: $($_.Exception.Message)" -ForegroundColor Yellow
    } finally {
        Stop-PlayEdge
    }
}

# --- The colorway gallery ----------------------------------------------------
# One scene per colorway, taken on the same seven-slot topology as every
# other frame: the scene changes only the slot of its family, its HIDMaestro
# profile and its 3D appearance, in a copy of the staged settings (the
# snapshot STEP 0 to 2b leave for targeted runs). A colorway the app gains is
# one more row. Fam and App are the SlotModel3DAppearances pair
# ("DualSense=SpiderMan2"), Name the colorway as the 3D view's picker lists
# it (the AppearanceNames entry beside App in ControllerModel<Fam>.cs, which
# CaptureHarnessSetupTests holds the table to), Type the
# VirtualControllerType of the slot that wears it, Profile the profile the
# 3D view renders (InputManager.GetDefaultProfileId). Spider-Man 2 leads: it is the owner's
# chosen top shot. Each scene replaces the settings the run staged, so the
# colorways run last in the full run. In the focused pass only the
# DualShock 3's frames come after them, since those change slot 1. They
# were a separate script until 2026-10-23 (capture_colorways.ps1), which
# wrote a one-slot copy of the owner's settings, so its frames showed one
# controller in the sidebar where the rest of the gallery shows seven.
$script:ColorwayScenes = @(
    @{ Shot = "colorway-dualsense-spiderman2";  Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "SpiderMan2"; Name = "Spider-Man 2" },
    @{ Shot = "colorway-dualsense-ffxvi";       Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "FFXVI"; Name = "Final Fantasy XVI" },
    @{ Shot = "colorway-dualsense-cosmicred";   Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "CosmicRed"; Name = "Cosmic Red" },
    @{ Shot = "colorway-dualsense-novapink";    Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "NovaPink"; Name = "Nova Pink" },
    @{ Shot = "colorway-dualsense-cobalt";      Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "DeepEarthCobalt"; Name = "Deep Earth Cobalt Blue" },
    @{ Shot = "colorway-dualsense-volcanic";    Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "DeepEarthVolcanic"; Name = "Deep Earth Volcanic Red" },
    @{ Shot = "colorway-dualsense-graycamo";    Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "GrayCamo"; Name = "Gray Camouflage" },
    @{ Shot = "colorway-dualsense-sterling";    Type = 1; Profile = "dualsense-composite"; Fam = "DualSense";  App = "DeepEarthSterling"; Name = "Deep Earth Sterling Silver" },
    @{ Shot = "colorway-xbox-halo";             Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "HaloInfinite"; Name = "Halo Infinite" },
    @{ Shot = "colorway-xbox-starfield";        Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Starfield"; Name = "Starfield" },
    @{ Shot = "colorway-xbox-stellarshift";     Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "StellarShift"; Name = "Stellar Shift" },
    @{ Shot = "colorway-xbox-porsche";          Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Porsche75th"; Name = "Porsche 75th Anniversary" },
    @{ Shot = "colorway-xbox-velocitygreen";    Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "VelocityGreen"; Name = "Velocity Green" },
    @{ Shot = "colorway-xbox-remix";            Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Remix"; Name = "Remix Special Edition" },
    @{ Shot = "colorway-xbox-daystrike";        Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "DaystrikeCamo"; Name = "Daystrike Camo" },
    @{ Shot = "colorway-xbox-sonic";            Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Sonic"; Name = "Sonic the Hedgehog Limited Edition" },
    @{ Shot = "colorway-xbox-razer";            Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Razer"; Name = "Razer Limited Edition" },
    @{ Shot = "colorway-xbox-captainamerica";   Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "CaptainAmerica"; Name = "Captain America Limited Edition" },
    @{ Shot = "colorway-xbox-bobafett";         Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "BobaFett"; Name = "Boba Fett Limited Edition" },
    @{ Shot = "colorway-xbox-mandalorian";      Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Mandalorian"; Name = "The Mandalorian Beskar Edition" },
    @{ Shot = "colorway-xbox-stormtrooper";     Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Stormtrooper"; Name = "Stormtrooper Limited Edition" },
    @{ Shot = "colorway-xbox-darthvader";       Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "DarthVader"; Name = "Darth Vader Limited Edition" },
    @{ Shot = "colorway-xbox-squadrons";        Type = 0; Profile = "xbox-series-xs-bt"; Fam = "XboxSeries"; App = "Squadrons"; Name = "Star Wars: Squadrons" }
)

# Writes a scene onto the staged settings and restarts PadForge on it,
# maximized: a colorway on its family's slot (-Scene), the staged settings
# without the slot of one type (-DropType), or the staged settings as they
# are (neither). The scene starts from the staged settings each time (the
# snapshot, or the settings file when a run saved none), so every other
# slot, device and assignment is the one the rest of the gallery shows. THE TRAP that cost three runs of
# wrong images: the slot arrays and the app flags live under PadForgeSettings
# > AppSettings, never at the root, where they are ignored duplicates. The
# slot type alone does not choose the model: SlotProfileIds picks the
# HIDMaestro profile the preview renders (a PlayStation slot whose profile was
# still switch-pro captured a Switch Pro in every shot).
function Write-StagedScene {
    param([string]$BaseXmlPath, [string]$XmlPath, [string]$ExePath, $Scene = $null, [int]$DropType = -1,
          [hashtable]$SlotProfiles = @{}, [switch]$NoSlots)
    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone
    try {
        $sx = Read-SettingsXml $BaseXmlPath
        $app = $sx.DocumentElement.SelectSingleNode("AppSettings")
        if (-not $app) { throw "AppSettings node missing from $BaseXmlPath" }
        $created = @($app.SelectNodes("SlotCreated/*"))
        $types = @($app.SelectNodes("SlotControllerTypes/*"))
        $slotOf = {
            param([int]$type)
            for ($i = 0; $i -lt [math]::Min($created.Count, $types.Count); $i++) {
                if ("$($created[$i].InnerText)".Trim() -eq "true" -and "$($types[$i].InnerText)".Trim() -eq "$type") { return $i }
            }
            return -1
        }
        $what = "the staged settings"
        if ($DropType -ge 0) {
            $drop = & $slotOf $DropType
            if ($drop -lt 0) { throw "no created slot of type $DropType in $BaseXmlPath" }
            $created[$drop].InnerText = "false"
            $what = "the staged settings without slot $drop (type $DropType)"
        }
        if ($NoSlots) {
            foreach ($c in $created) { $c.InnerText = "false" }
            $what = "the staged settings with no controller"
        }
        foreach ($profType in @($SlotProfiles.Keys)) {
            $profSlot = & $slotOf ([int]$profType)
            if ($profSlot -lt 0) { throw "no created slot of type $profType in $BaseXmlPath" }
            $ids = $app.SelectSingleNode("SlotProfileIds")
            if (-not $ids) { $ids = $sx.CreateElement("SlotProfileIds"); [void]$app.AppendChild($ids) }
            while ($ids.ChildNodes.Count -lt 16) {
                $e = $sx.CreateElement("Id")
                [void]$e.SetAttribute("nil", "http://www.w3.org/2001/XMLSchema-instance", "true")
                [void]$ids.AppendChild($e)
            }
            $ids.ChildNodes[$profSlot].RemoveAttribute("nil", "http://www.w3.org/2001/XMLSchema-instance")
            $ids.ChildNodes[$profSlot].InnerText = "$($SlotProfiles[$profType])"
            $what = "the staged settings, slot $profSlot on $($SlotProfiles[$profType])"
        }
        if ($Scene) {
        $slot = & $slotOf ([int]$Scene.Type)
        if ($slot -lt 0) { throw "no created slot of type $($Scene.Type) in $BaseXmlPath" }
        $what = "slot $slot, $($Scene.Fam)=$($Scene.App) on $($Scene.Profile)"
        # One element per slot, sixteen in all, in both arrays.
        foreach ($pair in @(@("SlotProfileIds", "Id"), @("SlotModel3DAppearances", "Appearance"))) {
            $arr = $app.SelectSingleNode($pair[0])
            if (-not $arr) { $arr = $sx.CreateElement($pair[0]); [void]$app.AppendChild($arr) }
            while ($arr.ChildNodes.Count -lt 16) {
                $e = $sx.CreateElement($pair[1])
                if ($pair[0] -eq "SlotProfileIds") { [void]$e.SetAttribute("nil", "http://www.w3.org/2001/XMLSchema-instance", "true") }
                [void]$arr.AppendChild($e)
            }
            $cell = $arr.ChildNodes[$slot]
            if ($pair[0] -eq "SlotProfileIds") {
                $cell.RemoveAttribute("nil", "http://www.w3.org/2001/XMLSchema-instance")
                $cell.InnerText = $Scene.Profile
            } else {
                $cell.InnerText = "$($Scene.Fam)=$($Scene.App)"
            }
        }
        }
        $setNode = {
            param($name, $value)
            $node = $app.SelectSingleNode($name)
            if (-not $node) { $node = $sx.CreateElement($name); [void]$app.AppendChild($node) }
            $node.InnerText = $value
        }
        # The 3D view (the colorways are the point), English.
        & $setNode "Use2DControllerView" "false"
        & $setNode "StartMinimized" "false"
        & $setNode "Language" "en"
        $kept = Save-SettingsXml $sx $XmlPath
        Write-Host "  scene: $what (the file before that write: $kept)"
    } catch {
        Write-Host "  !! scene write failed: $($_.Exception.Message)" -ForegroundColor Red
        Start-Process $ExePath
        $back = Wait-PadForgeReady
        if ($back) { $script:proc = $back; $script:hwnd = $back.MainWindowHandle; Reset-KnownState; $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd) }
        return $false
    }
    Start-Process $ExePath
    $pr = Wait-PadForgeReady
    if (-not $pr) { Write-Host "  !! PadForge did not come back up" -ForegroundColor Red; return $false }
    $script:proc = $pr
    $script:hwnd = $pr.MainWindowHandle
    Reset-KnownState
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd)
    [Win32]::ShowWindow([IntPtr]$script:hwnd, 3) | Out-Null  # SW_MAXIMIZE, as STEP 2 sets every frame
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 700
    return $true
}

# Every colorway asked for, chosen in the 3D view's own colorway picker on
# the staged seven slots, the way a user picks one. One restart puts each
# family's slot on the profile its colorways render (the PlayStation slot
# leaves the full run on a DualShock 3 preset, which has no colorways), then
# each colorway is one pick and one frame. A restart per colorway took about
# 30 s each. The slot's page opens through its sidebar entry, selected by
# pattern and never clicked (Open-SlotPage). A colorway the picker will not
# select is refused, which leaves the previous good file in place. The
# frames show the finish, so the picture's tags and leader lines, on as a
# page opens since PadForge 6, are turned off for a family's frames and on
# again after: the 6.0.0 run's frames had lines drawn across every finish.
function Capture-Colorways {
    $wanted = @($script:ColorwayScenes | Where-Object { Want $_.Shot })
    if ($wanted.Count -eq 0) { return }
    $base = if (Test-Path $script:SnapshotXml) { $script:SnapshotXml } else { $PadForgeXml }
    # The scene starts from the staged settings, so the file is copied aside
    # first: the scene write replaces it.
    $stagedCopy = Join-Path $logDir "colorway-base.xml"
    Copy-Item $base $stagedCopy -Force
    $profiles = @{}
    foreach ($sc in $wanted) { $profiles[[int]$sc.Type] = $sc.Profile }
    Write-Host "  colorways: $($wanted.Count), picked in the 3D view on the seven staged slots"
    if (-not (Write-StagedScene -BaseXmlPath $stagedCopy -XmlPath $PadForgeXml -ExePath $PadForgeExe -SlotProfiles $profiles)) {
        Refuse-Shots @($wanted | ForEach-Object { $_.Shot }) "the families' slots could not be staged"
        return
    }
    # The post-start save's status line fades while the slot opens and the
    # first colorway is picked. Cap waits out what is left of it.
    foreach ($type in @($wanted | ForEach-Object { [int]$_.Type } | Select-Object -Unique)) {
        $family = @($wanted | Where-Object { [int]$_.Type -eq $type })
        $shots = @($family | ForEach-Object { $_.Shot })
        if (-not (Open-SlotPage -Type $type -Label "colorway slot (type $type)")) { Refuse-Shots $shots "the slot's page did not open"; continue }
        Dismiss-AssignBanner | Out-Null
        Tab "Preview" | Out-Null
        $picker = Find-UIA -Aid "AppearancePicker"
        if (-not $picker) { Refuse-Shots $shots "the slot's 3D view shows no colorway picker"; continue }
        Wait-ModelStill -CeilingMs 3000
        # A toggle that did not read off may have been pressed, so the
        # overlay's state is unknown, as when it does not come back on.
        if (-not (Set-AnnotationOverlay -On $false)) {
            $script:AnnotationUnknown = $true
            Refuse-Shots $shots "the 3D view's tags would not turn off"
            continue
        }
        foreach ($sc in $family) {
            if (-not (Select-ComboItem $picker $sc.Name)) {
                Refuse-Shots @($sc.Shot) "the picker would not select '$($sc.Name)'"
                continue
            }
            # The model and its textures load off the UI thread: the frame
            # is done once the controller view has held still for 300 ms.
            Wait-ModelStill -CeilingMs 4000
            Cap $sc.Shot
        }
        if (-not (Set-AnnotationOverlay -On $true)) {
            $script:AnnotationUnknown = $true
            $script:StateFailures += "the 3D view's tags did not come back on after the colorways"
            Write-Host "  !! the 3D view's tags did not come back on after the colorways. No more PadForge shots are saved until PadForge restarts." -ForegroundColor Red
        }
    }
}

# Add a Controller (#574), with every other type in the sidebar and every
# tile enabled. VR allows one slot (SettingsManager.MaxVrSlots), so with the
# staged VR slot in place its tile is dimmed, and on a fresh file the sidebar
# is empty. The scene drops the staged VR slot, the frame is checked against
# one slot fewer, and the staged settings come back for every recipe after
# this one. The staged scene
# assigns every pad, so the dialog shows no Driven By. The shot keeps the
# popup's file name, which the README and the site link.
function Capture-AddController {
    if (-not (Want "add-controller-popup")) { return }
    Write-Host "  Add a Controller"
    $base = if (Test-Path $script:SnapshotXml) { $script:SnapshotXml } else { $PadForgeXml }
    $stagedCopy = Join-Path $logDir "popup-base.xml"
    Copy-Item $base $stagedCopy -Force
    # VirtualControllerType.Vr (PadForge.Engine/Common/VirtualControllerTypes.cs).
    $vrType = 6
    if (-not (Write-StagedScene -BaseXmlPath $stagedCopy -XmlPath $PadForgeXml -ExePath $PadForgeExe -DropType $vrType)) {
        Refuse-Shots @("add-controller-popup") "its scene could not be staged"
        return
    }
    Wait-AfterRestartSave
    $savedSlots = $script:ExpectedSlots
    try {
        if ($savedSlots -gt 0) { $script:ExpectedSlots = $savedSlots - 1 }
        $add = Find-SidebarEntry "Add Controller"
        if (-not $add) { Refuse-Shots @("add-controller-popup") "no Add Controller entry in the sidebar"; return }
        Click-El $add -Label "Add Controller" -Delay 600 | Out-Null
        if (-not (Find-InAddController (Find-AddControllerDialog) "AddVrBtn")) {
            Refuse-Shots @("add-controller-popup") "Add a Controller did not open"
            return
        }
        Start-Sleep -Milliseconds 300
        Cap "add-controller-popup" -AllowModal
    } finally {
        [System.Windows.Forms.SendKeys]::SendWait("{ESC}")
        $script:ExpectedSlots = $savedSlots
        [void](Write-StagedScene -BaseXmlPath $stagedCopy -XmlPath $PadForgeXml -ExePath $PadForgeExe)
    }
}

# Home's first page (#574), which shows while no controller exists: the
# staged settings with every slot taken out, and back after. The rail check
# is told to expect no slot for the frame. The card names the capture
# machine's first connected game controller that no controller uses
# (InputService.EvaluateFirstRunDevice), as the board names its DualSense,
# and reads "No controller connected" on a machine with none plugged in:
# the staged rows are offline, so the run cannot put a pad there.
function Capture-HomeFirstRun {
    if (-not (Want "home-first-run")) { return }
    Write-Host "  Home's first page"
    $base = if (Test-Path $script:SnapshotXml) { $script:SnapshotXml } else { $PadForgeXml }
    $stagedCopy = Join-Path $logDir "first-run-base.xml"
    Copy-Item $base $stagedCopy -Force
    if (-not (Write-StagedScene -BaseXmlPath $stagedCopy -XmlPath $PadForgeXml -ExePath $PadForgeExe -NoSlots)) {
        Refuse-Shots @("home-first-run") "its scene could not be staged"
        return
    }
    Wait-AfterRestartSave
    $savedSlots = $script:ExpectedSlots
    try {
        $script:ExpectedSlots = 0
        Nav "Dashboard" | Out-Null
        $card = $null
        $clock = [System.Diagnostics.Stopwatch]::StartNew()
        while (-not $card -and $clock.Elapsed.TotalSeconds -lt 8) {
            # The page's heading. Its panel and its device card carry
            # ids too, but a panel and a border have no peer to find.
            $card = Find-UIA -Aid "FirstRunTitle"
            if (-not $card) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 250 }
        }
        if (-not $card) { Refuse-Shots @("home-first-run") "Home did not show its first page"; return }
        Start-Sleep -Milliseconds 300
        Cap "home-first-run"
    } finally {
        $script:ExpectedSlots = $savedSlots
        [void](Write-StagedScene -BaseXmlPath $stagedCopy -XmlPath $PadForgeXml -ExePath $PadForgeExe)
    }
}

# Pick a family in the open Pair dialog by its exact name, then read the
# choice back. The combo has a UIA peer in the dialog's own tree
# (AutomationId FamilyCombo) and its items realize once it is expanded. The
# fallback is the combo's measured spot (0.50 W, 0.32 H of the dialog) and
# WPF's type-ahead.
function Set-PairFamily {
    param($DlgHwnd, [string]$Family, [string]$TypeAhead)
    $liC = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $fc = $null
    try {
        $dlgEl = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$DlgHwnd)
        $fc = $dlgEl.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "FamilyCombo")))
    } catch { $fc = $null }
    if ($fc) {
        try {
            $exp = $fc.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $exp.Expand(); Start-Sleep -Milliseconds 600
            $hit = $null
            foreach ($it in $fc.FindAll($TD, $liC)) { if ($it.Current.Name -eq $Family) { $hit = $it; break } }
            if ($hit) { $hit.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select() }
            Start-Sleep -Milliseconds 300
            try { $exp.Collapse() } catch {}
            Start-Sleep -Milliseconds 1000
            $sel = $fc.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ((Get-Count $sel) -gt 0 -and $sel[0].Current.Name -eq $Family) {
                Write-Host "  pair family -> $Family" -ForegroundColor Green
                return $true
            }
            Write-Host "  .. the family read back as something other than '$Family', trying the fallback" -ForegroundColor DarkGray
        } catch { Write-Host "  .. family combo by UIA failed: $($_.Exception.Message)" -ForegroundColor DarkGray }
    }
    $dr = New-Object Win32+RECT
    [Win32]::GetWindowRect([IntPtr]$DlgHwnd, [ref]$dr) | Out-Null
    [Win32]::ForceFG([IntPtr]$DlgHwnd); Start-Sleep -Milliseconds 300
    Click-At ([int]($dr.Left + 0.50 * ($dr.Right - $dr.Left))) ([int]($dr.Top + 0.32 * ($dr.Bottom - $dr.Top)))
    Start-Sleep -Milliseconds 700
    [System.Windows.Forms.SendKeys]::SendWait($TypeAhead); Start-Sleep -Milliseconds 400
    [System.Windows.Forms.SendKeys]::SendWait("{ENTER}"); Start-Sleep -Milliseconds 1000
    if ($fc) {
        try {
            $sel = $fc.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
            if ((Get-Count $sel) -gt 0 -and $sel[0].Current.Name -eq $Family) { return $true }
        } catch {}
        Write-Host "  !! the family never read back as '$Family'" -ForegroundColor Red
        return $false
    }
    # No peer to ask, so the picture is the check.
    Write-Host "  .. '$Family' picked by type-ahead, unverified" -ForegroundColor Yellow
    return $true
}

# The Pair dialog, one shot per family: Nintendo Wii, Sony DualShock 3,
# PlayStation Move / Navigation, and the two 5.0.0 families, serial
# controllers and DJI remotes. The dialog is a FluentWindow modal that holds
# the foreground when it opens, and EnumWindows is the fallback. It closes
# by WM_CLOSE, which pairs and adds nothing.
function Capture-PairDialog {
    $families = @(
        @{ Shot = "wii-pair";    Name = "Nintendo Wii";                  Type = "Nintendo" },
        @{ Shot = "ds3-pair";    Name = "Sony DualShock 3";              Type = "Sony" },
        @{ Shot = "move-pair";   Name = "PlayStation Move / Navigation"; Type = "PlayStation" },
        @{ Shot = "serial-pair"; Name = "Serial Controller (COM Port)";  Type = "Serial" },
        @{ Shot = "dji-pair";    Name = "DJI RC or RC 2 (Network)";      Type = "DJI" }
    )
    $wanted = @($families | Where-Object { Want $_.Shot })
    if ($wanted.Count -eq 0) { return }
    $wantedNames = ($wanted | ForEach-Object { $_.Shot }) -join ', '
    Write-Host "[3b] Pair dialog: $wantedNames"
    # Pair a Controller is the header's button with the Devices_Pair id
    # (#574). The dialog is modal, so it takes a click, not an Invoke.
    $pairBtn = $null
    for ($ptry = 0; $ptry -lt 4 -and -not $pairBtn; $ptry++) {
        Nav "Devices"; Start-Sleep -Milliseconds 900
        $pairBtn = Find-UIA -Aid "Devices_Pair"
        if (-not $pairBtn) { Start-Sleep -Milliseconds 600 }
    }
    if (-not $pairBtn) {
        Refuse-Shots @($wanted | ForEach-Object { $_.Shot }) "Pair button not found"
        return
    }
    # The picked device's panel stands behind the dialog, at its top, so its
    # name is not cut at the panel's edge: a recipe before this one can leave
    # it scrolled (dji-pair and ds3-pair of the 6.1.0 run).
    Set-DevicePanelScroll | Out-Null
    Click-El $pairBtn -Label "Pair" -Delay 2200 | Out-Null
    $pairDlg = Get-ForegroundDialogHwnd
    if ($pairDlg -eq [IntPtr]::Zero) { $pairDlg = Find-DialogHwndByEnum }
    if ($pairDlg -eq [IntPtr]::Zero) {
        Refuse-Shots @($wanted | ForEach-Object { $_.Shot }) "the Pair dialog did not open"
        Close-AnyModal | Out-Null
        return
    }
    foreach ($f in $wanted) {
        if (Set-PairFamily -DlgHwnd $pairDlg -Family $f.Name -TypeAhead $f.Type) { Cap $f.Shot -AllowModal }
        else { Refuse-Shots @($f.Shot) "the Pair dialog did not take the family $($f.Name)" }
    }
    Close-DialogHwnd $pairDlg
    Close-AnyModal | Out-Null
}

# Opens every More row and fold of a dialog through its expand pattern, as
# Open-PadCards opens a page's: the profile dialog keeps Polling Rate under
# its More row since PadForge 6. A picker expands too and is left alone.
function Open-DialogFolds {
    param($Dialog)
    if (-not $Dialog) { return }
    $canExpand = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::IsExpandCollapsePatternAvailableProperty, $true)
    $opened = 0
    try {
        foreach ($fold in $Dialog.FindAll($TD, $canExpand)) {
            if ($fold.Current.ControlType -ne [System.Windows.Automation.ControlType]::Group) { continue }
            $ecp = $fold.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($ecp.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Expanded) { $ecp.Expand(); $opened++ }
        }
    } catch { }
    if ($opened -gt 0) { Start-Sleep -Milliseconds 600 }
}

# The profile Edit dialog with its polling override (#365), the frame both
# passes take. The per-profile polling rate lives in that dialog, so the
# frame needs it open on a real profile. Edit is on each card's More menu
# (#574), and the built-in Default's menu has none, so the injected "Rocket
# League" card's menu is opened: its three-dot button, named "More for
# Rocket League", then the menu's Edit, found by its AutomationId. Ordinary
# FluentWindow modal: found by EnumWindows like the pair / NFC / workshop
# dialogs, closed by WM_CLOSE. Cancel, never Save: a save would rewrite the
# profile every later Profiles-page shot frames. Polling Rate is under the
# dialog's More row, which Open-DialogFolds opens without a word when it
# fails, so the row is found in the dialog before the frame is taken: the
# dialog looks right without it, and it is the one thing the frame is for.
function Capture-ProfilePollingOverride {
    if (-not (Want "profile-polling-override")) { return }
    if (-not (Open-ProfileCardMenuItem -Profile "Rocket League" -Item "Profiles_Menu_Edit")) {
        Refuse-Shots @("profile-polling-override") "Rocket League's Edit was not reached"
        return
    }
    Start-Sleep -Milliseconds 1600
    $pdDlg = Find-DialogHwndByEnum -MinW 400 -MinH 300
    if ($pdDlg -eq [IntPtr]::Zero) {
        Refuse-Shots @("profile-polling-override") "the profile dialog was not found"
        Close-AnyModal | Out-Null
        return
    }
    $pdUia = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$pdDlg)
    Write-Host "  profile dialog hwnd=$pdDlg '$($pdUia.Current.Name)'" -ForegroundColor Green
    Open-DialogFolds $pdUia
    $pdC = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    $sawPolling = $false
    foreach ($t in (Find-AllSafe $pdUia $pdC)) {
        try { if ($t.Current.Name -eq "Polling Rate") { $sawPolling = $true; break } } catch { }
    }
    Start-Sleep -Milliseconds 800
    if ($sawPolling) { Cap "profile-polling-override" -AllowModal }
    else { Refuse-Shots @("profile-polling-override") "the profile dialog shows no Polling Rate row" }
    Close-DialogHwnd $pdDlg
    Close-AnyModal | Out-Null
}

# Get Profiles (#574): the Profiles page's head button opens one window of
# three tabs, Starters, Community and Import a File. It is an ordinary modal
# FluentWindow on the dialog frame, found through EnumWindows, 680 by 568 on
# Starters and Import a File. Returns the window's handle and leaves it on the
# tab asked for (a select through the tab's SelectionItem pattern, which
# raises the radio's Checked and so changes the tab and its size), or zero.
function Open-GetProfiles {
    param([ValidateSet("Starters", "Community", "File")][string]$Tab = "Starters")
    # Nav's answer is kept out of what this function returns. With it the
    # caller got a list, True and the handle, and a list compared with zero
    # reads as found-nothing: every Get Profiles recipe of the 6.0.0 run
    # said the window had not opened and left it open.
    Nav "Profiles" | Out-Null
    Start-Sleep -Milliseconds 1000
    $gpBtn = Find-UIARetry -Aid "Profiles_GetProfiles"
    if (-not $gpBtn) { Write-Host "  !! Get Profiles button not found on Profiles" -ForegroundColor Red; return [IntPtr]::Zero }
    # A click, not an Invoke: the window is modal, and an Invoke waits until it closes.
    Click-El $gpBtn -Label "Get Profiles" -Delay 1500 | Out-Null
    $gp = Find-DialogHwndByEnum -MinW 600 -MinH 400
    if ($gp -eq [IntPtr]::Zero -or $Tab -eq "Starters") { return $gp }
    $gpUia = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$gp)
    $radio = Find-UIA -Parent $gpUia -Aid ("GetProfiles_" + $Tab)
    if (-not (Select-El $radio -Label "Get Profiles: $Tab" -Delay 900)) {
        Close-DialogHwnd $gp; Close-AnyModal | Out-Null
        return [IntPtr]::Zero
    }
    return $gp
}

# The starter profiles (#256), the first tab of Get Profiles. Its one
# shot was taken by hand on 2026-07-30 and sat there while every automated
# shot around it was renewed, until the full run's tail took it. Closed
# with Cancel, never Save: a starter save would add a profile to the capture
# settings and change every later Profiles-page shot. The tail and the
# focused pass both call it.
function Capture-StarterGallery {
    if (-not (Want "profiles-starter-gallery")) { return }
    $stDlg = Open-GetProfiles -Tab "Starters"
    if ($stDlg -eq [IntPtr]::Zero) { Refuse-Shots @("profiles-starter-gallery") "Get Profiles' window was not found"; return }
    $stUia = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$stDlg)
    Write-Host "  starter dialog hwnd=$stDlg '$($stUia.Current.Name)'" -ForegroundColor Green
    Start-Sleep -Milliseconds 900
    Cap "profiles-starter-gallery" -AllowModal
    $stBtnCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $cancelBtn = $null
    foreach ($b in $stUia.FindAll($TD, $stBtnCond)) {
        if ($b.Current.Name -eq "Cancel") { $cancelBtn = $b; break }
    }
    # Clicked at its rectangle, with the gallery brought to the front first.
    $cr = Get-Rect $cancelBtn
    if ($null -ne $cr) {
        [Win32]::SetForegroundWindow([IntPtr]$stDlg) | Out-Null
        Start-Sleep -Milliseconds 150
        Click-At ([int]($cr.X + $cr.Width / 2)) ([int]($cr.Y + $cr.Height / 2))
        Write-Host "  closed the starter gallery"
    } else {
        Write-Host "  !! the starter gallery's Cancel button has no rectangle, so the gallery may stay open" -ForegroundColor Yellow
    }
    Start-Sleep -Milliseconds 800
    Close-AnyModal | Out-Null
}

# The Workshop browser (#9), Get Profiles' Community tab: the cold tab, a
# search of Steam's store, a game's configs, a config's What Comes Across,
# and the imported profile on the Profiles page. It needs the network. Both
# passes call it: it was a block of the tail alone until the 6.0.0 prep,
# where a retake of its frames meant a second run of the whole tail. Each
# frame is on the way to the next, so every step runs whichever of the
# five was asked for, and Cap passes over the rest.
$script:WorkshopShots = @("workshop-cold", "workshop-search", "workshop-configs", "workshop-manifest", "workshop-applied")
function Click-DlgEl {
    param($DlgHwnd, [System.Windows.Automation.AutomationElement]$El, [int]$Delay = 700, [string]$Label)
    if (-not $El) { Write-Host "  !! ws NOT FOUND: $Label" -ForegroundColor Yellow; return $false }
    $r = Get-Rect $El
    if ($null -eq $r) { Write-Host "  !! ws EMPTY BOUNDS: $Label" -ForegroundColor Yellow; return $false }
    [Win32]::SetForegroundWindow([IntPtr]$DlgHwnd) | Out-Null
    Start-Sleep -Milliseconds 150
    Click-At ([int]($r.X + $r.Width / 2)) ([int]($r.Y + $r.Height / 2))
    Start-Sleep -Milliseconds $Delay
    Write-Host "  ws click '$Label'"
    return $true
}

function Capture-Workshop {
    $wanted = @($script:WorkshopShots | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "  Steam Workshop: $($wanted -join ', ')"
    $btnCondWs = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Button)
    $liCondWs = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)

    # Get Profiles opens on its Community tab (#574), the Workshop browser's
    # place now: the window grows to the large board's 1100 by 780 there.
    $wsDlg = Open-GetProfiles -Tab "Community"
    if ($wsDlg -eq [IntPtr]::Zero) {
        Refuse-Shots $wanted "Get Profiles did not open on its Community tab"
    } else {
        $wsUia = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$wsDlg)
        Write-Host "  Get Profiles hwnd=$wsDlg '$($wsUia.Current.Name)'" -ForegroundColor Green

        # 1) Cold forge (EnableCommunityConfigLookup seeded false in STEP 0).
        Start-Sleep -Milliseconds 700
        Cap "workshop-cold" -AllowModal

        # 2) Opt in from inside the dialog (flips the capture-xml copy only).
        $enableBtn = $null
        foreach ($b in $wsUia.FindAll($TD, $btnCondWs)) {
            if ($b.Current.Name -eq "Enable Community Configs") { $enableBtn = $b; break }
        }
        if (Click-DlgEl $wsDlg $enableBtn -Delay 1000 -Label "Enable Community Configs") {

            # 3) Search Sonic X Shadow Generations (live storesearch).
            $searchEdit = $wsUia.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::Edit)))
            if ($searchEdit) {
                Click-DlgEl $wsDlg $searchEdit -Delay 300 -Label "search box" | Out-Null
                try { ($searchEdit.GetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern)).SetValue("sonic x shadow generations") }
                catch { Write-Host "  !! ws search SetValue failed: $_" -ForegroundColor Yellow }
                # Debounce (500ms) + storesearch + cover art. Poll the shelf.
                $tiles = $null
                for ($w = 0; $w -lt 30; $w++) {
                    Start-Sleep -Milliseconds 1000
                    $tiles = $wsUia.FindAll($TD, $liCondWs)
                    if ($tiles.Count -gt 0) { break }
                }
                Write-Host "  ws shelf tiles: $($tiles.Count)"
                # The portrait art downloads: done once Get Profiles holds
                # still. The main window would not: its sidebar's flames and
                # polling rate move while the engine forges (Wait-ModelStill).
                [void][UiSettle]::WaitStable([IntPtr]$wsDlg, 2500, 400)
                # Select the first tile from the keyboard so the ember
                # selection ring is on for the shot (a mouse click would
                # open the game on mouse-up before we can capture).
                [Win32]::SetForegroundWindow([IntPtr]$wsDlg) | Out-Null
                Start-Sleep -Milliseconds 200
                [System.Windows.Forms.SendKeys]::SendWait("{DOWN}"); Start-Sleep -Milliseconds 600
                # An empty shelf is no picture of a search: a store search
                # that failed or never answered refuses the frame.
                if ($tiles.Count -gt 0) { Cap "workshop-search" -AllowModal }
                else { Refuse-Shots @("workshop-search") "the store search showed no game" }

                # 4) Open the game, then wait for its config list.
                [Win32]::SetForegroundWindow([IntPtr]$wsDlg) | Out-Null
                Start-Sleep -Milliseconds 200
                [System.Windows.Forms.SendKeys]::SendWait("{ENTER}")
                $cfgList = $null; $cfgRows = @()
                for ($w = 0; $w -lt 40; $w++) {
                    Start-Sleep -Milliseconds 1000
                    $cfgList = $wsUia.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
                        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "ConfigList")))
                    if ($cfgList) {
                        $cfgRows = @($cfgList.FindAll($TD, $liCondWs))
                        if ($cfgRows.Count -gt 0) { break }
                    }
                }
                Write-Host "  ws config rows: $($cfgRows.Count)"
                # The creators' names fill in: done once Get Profiles holds still.
                [void][UiSettle]::WaitStable([IntPtr]$wsDlg, 2000, 400)
                Cap "workshop-configs" -AllowModal
                if ($cfgRows.Count -eq 0) {
                    # The empty list is the frame as it stands (owner
                    # directive: no other game is put in its place). The two
                    # frames that need a config are refused.
                    Write-Host "  !! no workshop configs listed for the game (captured the state as-is; NOT substituting another game per owner directive)" -ForegroundColor Yellow
                    Refuse-Shots @("workshop-manifest", "workshop-applied") "the game lists no config"
                } else {
                    # 5) Select the top config. The dossier translates it.
                    Click-DlgEl $wsDlg $cfgRows[0] -Delay 800 -Label "config row 0" | Out-Null
                    $statEl = $null
                    for ($w = 0; $w -lt 30; $w++) {
                        Start-Sleep -Milliseconds 1000
                        $statEl = $wsUia.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
                            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "StatCleanNum")))
                        if ($statEl) { break }
                    }
                    Start-Sleep -Milliseconds 1200
                    if ($statEl) { Cap "workshop-manifest" -AllowModal }
                    else { Refuse-Shots @("workshop-manifest") "the config's What Comes Across never appeared" }

                    # 6) Save and Apply -> dialog closes, profile lands in the
                    # capture xml's Profiles and is applied.
                    $applyBtn = $null
                    foreach ($b in $wsUia.FindAll($TD, $btnCondWs)) {
                        if ($b.Current.Name -eq "Save and Apply") { $applyBtn = $b; break }
                    }
                    if (Click-DlgEl $wsDlg $applyBtn -Delay 1800 -Label "Save and Apply") {
                        if (-not [Win32]::IsWindowVisible([IntPtr]$wsDlg)) {
                            Write-Host "  ws dialog closed after import" -ForegroundColor Green
                        }
                        Nav "Profiles"; Start-Sleep -Milliseconds 1500
                        # The applied profile brings the slots of the config it
                        # came from, so this one frame's sidebar shows those
                        # and not the staged count.
                        $stagedSlots = $script:ExpectedSlots
                        $script:ExpectedSlots = 0
                        try { Cap "workshop-applied" -AllowModal } finally { $script:ExpectedSlots = $stagedSlots }
                        if (-not (Restore-DefaultProfile)) {
                            $script:StateFailures += "the Default profile and its staged slots did not come back after the Workshop import"
                            Write-Host "  !! the Default profile did not come back after the Workshop import" -ForegroundColor Red
                        }
                    } else {
                        Refuse-Shots @("workshop-applied") "the config offers no Save and Apply"
                    }
                }
            } else {
                Refuse-Shots @("workshop-search", "workshop-configs", "workshop-manifest", "workshop-applied") "Get Profiles shows no search box"
            }
        } else {
            Refuse-Shots @("workshop-search", "workshop-configs", "workshop-manifest", "workshop-applied") "the Enable Community Configs button could not be clicked"
        }
        # Close the modal if it survived any branch above.
        if ([Win32]::IsWindowVisible([IntPtr]$wsDlg)) { Close-DialogHwnd $wsDlg }
        Close-AnyModal | Out-Null
    }
}

# Loads the built-in Default profile back, which holds the staged slots. The
# Workshop recipe applies the profile it imports, and that profile carries
# only the slots of the config it came from: on 2026-10-23 every frame after
# it showed one slot in the sidebar. Every card but the active one has a
# Load button (#574), so the Load is found inside Default's own card: from
# the card's name up to the card, then its Profiles_Load. A Default card
# with no Load is the active one already. Says whether the sidebar shows the
# staged count again.
function Restore-DefaultProfile {
    Nav "Profiles" | Out-Null
    Start-Sleep -Milliseconds 800
    $name = Find-UIARetry -Name "Default" -CT ([System.Windows.Automation.ControlType]::Text)
    if (-not $name) { return $false }
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $load = $null
    $up = $name
    for ($i = 0; $i -lt 6 -and $up -and -not $load; $i++) {
        $up = $walker.GetParent($up)
        if ($up) { $load = Find-UIA -Parent $up -Aid "Profiles_Load" }
    }
    if ($load) {
        Click-El $load -Label "Load (Default)" -Delay 1200 | Out-Null
    }
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while ($clock.Elapsed.TotalSeconds -lt 15) {
        if ($script:ExpectedSlots -le 0 -or (Get-SidebarSlotCount) -eq $script:ExpectedSlots) { return $true }
        Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 250
    }
    return $false
}

# External Control (#366, #600): its card at the page's foot says in one
# line what Automation allows and has the button that opens Automation's
# page. The button is found by its AutomationId and checked to be in the
# frame, and the shot is taken. Nothing is clicked, so the run leaves the
# page as it found it.
function Capture-ExternalControl {
    ScrollContent -Clicks -40
    Start-Sleep -Milliseconds 400
    $open = Find-UIARetry -Aid "Profiles_OpenAutomation"
    if (-not $open) {
        Refuse-Shots @("profiles-external-control") "External Control card not found"
        ScrollContent -Clicks 40
        return
    }
    $extR = Get-Rect $open
    $wrEx = New-Object Win32+RECT
    [Win32]::GetWindowRect($script:hwnd, [ref]$wrEx) | Out-Null
    if ($null -ne $extR -and $extR.Y -ge ($wrEx.Top + 60) -and ($extR.Y + $extR.Height) -le ($wrEx.Bottom - 60)) {
        Cap "profiles-external-control"
    } else {
        Refuse-Shots @("profiles-external-control") "External Control card not in frame"
    }
    ScrollContent -Clicks 40
}

# A profile card's More menu (#574): the card's three-dot button, named
# "More for <profile>", opens a menu of the card's actions, and the item is
# found by its AutomationId in that menu, a window of its own outside the
# main window's tree. Says whether the item was clicked.
function Open-ProfileCardMenuItem {
    param([string]$Profile, [string]$Item)
    # Nav's answer is kept out of what this function returns (Open-GetProfiles).
    Nav "Profiles" | Out-Null
    Start-Sleep -Milliseconds 900
    $more = Find-UIARetry -Name "More for $Profile" -CT ([System.Windows.Automation.ControlType]::Button)
    if (-not $more) { Write-Host "  !! no More button on the '$Profile' card" -ForegroundColor Red; return $false }
    Click-El $more -Label "More for $Profile" -Delay 700 | Out-Null
    $aidCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $Item)
    $mi = $null
    for ($i = 0; $i -lt 6 -and -not $mi; $i++) {
        foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll($TC, [System.Windows.Automation.Condition]::TrueCondition)) {
            try {
                if ($w.Current.ProcessId -ne $script:proc.Id) { continue }
                $mi = $w.FindFirst($TD, $aidCond)
                if ($mi) { break }
            } catch {}
        }
        if (-not $mi) { Start-Sleep -Milliseconds 300 }
    }
    if (-not $mi) { Write-Host "  !! the menu has no $Item" -ForegroundColor Red; [System.Windows.Forms.SendKeys]::SendWait("{ESC}"); return $false }
    Click-El $mi -Label $Item -Delay 400 | Out-Null
    return $true
}

# Sets the named check box through its Toggle pattern. Returns whether it
# was on before, or $null when it was not found or would not toggle.
function Set-CheckBoxState {
    param([string]$Name, [bool]$On)
    $cb = Find-UIA -Name $Name -CT ([System.Windows.Automation.ControlType]::CheckBox)
    if (-not $cb) { return $null }
    try {
        $tp = $cb.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
        $was = ($tp.Current.ToggleState -eq [System.Windows.Automation.ToggleState]::On)
        if ($was -ne $On) { $tp.Toggle() }
        return $was
    } catch { return $null }
}

# The icon picker (#471), which menu cells and shift layers share, opened
# from the shift layer dialog. Add Layer, AddShiftLayerButton, is in the
# List view's head and opens the dialog modally, so it takes a click, as
# the script's other dialog openers do. The dialog is a FluentWindow
# reachable through its own HWND, and its icon button carries AutomationId
# IconPickerButton. The dialog closes by WM_CLOSE, which adds no layer.
function Capture-IconPicker {
    if (-not (Want "icon-picker")) { return }
    Write-Host "[5.0.0] Icon picker (shift layer dialog)"
    if (-not (Tab "Mappings")) { Refuse-Shots @("icon-picker") "the List view did not open"; return }
    $pp = Find-UIA -Aid "PadPageView"
    $add = if ($pp) { Find-UIA -Parent $pp -Aid "AddShiftLayerButton" } else { $null }
    if (-not $add) { Refuse-Shots @("icon-picker") "the List view shows no Add Layer button"; return }
    Click-El $add -Label "Add Layer" -Delay 1600 | Out-Null
    $dlg = Find-DialogHwndByEnum -MinW 300 -MinH 200 -Retries 6
    if ($dlg -eq [IntPtr]::Zero) {
        Refuse-Shots @("icon-picker") "the shift layer dialog did not open"
        return
    }
    $iconBtn = $null
    try {
        $dlgEl = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$dlg)
        $iconBtn = $dlgEl.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
            [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "IconPickerButton")))
    } catch {}
    $ir = Get-Rect $iconBtn
    if ($null -eq $ir) {
        Refuse-Shots @("icon-picker") "no IconPickerButton in the shift layer dialog"
    } else {
        [Win32]::SetForegroundWindow([IntPtr]$dlg) | Out-Null; Start-Sleep -Milliseconds 200
        Click-At ([int]($ir.X + $ir.Width / 2)) ([int]($ir.Y + $ir.Height / 2))
        Start-Sleep -Milliseconds 1300
        Cap "icon-picker" -AllowModal
        [System.Windows.Forms.SendKeys]::SendWait("{ESC}"); Start-Sleep -Milliseconds 500
    }
    Close-DialogHwnd $dlg
    Close-AnyModal | Out-Null
}

# A Motion row's options (#475) on the PlayStation slot, where Motion Pitch,
# Yaw and Roll are the list's last three rows. Write-SlotStructures gives
# Motion Roll two sources. The row is picked through the list, paged from
# its end, and shown under the picture with its options open.
function Capture-MotionRow {
    if (-not (Want "mapping-motion-rows")) { return }
    Write-Host "[5.0.0] PlayStation: Motion Roll row"
    if (Open-PickedRow -Output "Motion Roll" -FromEnd -Label "mapping-motion-rows") {
        Cap "mapping-motion-rows"
    } else {
        Refuse-Shots @("mapping-motion-rows") "the Motion Roll row's options did not open under the picture"
    }
    Drop-RowPick | Out-Null
}

# The DualShock 3's own 3D model (5.0.0) in Buttons' picture of the
# PlayStation slot, with the DualShock 3 (SIXAXIS) preset written by pad
# index (PlayStation is pad 1 in creation order and card 1 in type-group
# order). Runs after every other PlayStation shot: the slot keeps the preset
# until STEP 4 restores the owner's file.
function Capture-Ds3Preset {
    if (-not (Want "pad-playstation-ds3")) { return }
    Write-Host "[5.0.0] PlayStation slot: DualShock 3 model"
    if (-not (Set-SlotPreset -PadIndex 1 -ProfileId "dualshock-3" -XmlPath $PadForgeXml -ExePath $PadForgeExe)) {
        Refuse-Shots @("pad-playstation-ds3") "the DualShock 3 preset could not be written to the PlayStation slot"
        return
    }
    Start-Sleep -Milliseconds 2000
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    $ppD3 = Open-SlotPage -Type 1 -Label "PlayStation slot (DualShock 3)"
    if (-not $ppD3) {
        Refuse-Shots @("pad-playstation-ds3") "the PlayStation pad page did not open"
        return
    }
    Tab "Preview" | Out-Null
    # The mesh is built off the UI thread: the frame is done once the
    # controller view has held still for 300 ms.
    Wait-ModelStill -CeilingMs 3000
    Dismiss-AssignBanner | Out-Null
    Wait-EngineForging | Out-Null
    $seenD3 = Get-PresetText
    if (-not $seenD3 -or $seenD3 -notmatch 'DualShock 3') {
        Refuse-Shots @("pad-playstation-ds3") "the preset reads '$seenD3', not a DualShock 3"
        return
    }
    Write-Host "  preset on screen: $seenD3" -ForegroundColor Green
    Cap "pad-playstation-ds3"
}

# ==============================================================================
# 5.3.0 RECIPES. The import preview, the Twitch Chat and Screen Overlay cards,
# the Twitch Chat row and its Chat Commands window, Map Key Lights, the
# Keyboard and Hotbar menu styles and Screen Color lighting. Each is a
# function, so the full pass and the focused pass run the same steps.
# ==============================================================================

# The profile import-preview reads (#561). It belongs to no game: a reWASD
# file in the shape the importer reads whole (a hold layer, single, double
# and long presses, a macro on the layer, the lightbar) with one input it
# cannot read, a gyro tilt zone, so the preview shows a Skipped row and its
# reason. Written into the capture folder at run time.
$script:ImportSample = @'
{
  "schemaVersion": "3.0",
  "appVersion": "9.5.0",
  "config": { "appName": "Star Courier", "processNames": ["starcourier.exe"], "led": { "default": { "mode": "shimmer", "colors": [[255, 120, 0]] } } },
  "devices": {
    "hardware": [
      { "id": 1, "name": "gamepad", "convertToVirtual": true },
      { "id": 11, "name": "keyboard" },
      { "id": 23, "name": "mouse" }
    ],
    "virtual": { "gamepads": [{ "id": 1, "type": "360" }] }
  },
  "shifts": [{ "id": 1, "type": "default", "description": "Flight" }],
  "masks": [
    { "id": 1, "set": [{ "deviceId": 1, "buttonId": 1 }] },
    { "id": 2, "set": [{ "deviceId": 1, "buttonId": 2 }] },
    { "id": 3, "set": [{ "deviceId": 1, "buttonId": 5 }] },
    { "id": 4, "set": [{ "deviceId": 1, "buttonId": 3 }] },
    { "id": 5, "set": [{ "deviceId": 1, "buttonId": 4 }] },
    { "id": 6, "set": [{ "deviceId": 23, "buttonId": 1 }] },
    { "id": 7, "set": [{ "deviceId": 1, "buttonId": 74, "description": "Gyro Tilt Low" }] }
  ],
  "mappings": [
    { "condition": { "mask": { "id": 3, "activator": { "type": "single", "mode": "hold_until_release" } } }, "jumpToLayer": { "layer": 1 } },
    { "condition": { "mask": { "id": 1, "activator": { "type": "single", "mode": "hold_until_release" } } }, "macros": [{ "keyboard": { "buttonId": 57 } }] },
    { "condition": { "mask": { "id": 2, "activator": { "type": "single", "mode": "hold_until_release" } } }, "macros": [{ "keyboard": { "buttonId": 18 } }] },
    { "condition": { "mask": { "id": 2, "activator": { "type": "double", "mode": "onetime" } } }, "macros": [{ "keyboard": { "buttonId": 15 } }] },
    { "condition": { "mask": { "id": 4, "activator": { "type": "long", "mode": "onetime" } } }, "macros": [{ "keyboard": { "buttonId": 19 } }] },
    { "condition": { "mask": { "id": 5, "activator": { "type": "single", "mode": "hold_until_release" } } }, "macros": [{ "keyboard": { "buttonId": 33 } }] },
    { "condition": { "mask": { "id": 6, "activator": { "type": "single", "mode": "hold_until_release" } } }, "macros": [{ "gamepad": { "id": 1, "buttonId": 55 } }] },
    { "condition": { "mask": { "id": 7, "activator": { "type": "single", "mode": "hold_until_release" } } }, "macros": [{ "keyboard": { "buttonId": 16 } }] },
    { "condition": { "shiftId": 1, "mask": { "id": 1, "activator": { "type": "single", "mode": "onetime" } } }, "macros": [{ "keyboard": { "buttonId": 42, "action": "down" } }, { "pause": { "value": 40 } }, { "keyboard": { "buttonId": 17 } }, { "keyboard": { "buttonId": 42, "action": "up" } }] }
  ]
}
'@

# A common Open dialog's file name box and Open button, set by messages
# (WM_SETTEXT, then BM_CLICK on IDOK), the way the #561 arc's preview check
# chose its file. Class and title reads find PadForge's own windows by kind.
if (-not ('CapFileDialog' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
using System.Text;
public static class CapFileDialog {
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string w);
    [DllImport("user32.dll")] static extern IntPtr GetDlgItem(IntPtr h, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, string l);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    public static string ClassOf(IntPtr h) { var s = new StringBuilder(64); GetClassName(h, s, 64); return s.ToString(); }
    public static string TitleOf(IntPtr h) { var s = new StringBuilder(256); GetWindowText(h, s, 256); return s.ToString(); }
    public static bool Choose(IntPtr dlg, string path) {
        IntPtr cbx = FindWindowEx(dlg, IntPtr.Zero, "ComboBoxEx32", null);
        IntPtr box = FindWindowEx(cbx, IntPtr.Zero, "ComboBox", null);
        IntPtr edit = FindWindowEx(box, IntPtr.Zero, "Edit", null);
        IntPtr open = GetDlgItem(dlg, 1);
        if (edit == IntPtr.Zero || open == IntPtr.Zero) return false;
        SendMessage(edit, 0x000C, IntPtr.Zero, path);
        System.Threading.Thread.Sleep(300);
        PostMessage(open, 0x00F5, IntPtr.Zero, IntPtr.Zero);
        return true;
    }
}
'@
}

# A visible top-level window of PadForge's process other than the main one,
# by window class or by exact title. Zero when none came up in time.
function Find-PadForgeWindow {
    param([string]$Class, [string]$Title, [int]$Retries = 20, [int]$DelayMs = 250)
    for ($i = 0; $i -lt $Retries; $i++) {
        foreach ($h in [Win32]::WindowsForPid([uint32]$script:proc.Id)) {
            if ([IntPtr]$h -eq [IntPtr]$script:hwnd) { continue }
            if (-not [Win32]::IsWindowVisible($h)) { continue }
            if ($Class -and [CapFileDialog]::ClassOf($h) -ne $Class) { continue }
            if ($Title -and [CapFileDialog]::TitleOf($h) -ne $Title) { continue }
            return $h
        }
        Start-Sleep -Milliseconds $DelayMs
    }
    return [IntPtr]::Zero
}

# Leaves the run's PadForge shots refused when a dialog would not close, the
# rule Capture-UninstallPreviews keeps.
function Assert-MainWindowBack {
    param([string]$What)
    if ([Win32]::IsWindowEnabled([IntPtr]$script:hwnd)) { return $true }
    $script:ViewUnknown = $true
    $script:StateFailures += "$What did not close"
    Write-Host "  !! $What is still open. No more PadForge shots are saved." -ForegroundColor Red
    return $false
}

# The import preview (#561): Get Profiles' Import a File tab (#574), its
# Import... button, its Open dialog given the sample file, and the preview
# that opens on it over Get Profiles, closed by WM_CLOSE, which imports
# nothing. The tab itself is taken first for the docs page that shows the
# three tabs.
function Capture-ImportPreview {
    if (-not (Want "import-preview") -and -not (Want "profiles-get-file")) { return }
    Write-Host "[5.3.0] Profiles: import preview"
    $sample = Join-Path (Join-Path $env:TEMP "PadForge_Capture") "Star Courier.rewasd"
    [System.IO.File]::WriteAllText($sample, $script:ImportSample, (New-Object System.Text.UTF8Encoding($false)))
    $gp = Open-GetProfiles -Tab "File"
    if ($gp -eq [IntPtr]::Zero) { Refuse-Shots @("profiles-get-file", "import-preview") "Get Profiles did not open on Import a File"; return }
    if (Want "profiles-get-file") { Cap "profiles-get-file" -AllowModal }
    if (-not (Want "import-preview")) { Close-DialogHwnd $gp; Close-AnyModal | Out-Null; return }
    $gpUia = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$gp)
    $imp = Find-UIA -Parent $gpUia -Aid "GetProfiles_Import"
    if (-not $imp) { Refuse-Shots @("import-preview") "Get Profiles has no Import button"; Close-DialogHwnd $gp; Close-AnyModal | Out-Null; return }
    # A click, not an Invoke: the Open dialog is modal, and an Invoke waits
    # until it closes.
    $ir = Get-Rect $imp
    if ($null -eq $ir) { Refuse-Shots @("import-preview") "Get Profiles' Import button has no rectangle"; Close-DialogHwnd $gp; Close-AnyModal | Out-Null; return }
    [Win32]::SetForegroundWindow([IntPtr]$gp) | Out-Null
    Start-Sleep -Milliseconds 150
    Click-At ([int]($ir.X + $ir.Width / 2)) ([int]($ir.Y + $ir.Height / 2))
    Start-Sleep -Milliseconds 1200
    $fd = Find-PadForgeWindow -Class "#32770"
    if ($fd -eq [IntPtr]::Zero) { Refuse-Shots @("import-preview") "the Open dialog did not come up"; Close-DialogHwnd $gp; Close-AnyModal | Out-Null; return }
    if (-not [CapFileDialog]::Choose($fd, $sample)) {
        Refuse-Shots @("import-preview") "the Open dialog has no file name box"
        Close-DialogHwnd $fd; Close-DialogHwnd $gp; Close-AnyModal | Out-Null
        return
    }
    $pv = Find-PadForgeWindow -Title "Import Profile" -Retries 40
    if ($pv -eq [IntPtr]::Zero) { Refuse-Shots @("import-preview") "the preview did not open on the sample"; Close-DialogHwnd $gp; Close-AnyModal | Out-Null; return }
    Start-Sleep -Milliseconds 900
    Cap "import-preview" -AllowModal
    Close-DialogHwnd $pv
    Start-Sleep -Milliseconds 400
    Close-DialogHwnd $gp
    Close-AnyModal | Out-Null
    Assert-MainWindowBack "the import preview" | Out-Null
}

# Twitch Chat (#555): its Extras page, the Chat Commands window its Words
# Viewers Can Type row opens (#574), closed by WM_CLOSE with nothing
# changed, and the Devices row STEP 0 turns on with no channel.
function Capture-TwitchChatShots {
    if (Want "dashboard-twitch-chat") {
        Write-Host "[5.3.0] Extras: Twitch Chat page"
        if ((Open-Extra "TwitchChat") -and (Test-InFrame "Who Approves !claim") -and (Test-InFrame "Picture for Your Broadcast")) { Cap "dashboard-twitch-chat" }
        else { Refuse-Shots @("dashboard-twitch-chat") "the Twitch Chat page never fit one frame" }
    }
    if (Want "devices-twitch-chat") {
        Write-Host "[5.3.0] Devices: Twitch Chat row"
        Nav "Devices"; Start-Sleep -Milliseconds 700
        if (Select-DeviceByName36 "Twitch Chat") { Cap "devices-twitch-chat" }
        else { Refuse-Shots @("devices-twitch-chat") "no Twitch Chat row (AppSettings/EnableTwitchChat)" }
        Close-DeviceFolds
    }
    if (-not (Want "twitch-chat-commands")) { return }
    Write-Host "[5.3.0] Extras: Twitch Chat's Chat Commands window"
    if (-not (Open-Extra "TwitchChat")) { Refuse-Shots @("twitch-chat-commands") "the Twitch Chat page did not open"; return }
    $btn = Find-UIA -Aid "TwitchChat_ManageCommands"
    if (-not $btn) { Refuse-Shots @("twitch-chat-commands") "the Twitch Chat page has no Manage Chat Commands button"; return }
    Click-El $btn -Label "Manage Chat Commands" -Delay 1200 | Out-Null
    $dlg = Find-PadForgeWindow -Title "Chat Commands"
    if ($dlg -eq [IntPtr]::Zero) { Refuse-Shots @("twitch-chat-commands") "the Chat Commands window did not open"; Close-AnyModal | Out-Null; return }
    Start-Sleep -Milliseconds 700
    Cap "twitch-chat-commands" -AllowModal
    Close-DialogHwnd $dlg
    Close-AnyModal | Out-Null
    Assert-MainWindowBack "the Chat Commands window" | Out-Null
}

# The Screen Overlay page of Extras (#560), as it is with no overlay on.
function Capture-ScreenOverlayCard {
    if (-not (Want "dashboard-screen-overlay")) { return }
    Write-Host "[5.3.0] Extras: Screen Overlay page"
    if ((Open-Extra "ScreenOverlay") -and ((Test-InFrame "Add Overlay") -or (Test-InFrame "Choose What It Shows$([char]0x2026)"))) { Cap "dashboard-screen-overlay" }
    else { Refuse-Shots @("dashboard-screen-overlay") "the Screen Overlay page never fit one frame" }
}

# The Crosshair page of Extras (#585) with its first crosshair, framed from
# the crosshair's Show switch down to its Style row, the card's first rows.
# Nothing is switched on, so no crosshair draws over the capture.
function Capture-CrosshairCard {
    if (-not (Want "extras-crosshair")) { return }
    Write-Host "[6.0.0] Extras: Crosshair page"
    if ((Open-Extra "Crosshair") -and (Show-ExtraAnchors -Anchors @("Show Crosshair", "Style"))) { Cap "extras-crosshair" }
    else { Refuse-Shots @("extras-crosshair") "the Crosshair page never framed [Show Crosshair, Style]" }
}

# The Magnifier page of Extras (#585), framed from its Show switch down to
# its Zoom row. The magnifier stays off, so nothing zooms during the capture.
function Capture-MagnifierCard {
    if (-not (Want "extras-magnifier")) { return }
    Write-Host "[6.0.0] Extras: Magnifier page"
    if ((Open-Extra "Magnifier") -and (Show-ExtraAnchors -Anchors @("Show Magnifier", "Zoom"))) { Cap "extras-magnifier" }
    else { Refuse-Shots @("extras-magnifier") "the Magnifier page never framed [Show Magnifier, Zoom]" }
}

# The Automation page of Extras (#600), framed from its switch down to the
# Level row. Automation stays as the staged file has it, off, so no program
# reaches the app during the capture.
function Capture-AutomationCard {
    if (-not (Want "extras-automation")) { return }
    Write-Host "[6.0.0] Extras: Automation page"
    if ((Open-Extra "Automation") -and (Show-ExtraAnchors -Anchors @("Allow Outside Programs", "Level"))) { Cap "extras-automation" }
    else { Refuse-Shots @("extras-automation") "the Automation page never framed [Allow Outside Programs, Level]" }
}

# The Plugins page of Extras (#600), framed from its switch down to the
# Replay line, with the Built In card's Test Controller line open on its
# settings, as plugins.md describes the page. The line opens through its
# expand pattern and closes again after the frame: its state is saved in the
# staged file's OpenCards. Plugins and the Test Controller stay off, so no
# plugin starts and no device is added during the capture.
function Capture-PluginsCard {
    if (-not (Want "extras-plugins")) { return }
    Write-Host "[6.0.0] Extras: Plugins page"
    if (-not (Open-Extra "Plugins")) { Refuse-Shots @("extras-plugins") "the Plugins page did not open"; return }
    $fold = Find-UIA -Aid "Plugins_TestControllerCard"
    $pattern = $null
    try {
        $pattern = $fold.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $pattern.Expand()
        Start-Sleep -Milliseconds 500
    } catch {
        Refuse-Shots @("extras-plugins") "the Test Controller line would not open"
        return
    }
    # From the switch when the open line fits under it, else from the Built
    # In card's title, so the open line is whole either way.
    if ((Show-ExtraAnchors -Anchors @("Run Plugins", "Replay")) -or (Show-ExtraAnchors -Anchors @("Built In", "Replay"))) { Cap "extras-plugins" }
    else { Refuse-Shots @("extras-plugins") "the Plugins page never framed [Built In, Replay] with the Test Controller open" }
    try { $pattern.Collapse() } catch { }
    Start-Sleep -Milliseconds 300
}

# The Touch Controller page of Extras (#599) and its Arrange window. The
# staged file has no pad, so the recipe makes one the way a user does: New
# Pad's menu, Full Gamepad, which opens Arrange over the display Display
# names, the primary one when none is set (TouchControllerService.DisplayOf).
# Arrange is a topmost window of PadForge's that covers that display, a
# veil over the screen with the pad's controls and the panel of its tools,
# and a mouse drives it, so no touch screen is needed. It is framed over the
# main window's work area, which is why its display must be the main
# window's. Done saves the pad, which becomes the pad shown, and the page is
# framed from its switch down to the pad's row in the Pads card. The switch
# stays off, as staged, so no pad shows over a later frame. The pad lives in
# the staged file, which the run puts back at its end.
function Capture-TouchControllerShots {
    $wanted = @(@("touch-controller-arrange", "extras-touch-controller") | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[6.1.0] Extras: Touch Controller page and Arrange"
    if (-not (Open-Extra "TouchController")) { Refuse-Shots $wanted "the Touch Controller page did not open"; return }
    $newPad = Find-UIA -Aid "TouchController_NewPad"
    try { $newPad.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    catch { Refuse-Shots $wanted "New Pad would not open its menu"; return }
    # The menu is a window of its own outside the main window's tree, as a
    # profile card's More menu is (Open-ProfileCardMenuItem).
    $aidCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::AutomationIdProperty, "TouchController_NewPad_FullGamepad")
    $item = $null
    for ($i = 0; $i -lt 6 -and -not $item; $i++) {
        foreach ($w in [System.Windows.Automation.AutomationElement]::RootElement.FindAll($TC, [System.Windows.Automation.Condition]::TrueCondition)) {
            try {
                if ($w.Current.ProcessId -ne $script:proc.Id) { continue }
                $item = $w.FindFirst($TD, $aidCond)
                if ($item) { break }
            } catch { }
        }
        if (-not $item) { Microsoft.PowerShell.Utility\Start-Sleep -Milliseconds 300 }
    }
    if (-not $item) {
        Send-EscapeTo $script:hwnd "New Pad's menu" | Out-Null
        Refuse-Shots $wanted "New Pad's menu has no Full Gamepad"
        return
    }
    try { $item.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke() }
    catch { Click-El $item -Label "Full Gamepad" -Delay 400 | Out-Null }
    $arrange = Find-PadForgeWindow -Title "Arrange" -Retries 20
    if ($arrange -eq [IntPtr]::Zero) { Refuse-Shots $wanted "Arrange did not open on a Full Gamepad pad"; return }
    [void][UiSettle]::WaitStable([IntPtr]$arrange, 3000, 300)
    $arrangeScreen = [System.Windows.Forms.Screen]::FromHandle([IntPtr]$arrange).DeviceName
    $mainScreen = [System.Windows.Forms.Screen]::FromHandle([IntPtr]$script:hwnd).DeviceName
    if ($arrangeScreen -ne $mainScreen) {
        Refuse-Shots @("touch-controller-arrange") "Arrange opened on $arrangeScreen and the main window is on $mainScreen"
    } else {
        Cap "touch-controller-arrange" -AllowModal
    }
    # Done saves the pad. A window still up after it is cancelled, then
    # closed, so it cannot stand over a later frame.
    $arrangeEl = $null
    try { $arrangeEl = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$arrange) } catch { }
    foreach ($aid in @("TouchControllerArrange_Done", "TouchControllerArrange_Cancel")) {
        if ((Find-PadForgeWindow -Title "Arrange" -Retries 1) -eq [IntPtr]::Zero) { break }
        $btn = $null
        try {
            $btn = $arrangeEl.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::AutomationIdProperty, $aid)))
            $btn.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        } catch { Write-Host "  !! Arrange's $aid would not press" -ForegroundColor Yellow }
        Start-Sleep -Milliseconds 800
    }
    if ((Find-PadForgeWindow -Title "Arrange" -Retries 2) -ne [IntPtr]::Zero) {
        Close-DialogHwnd $arrange
        Start-Sleep -Milliseconds 600
    }
    if ((Find-PadForgeWindow -Title "Arrange" -Retries 2) -ne [IntPtr]::Zero) {
        $script:ViewUnknown = $true
        $script:StateFailures += "the Touch Controller's Arrange window did not close"
        Write-Host "  !! Arrange is still open. No more PadForge shots are saved." -ForegroundColor Red
        return
    }
    if (-not (Want "extras-touch-controller")) { return }
    # The pad's row has an Arrange button, which an empty Pads card lacks.
    if (Show-ExtraAnchors -Anchors @("Show Touch Controller", "Pad Shown", "Arrange")) { Cap "extras-touch-controller" }
    else { Refuse-Shots @("extras-touch-controller") "the Touch Controller page never framed [Show Touch Controller, Pad Shown, Arrange] with a pad in Pads" }
}

# The Theme row's New Theme... button on the Settings page's Appearance card
# (#591) opens the theme builder, which PadForge wears while it is open. The
# window is closed by WM_CLOSE, which keeps no theme and puts the look
# before it back.
function Capture-ThemeBuilder {
    if (-not (Want "settings-theme-builder")) { return }
    Write-Host "[6.1.0] Settings: the theme builder"
    if (-not (Open-SettingsGroup "General")) { Refuse-Shots @("settings-theme-builder") "the General group did not open"; return }
    $btn = Find-UIA -Name "New Theme$([char]0x2026)" -CT ([System.Windows.Automation.ControlType]::Button)
    if (-not $btn) { Refuse-Shots @("settings-theme-builder") "the Theme row has no New Theme button"; return }
    Click-El $btn -Label "New Theme" -Delay 1200 | Out-Null
    $dlg = Find-PadForgeWindow -Title "New Theme" -Retries 20
    if ($dlg -eq [IntPtr]::Zero) { Refuse-Shots @("settings-theme-builder") "the theme builder did not open"; Close-AnyModal | Out-Null; return }
    [void][UiSettle]::WaitStable([IntPtr]$script:hwnd, 3000, 300)
    Cap "settings-theme-builder" -AllowModal
    Close-DialogHwnd $dlg
    Close-AnyModal | Out-Null
    if (Assert-MainWindowBack "the theme builder") { [void][UiSettle]::WaitStable([IntPtr]$script:hwnd, 3000, 300) }
}

# Record a Problem (#600) on the Data group's Diagnostics card, idle, from
# its label down to Start Recording. Nothing is recorded: a recording
# writes a file of the session, which no frame needs.
function Capture-RecordProblemCard {
    if (-not (Want "settings-record-problem")) { return }
    Write-Host "[6.1.0] Settings: Record a Problem"
    if (-not (Open-SettingsGroup "Data")) { Refuse-Shots @("settings-record-problem") "the Data group did not open"; return }
    if ((Scroll-AnchorToTop -Anchor "Record a Problem" -TopPx 260) -and (Test-InFrame "Start Recording")) { Cap "settings-record-problem" }
    else { Refuse-Shots @("settings-record-problem") "Record a Problem and its Start Recording button never fit one frame" }
    ScrollContent -Clicks 90
}

# Holds a key down or lets it go, as the keyboard does: a Devices list adds
# a row to the pick only while Ctrl or Shift is down (DevicesPage
# DeviceList_SelectionChanged reads HeldModifiers.Now).
if (-not ('CapKeys' -as [type])) {
    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class CapKeys {
    [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
    public const byte Control = 0x11;
    public static void Down(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); }
    public static void Up(byte vk) { keybd_event(vk, 0, 2, UIntPtr.Zero); }
}
'@
}

# The Devices page's two #611 frames. devices-picked is the panel for
# several devices: the DualSense, the Xbox GIP pad and the G29, picked with
# Ctrl held, whose Used By chips read all on the Xbox controller (all three
# are on it), some on the PlayStation controller (the DualSense alone) and
# none on the rest, as the staging leaves them. devices-hidden is the Hidden
# fold open at the list's end: two offline stand-ins are hidden with Hide
# from List, the fold is opened through its expand pattern, the first is
# picked so its panel shows Show in List, and both are put back after the
# frame, so no later Devices frame shows them hidden. The fold's open state
# is saved in the staged file's OpenCards, so it is closed again.
$script:HiddenForFrame = @("Nintendo Wii Balance Board", "Nintendo Switch Joy-Con (R)")
function Capture-DevicesPickAndHidden {
    $wanted = @(@("devices-picked", "devices-hidden") | Where-Object { Want $_ })
    if ($wanted.Count -eq 0) { return }
    Write-Host "[6.1.0] Devices: several picked, and the Hidden fold"
    if ((Want "devices-picked") -and $Only.Count -gt 0 -and -not $script:Staged) {
        # The staging's assignments, written: the DualSense on the Xbox and
        # PlayStation controllers, the Xbox GIP pad and the G29 on the Xbox
        # one. Xbox is pad 0 and PlayStation pad 1 in creation order.
        foreach ($a in @(@("DualSense Wireless Controller", 0, 0), @("DualSense Wireless Controller", 1, 1),
                         @("Xbox Series X GIP", 0, 0), @("Logitech G29", 0, 0))) {
            Ensure-DeviceAssigned -DeviceNamePart $a[0] -PadIndex $a[1] -SlotType $a[2] `
                -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
        }
        Start-Sleep -Milliseconds 2000
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    }
    Nav "Devices"; Start-Sleep -Milliseconds 800
    if (Want "devices-picked") {
        $picked = $false
        $inFront = $false
        if (Select-DeviceByName36 "DualSense Wireless Controller") {
            # Ctrl goes to the window in front, so it is held only while
            # PadForge's is.
            [Win32]::ForceFG($script:hwnd)
            $inFront = [Win32]::GetForegroundWindow() -eq [IntPtr]$script:hwnd
            if (-not $inFront) { Write-Host "  !! PadForge is not in front, so no Ctrl is held for the pick" -ForegroundColor Red }
        }
        if ($inFront) {
            [CapKeys]::Down([CapKeys]::Control)
            try {
                Start-Sleep -Milliseconds 200
                $added = 0
                foreach ($name in @("Xbox Series X GIP", "Logitech G29")) {
                    $row = $null
                    foreach ($it in (Find-AllSafe $script:uiaWin $li36)) {
                        try { if ("$($it.Current.Name)" -like "*$name*") { $row = $it; break } } catch { }
                    }
                    if (-not $row) { Write-Host "  !! no '$name' row to add to the pick" -ForegroundColor Yellow; continue }
                    try {
                        $row.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).AddToSelection()
                        $added++
                        Start-Sleep -Milliseconds 400
                    } catch { Write-Host "  !! '$name' would not join the pick: $($_.Exception.Message)" -ForegroundColor Yellow }
                }
            } finally {
                [CapKeys]::Up([CapKeys]::Control)
            }
            Start-Sleep -Milliseconds 600
            $picked = ($added -eq 2) -and [bool](Find-UIA -Name "3 devices selected")
            # Ctrl made the keyboard the last input, so the row that took the
            # focus with the pick drew its focus ring (the G29's, in the
            # 6.1.0 run and again in its retake, when the window took the
            # focus through UI Automation). A click on the sidebar's empty
            # room makes the mouse the last input and moves the focus, as
            # Clear-PaneFocusRing does for a pane, so the row's ring goes and
            # none is drawn for the new focus. A list keeps its selection when
            # the focus leaves it. The frame is taken only when the focus has
            # left the row and the panel still reads three devices.
            if ($picked) {
                $rowFocus = $null
                try { $rowFocus = [System.Windows.Automation.AutomationElement]::FocusedElement } catch { }
                $clicked = (@(Set-MouseLastInput)[-1] -eq $true)
                $nowFocus = $null
                try { $nowFocus = [System.Windows.Automation.AutomationElement]::FocusedElement } catch { }
                $stayed = $rowFocus -and $nowFocus -and [System.Windows.Automation.Automation]::Compare($rowFocus, $nowFocus)
                $picked = $clicked -and -not $stayed -and [bool](Find-UIA -Name "3 devices selected")
                if (-not $picked) { Write-Host "  !! after the click the row kept the focus, or the panel no longer reads 3 devices selected" -ForegroundColor Red }
            }
        }
        if ($picked) { Cap "devices-picked" }
        else { Refuse-Shots @("devices-picked") "the panel did not read 3 devices selected for the DualSense, the Xbox GIP pad and the G29 with the focus off their rows" }
        # One device picked again, as every other Devices frame expects. A
        # plain pick of a row the pick already holds leaves the pick as it
        # was (DeviceList_SelectionChanged returns on a change that adds no
        # row), so a row outside it is picked first.
        Select-DeviceByName36 "Steam Controller" | Out-Null
        Select-DeviceByName36 "DualSense Wireless Controller" | Out-Null
        Close-DeviceFolds
    }
    if (Want "devices-hidden") {
        $hidden = @()
        foreach ($name in $script:HiddenForFrame) {
            if (-not (Select-DeviceByName36 $name)) { continue }
            $hide = Find-UIA -Aid "Devices_HideFromList"
            try {
                $hide.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
                $hidden += $name
                Start-Sleep -Milliseconds 600
            } catch { Write-Host "  !! '$name' would not hide" -ForegroundColor Yellow }
        }
        # The two were found in the Not Connected fold, which a find opens.
        # It is closed again, so the list ends on the Hidden fold, not on
        # every device PadForge remembers.
        Close-DeviceFolds
        $fold = Find-UIA -Aid "Devices_Fold_Hidden"
        $foldPattern = $null
        try {
            $foldPattern = $fold.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $foldPattern.Expand()
            Start-Sleep -Milliseconds 500
        } catch { $foldPattern = $null }
        # The list at its end, so the open fold stands whole above the hint
        # under it, and the fold's first row picked, so the panel shows Show
        # in List. WPF gives a part out of view its whole rectangle, so the
        # fold's rectangle inside the window is the check. The 6.1.0 run
        # checked a name the fold shares with its list, with the list
        # scrolled only until the first row showed, and refused the frame.
        $shown = $false
        if ($foldPattern -and $hidden.Count -eq $script:HiddenForFrame.Count) {
            Set-DeviceListAt 100.0
            $hiddenList = Find-UIA -Aid "Devices_List_Hidden"
            $first = $null
            try { $first = $hiddenList.FindFirst($TD, $li36) } catch { }
            try {
                $first.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select()
                Start-Sleep -Milliseconds 800
                $wr = New-Object Win32+RECT
                [Win32]::GetWindowRect($script:hwnd, [ref]$wr) | Out-Null
                $fr = Get-Rect (Find-UIA -Aid "Devices_Fold_Hidden")
                $shown = $null -ne $fr -and $fr.Y -ge ($wr.Top + 60) -and ($fr.Y + $fr.Height) -le ($wr.Bottom - 8) -and
                    [bool](Find-UIA -Aid "Devices_ShowInList")
                if (-not $shown) { Write-Host "  !! the Hidden fold at $fr, in a window from $($wr.Top) to $($wr.Bottom)" -ForegroundColor Yellow }
            } catch { }
        }
        if ($shown) { Cap "devices-hidden" }
        else { Refuse-Shots @("devices-hidden") "the Hidden fold never showed $($script:HiddenForFrame -join ' and ') with one picked" }
        # Both back in the list, and the fold closed. A row is found only
        # while its fold is open. One left hidden is a state failure: the
        # tail picks both rows by name (Capture-SourcePickerSet).
        foreach ($name in $hidden) {
            if ($foldPattern) { try { $foldPattern.Expand(); Start-Sleep -Milliseconds 300 } catch { } }
            $back = $false
            if (Select-DeviceByName36 $name) {
                $show = Find-UIA -Aid "Devices_ShowInList"
                try { $show.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke(); $back = $true; Start-Sleep -Milliseconds 600 }
                catch { }
            }
            if (-not $back) {
                $script:StateFailures += "'$name' stayed hidden from the Devices list after devices-hidden"
                Write-Host "  !! '$name' stayed hidden from the Devices list" -ForegroundColor Red
            }
        }
        if ($foldPattern) { try { $foldPattern.Collapse() } catch { } }
        Select-DeviceByName36 "DualSense Wireless Controller" | Out-Null
        Close-DeviceFolds
        Set-DeviceListTop
    }
}

# Map Key Lights (#557), opened from the first of this PC's lit keyboards
# whose row offers it and closed by WM_CLOSE. Nothing in it is pressed, so no
# light changes. The button needs a live lighting link
# (DeviceRowViewModel.ShowMapKeyLights), so it shows only for a connected
# keyboard.
$script:MapKeyLightsRows = @("ITE Device", "Standard PS/2 Keyboard")
function Capture-MapKeyLights {
    if (-not (Want "map-key-lights")) { return }
    Write-Host "[5.3.0] Devices: Map Key Lights"
    Nav "Devices"; Start-Sleep -Milliseconds 700
    $btn = $null
    foreach ($row in $script:MapKeyLightsRows) {
        if (-not (Select-DeviceByName36 $row)) { continue }
        Start-Sleep -Milliseconds 600
        # The button is among the Settings card's tools (#574), which can sit
        # below the panel's view.
        $b = Find-UIA -Name "Map Key Lights" -CT ([System.Windows.Automation.ControlType]::Button)
        if ($b) { Scroll-PaneToAnchor -Anchor "Map Key Lights" | Out-Null }
        if ($b -and -not $b.Current.IsOffscreen) { $btn = $b; Write-Host "  '$row' offers Map Key Lights" -ForegroundColor Green; break }
    }
    Close-DeviceFolds
    if (-not $btn) { Refuse-Shots @("map-key-lights") "no connected keyboard row offers Map Key Lights ($($script:MapKeyLightsRows -join ', '))"; return }
    Click-El $btn -Label "Map Key Lights" -Delay 1200 | Out-Null
    $dlg = Find-PadForgeWindow -Title "Map Key Lights"
    if ($dlg -eq [IntPtr]::Zero) { Refuse-Shots @("map-key-lights") "the Map Key Lights window did not open"; Close-AnyModal | Out-Null; return }
    # The panel behind the window went down to the button. It goes back to
    # its top through its scroll pattern, which answers while the window is
    # up, so the keyboard's name heads the panel in the frame.
    Set-DevicePanelScroll | Out-Null
    Start-Sleep -Milliseconds 900
    Cap "map-key-lights" -AllowModal
    Close-DialogHwnd $dlg
    Close-AnyModal | Out-Null
    Assert-MainWindowBack "the Map Key Lights window" | Out-Null
    Set-DevicePanelScroll | Out-Null
}

# The Keyboard and Hotbar menu styles, the second and third menus
# Write-SlotStructures puts on slot 0. Capture-MenuShots picks each in the
# Menus list by its name.
$script:MenuStyleShots = @(
    @{ Shot = "pad-menus-keyboard"; Name = "Text Chat" },
    @{ Shot = "pad-menus-hotbar";   Name = "Ability Bar" }
)

# One device's lighting mode on one slot, written the way Seed-AudioDsp
# writes its EQ: the <Config> row keyed by SlotIndex and DeviceGuid, with the
# app closed, then a restart. Returns the mode the row had, "" for none, or
# $null when the write failed.
function Seed-LightbarMode {
    param([string]$DeviceNamePart, [int]$PadIndex, [string]$Mode, [string]$XmlPath, [string]$ExePath)
    Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
    Wait-PadForgeGone
    $was = $null
    try {
        $ax = Read-SettingsXml $XmlPath
        $root = $ax.PadForgeSettings
        $guid = $null
        foreach ($d in @($root.SelectNodes("Devices/Device"))) {
            $nameNode = $d.SelectSingleNode("InstanceName")
            if ($nameNode -and $nameNode.InnerText -like "*$DeviceNamePart*") { $guid = $d.SelectSingleNode("InstanceGuid").InnerText; break }
        }
        $appNode = $root.SelectSingleNode("AppSettings")
        if (-not $guid -or -not $appNode) { throw "no '$DeviceNamePart' row or no <AppSettings>" }
        $cfgs = $appNode.SelectSingleNode("DeviceSlotConfigs")
        if (-not $cfgs) { $cfgs = $ax.CreateElement("DeviceSlotConfigs"); $appNode.AppendChild($cfgs) | Out-Null }
        $row = $null
        foreach ($c in $cfgs.ChildNodes) {
            if ($c.GetAttribute("DeviceGuid") -eq $guid -and $c.GetAttribute("SlotIndex") -eq "$PadIndex") { $row = $c; break }
        }
        if (-not $row) {
            $row = $ax.CreateElement("Config")
            $row.SetAttribute("SlotIndex", "$PadIndex")
            $row.SetAttribute("DeviceGuid", $guid)
            $cfgs.AppendChild($row) | Out-Null
        }
        $was = $row.GetAttribute("LightbarMode")
        if ($Mode) { $row.SetAttribute("LightbarMode", $Mode) } else { $row.RemoveAttribute("LightbarMode") }
        $kept = Save-SettingsXml $ax $XmlPath
        Write-Host "  lighting mode on pad $PadIndex / $($guid.Substring(0,8)): '$was' to '$Mode' (the file before that write: $kept)" -ForegroundColor Green
    } catch {
        Write-Host "  !! lighting mode write failed: $($_.Exception.Message)" -ForegroundColor Red
        $was = $null
    }
    Start-Process $ExePath
    $pr = Wait-PadForgeReady
    if (-not $pr) { Write-Host "  !! PadForge did not come back up" -ForegroundColor Red; return $null }
    $script:proc = $pr
    $script:hwnd = $pr.MainWindowHandle
    Reset-KnownState
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle($script:hwnd)
    [Win32]::ForceFG($script:hwnd)
    Start-Sleep -Milliseconds 800
    return $was
}

# Screen Color lighting (#559) on the PlayStation slot's DualSense, the
# device pad-lighting shows. The mode goes back to what it was after the
# shot, so later Lighting frames show the staged mode. Two restarts, so it
# runs after every other shot of that slot.
function Capture-ScreenColorLighting {
    if (-not (Want "pad-lighting-screen-color")) { return }
    Write-Host "[5.3.0] PlayStation slot: Screen Color lighting"
    $was = Seed-LightbarMode -DeviceNamePart "DualSense Wireless Controller" -PadIndex 1 -Mode "ScreenColor" `
        -XmlPath $PadForgeXml -ExePath $PadForgeExe
    if ($null -eq $was) { Refuse-Shots @("pad-lighting-screen-color") "the Screen Color mode could not be written"; return }
    Start-Sleep -Milliseconds 2000
    $ppS = Open-SlotPage -Type 1 -Label "PlayStation slot (Screen Color)"
    if (-not $ppS) { Refuse-Shots @("pad-lighting-screen-color") "the PlayStation slot did not open" }
    else {
        Dismiss-AssignBanner | Out-Null
        if ((Select-MappedDevice "DualSense") -and (Tab "Lighting")) {
            Start-Sleep -Milliseconds 1200
            Cap "pad-lighting-screen-color"
        } else { Refuse-Shots @("pad-lighting-screen-color") "the DualSense's Lighting tab did not open" }
    }
    Seed-LightbarMode -DeviceNamePart "DualSense Wireless Controller" -PadIndex 1 -Mode $was `
        -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
}

# ==============================================================================
# FOCUSED PASS: -Only goes STRAIGHT to its targets, then stops
# ==============================================================================
# -Only used to filter Cap and nothing else, so asking for six images still
# walked all 39 blocks, opened every modal on the way, and inherited every
# hazard in them. That is how the 2026-08-19 run left the Voice Macros
# FluentWindow up and then photographed it, frozen, as six different
# screenshots. Filtering the OUTPUT is not scoping the WORK.
#
# Each entry below carries the navigation its shot needs and nothing else, so
# a targeted refresh cannot be corrupted by a page it never had to visit.
# Adding a target here is the cost of admission for a name that needs to be
# refreshable on its own.

# A picker of the controller page, expanded through its own pattern so its
# list shows, with the pointer left parked. Returns the picker's expand
# pattern, which Close-PadPicker takes, or $null.
function Open-PadPicker {
    param([string]$Aid, [string]$Name)
    $pp = Find-UIA -Aid "PadPageView"
    $combo = $null
    if ($pp -and $Aid) { $combo = Find-UIA -Parent $pp -Aid $Aid }
    elseif ($pp) { $combo = Find-UIA -Parent $pp -Name $Name -CT ([System.Windows.Automation.ControlType]::ComboBox) }
    if (-not $combo) { Write-Host "  !! no picker $Aid$Name on the page" -ForegroundColor Red; return $null }
    try {
        $ecp = $combo.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $ecp.Expand()
        Start-Sleep -Milliseconds 800
        return $ecp
    } catch {
        Write-Host "  !! picker $Aid$Name would not open ($($_.Exception.Message))" -ForegroundColor Red
        return $null
    }
}
function Close-PadPicker {
    param($Pattern)
    if (-not $Pattern) { return }
    try { $Pattern.Collapse() } catch { }
    Start-Sleep -Milliseconds 300
}

# Picks a choice of a picker of the controller page by the picker's name and
# the choice's (Select-ComboItem: expanded, the item selected, collapsed,
# the choice read back). True once the picker reads the choice.
function Select-PadComboItem {
    param([string]$ComboName, [string]$ItemName)
    $pp = Find-UIA -Aid "PadPageView"
    $combo = if ($pp) { Find-UIA -Parent $pp -Name $ComboName -CT ([System.Windows.Automation.ControlType]::ComboBox) } else { $null }
    if (-not $combo) { Write-Host "  !! no picker named '$ComboName' on the page" -ForegroundColor Red; return $false }
    return ((Select-ComboItem $combo $ItemName) -eq $true)
}

# A frame of what a picker's other choice shows on the controller page: the
# Adaptive Triggers card with an effect and its graph, the Lighting card with
# the audio-band colors, the Guide Button LED with its brightness. A new
# slot's pickers stand on the choice that shows the least (Off, Player
# Number, Device Default). The choice is picked (Select-ComboItem), the frame
# taken, and the picker's own choice put back, so no later frame shows it.
# The picker is found by its AutomationId, or as the first picker under the
# element -Within names.
function Cap-WithChoice {
    param([string]$Shot, [string]$Aid, [string]$Within, [string]$Choice)
    if (-not (Want $Shot)) { return }
    $pp = Find-UIA -Aid "PadPageView"
    $combo = $null
    if ($pp -and $Aid) { $combo = Find-UIA -Parent $pp -Aid $Aid }
    elseif ($pp -and $Within) {
        $holder = Find-UIA -Parent $pp -Aid $Within
        if ($holder) {
            try {
                $combo = $holder.FindFirst($TD, (New-Object System.Windows.Automation.PropertyCondition(
                    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                    [System.Windows.Automation.ControlType]::ComboBox)))
            } catch { }
        }
    }
    if (-not $combo) { Refuse-Shots @($Shot) "the page has no picker $Aid$Within"; return }
    $before = $null
    try {
        $sel = $combo.GetCurrentPattern([System.Windows.Automation.SelectionPattern]::Pattern).Current.GetSelection()
        if ((Get-Count $sel) -gt 0) { $before = $sel[0].Current.Name }
    } catch { }
    if (-not (Select-ComboItem $combo $Choice)) {
        Refuse-Shots @($Shot) "its picker did not take '$Choice'"
        if ($before) { [void](Select-ComboItem $combo $before) }
        return
    }
    Start-Sleep -Milliseconds 500
    Cap $Shot
    if ($before -and -not (Select-ComboItem $combo $before)) {
        $script:StateFailures += "the picker of $Shot did not go back to '$before'"
        Write-Host "  !! the picker of $Shot did not go back to '$before'" -ForegroundColor Red
    }
}

# The mouse as the last input, through a click on the sidebar's empty room
# (Get-SidebarRestPoint), which starts nothing. A picker opened through its
# expand pattern gives its selected item the keyboard focus
# (ComboBox.OnIsDropDownOpenChanged, NavigateToItem), and WPF draws that
# item's focus ring while the keyboard was the last input
# (KeyboardNavigation.ShowFocusVisual): the two stick pickers of the 6.1.0
# run showed it. False when the sidebar has no empty room.
function Set-MouseLastInput {
    $spot = Get-SidebarRestPoint
    if (-not $spot) {
        Write-Host "  .. the sidebar has no empty room, so the keyboard may stay the last input" -ForegroundColor DarkGray
        return $false
    }
    Click-At $spot.X $spot.Y
    [void][UiSettle]::Wait([IntPtr]$script:hwnd, 300, 20, 48, 0.35)
    return $true
}

# A picker of the controller page open over its card: the card brought into
# view from the anchor table, the mouse made the last input so the open
# list's selected item draws no keyboard ring, the picker expanded through
# its own pattern, the frame taken and the picker closed. Both passes take
# the stick pickers' frames through it.
function Capture-PadPickerFrame {
    param([string]$Shot, [string]$Aid, [string]$Refusal)
    if (-not (Want $Shot)) { return }
    $open = $null
    if (Show-PadAnchor $Shot) {
        [void](Set-MouseLastInput)
        $open = Open-PadPicker -Aid $Aid
    }
    if ($open) { Cap $Shot; Close-PadPicker $open }
    else { Refuse-Shots @($Shot) $Refusal }
}

# The PlayStation slot's Preset picker set to the DualSense, on the page that
# is open. The PlayStation controller-page screenshot must ALWAYS show a
# DualSense, the convention since the page's introduction. The slot's
# default preset is the DualSense (DefaultPlayStationProfileId, the
# dualsense-composite profile), but the slot may carry another, so the
# preset combo (HMaestroProfileCombo) is set to the DualSense profile and the
# 3D model, the 2D picture and the preset row read DualSense. It also keeps
# the Adaptive Triggers / Lighting / Gyro / Touchpad shots that follow on a
# DualSense. -Full picks "DualSense (PS5): Full", the one that takes a game's
# haptics. Without it the first DualSense of the list is picked. True once
# the DualSense is picked.
function Set-PlayStationDualSense {
    param($PadPage, [switch]$Full)
    $psOnDualSense = $false
    $psPreset = if ($PadPage) { Find-UIA -Parent $PadPage -Aid "HMaestroProfileCombo" } else { $null }
    if ($psPreset) {
        try {
            $expPS = $psPreset.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            $expPS.Expand(); Start-Sleep -Milliseconds 600
            $liCPS = New-Object System.Windows.Automation.PropertyCondition(
                [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
                [System.Windows.Automation.ControlType]::ListItem)
            $dsItem = $null
            foreach ($it in $psPreset.FindAll($TD, $liCPS)) {
                $nm = $it.Current.Name
                if ($Full) { if ($nm -like "*DualSense (PS5): Full*") { $dsItem = $it; break } }
                elseif ($nm -like "*DualSense*" -and $nm -notlike "*Edge*") { $dsItem = $it; break }
            }
            if ($dsItem) {
                try { $dsItem.GetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern).Select(); $psOnDualSense = $true }
                catch { $psOnDualSense = [bool](Click-El $dsItem -Label "DualSense preset") }
                Write-Host "  PS preset -> $($dsItem.Current.Name)" -ForegroundColor Green
                # Collapse the dropdown so it does not cover the controller model.
                try { $expPS.Collapse() } catch {}
                Start-Sleep -Milliseconds 1800
            } else {
                Write-Host "  !! DualSense preset not found in HMaestroProfileCombo" -ForegroundColor Yellow
                try { $expPS.Collapse() } catch {}
            }
        } catch { Write-Host "  !! PS preset switch failed: $_" -ForegroundColor Yellow }
    } else {
        Write-Host "  !! HMaestroProfileCombo not found on PS slot" -ForegroundColor Yellow
    }
    return $psOnDualSense
}

# The PlayStation slot's picture (DualSense 3D model + preset row), on the
# slot's page that is open, with the preset set to the DualSense first.
# Returns whether the preset reads DualSense, which the 2D frame after it in
# the full run needs.
function Capture-PlayStationConfigBar {
    param($PadPage)
    $onDualSense = (@(Set-PlayStationDualSense -PadPage $PadPage)[-1] -eq $true)
    Start-Sleep -Milliseconds 500
    # Nothing but the answer leaves the function.
    if ($onDualSense) { Cap "pad-playstation-configbar" | Out-Null }
    else { Refuse-Shots @("pad-playstation-configbar") "the preset line was not set to the DualSense" | Out-Null }
    return [bool]$onDualSense
}

# The Nintendo slot (virtual Switch Pro, #246, 4.1.0): its picture with its
# preset line.
function Capture-NintendoConfigBar {
    if (-not (Want "pad-nintendo-configbar")) { return }
    if (Open-SlotPage -Type 5 -Label "Nintendo slot") {
        Tab "Preview" | Out-Null
        Wait-ModelStill -CeilingMs 3000
        Cap "pad-nintendo-configbar"
    } else { Refuse-Shots @("pad-nintendo-configbar") "the Nintendo slot's page did not open" }
}

# Haptic-tone audio controls (Controller-Audio.md). The "Play mirrored audio"
# + "High tones" groups render in the Audio group only for haptic-actuator
# pads (DeviceHasHaptics: Joy-Con / Pro / Steam / Deck / SC2026). The
# DualSense doesn't qualify, so its Audio group (pad-audio) lacks them. The
# synthetic Steam Controller (VID 28DE / PID 1102 -> Family.Steam) goes onto
# slot 1 alone, its Audio group is opened and taken, and it comes off again.
# The tail reaches it with the other devices already off slot 1. The
# focused pass, which calls it next to the DualShock 3's frames because it
# changes slot 1, takes them off first, as Capture-Ds3Shots does: a device
# already off the slot stays off.
function Capture-AudioHapticControls {
    if (-not (Want "pad-audio-haptic-controls")) { return }
    Write-Host "[3c] Haptic-tone audio controls (Steam Controller)"
    Nav "Devices"; Start-Sleep -Milliseconds 600
    foreach ($other in @("Xbox Series X GIP", "Logitech G29", "DualSense Wireless Controller")) {
        Assert-Staged (Assign-DeviceToSlot -DeviceNamePart $other -SlotNumberLabel "1" -Unassign) "unassigning $other from slot 1" | Out-Null
    }
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "Steam Controller (2015)" -SlotNumberLabel "1") "assigning Steam Controller (2015) to slot 1" | Out-Null
    Start-Sleep -Milliseconds 800
    if (Open-SlotPage -Type 0 -Label "Xbox slot (Steam haptics)") {
        # The frame waits for the Steam Controller to be the one picked: a
        # DualSense on the slot has an Audio group too, without the haptic
        # rows.
        if ((Select-MappedDevice "Steam Controller (2015)") -and (Tab "Audio")) { Start-Sleep -Milliseconds 700; Cap "pad-audio-haptic-controls" }
        else { Refuse-Shots @("pad-audio-haptic-controls") "the Steam Controller's Audio group did not open" }
    } else { Refuse-Shots @("pad-audio-haptic-controls") "the Xbox slot's page did not open" }
    Nav "Devices"; Start-Sleep -Milliseconds 600
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "Steam Controller (2015)" -SlotNumberLabel "1" -Unassign) "unassigning Steam Controller (2015) from slot 1" | Out-Null
}

# What a 2026 Steam Controller has of its own (7.1.0). Its grips play a
# game's DualSense haptics, with a gain and two cutoffs in the Audio group,
# and its trigger effects, with one strength in the Adaptive Triggers group.
# Steady Rumble is in the Force Feedback group. The haptics and the effects
# come from a virtual DualSense, so the stand-in goes onto the PlayStation
# slot alone, and the DualSense, which is on that slot for every other
# frame, comes off it first and goes back on after. The preset is set to
# "DualSense (PS5): Full", the one whose haptics the grips play: in the
# focused pass Capture-Ds3Preset leaves the DualShock 3 on the slot.
$script:SteamGripShots = @("pad-audio-steam-grips", "pad-triggers-steam-grips", "pad-rumble-steam-grips")
function Capture-SteamGripShots {
    if (@($script:SteamGripShots | Where-Object { Want $_ }).Count -eq 0) { return }
    Write-Host "[7.1.0] The grips of the 2026 Steam Controller"
    $pad = "Steam Controller (2026)"
    Nav "Devices"; Start-Sleep -Milliseconds 600
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "DualSense Wireless Controller" -SlotNumberLabel "2" -Unassign) "unassigning DualSense Wireless Controller from slot 2" | Out-Null
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart $pad -SlotNumberLabel "2") "assigning $pad to slot 2" | Out-Null
    Start-Sleep -Milliseconds 800
    $page = Open-SlotPage -Type 1 -Label "PlayStation slot (2026 Steam Controller)"
    if ($page -and (@(Set-PlayStationDualSense -PadPage $page -Full)[-1] -eq $true) -and (Select-MappedDevice $pad)) {
        Dismiss-AssignBanner | Out-Null
        if ((Tab "Audio") -and (Show-PadAnchor "pad-audio-steam-grips")) { Start-Sleep -Milliseconds 500; Cap "pad-audio-steam-grips" }
        else { Refuse-Shots @("pad-audio-steam-grips") "the haptics rows of the Audio group did not come into view" }
        # The Left Trigger on the Weapon effect, so its graph shows under
        # the strength, and back to Off after.
        if (Tab "Adaptive Triggers") { Start-Sleep -Milliseconds 700; Cap-WithChoice -Shot "pad-triggers-steam-grips" -Aid "AT_LeftTriggerMode" -Choice "Weapon" }
        else { Refuse-Shots @("pad-triggers-steam-grips") "the Adaptive Triggers group is not on the page" }
        if ((Tab "Force Feedback") -and (Show-PadAnchor "pad-rumble-steam-grips")) { Start-Sleep -Milliseconds 500; Cap "pad-rumble-steam-grips" }
        else { Refuse-Shots @("pad-rumble-steam-grips") "the Steady Rumble row did not come into view" }
    } else { Refuse-Shots $script:SteamGripShots "the 2026 Steam Controller is not on the PlayStation slot's DualSense (PS5): Full" }
    Nav "Devices"; Start-Sleep -Milliseconds 600
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart $pad -SlotNumberLabel "2" -Unassign) "unassigning $pad from slot 2" | Out-Null
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "DualSense Wireless Controller" -SlotNumberLabel "2") "assigning DualSense Wireless Controller to slot 2" | Out-Null
}

# A picker of the open macro step, expanded so its choices show: the one of
# the step's pickers whose list holds the named item. A picked step's fields
# stand inside the step's own list item (the StepItem template), so the
# search stays in the step. Returns the picker's expand pattern, or $null
# when the step shows no such picker, in which case the editor is
# photographed with the field as it is.
function Expand-StepCombo {
    param($Step, [string]$Item)
    $cbCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ComboBox)
    $liCond = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::ListItem)
    $combos = @()
    try { $combos = @($Step.FindAll($TD, $cbCond)) } catch { }
    foreach ($cb in $combos) {
        $exp = $null
        try { $exp = $cb.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern) } catch { continue }
        try { $exp.Expand(); Start-Sleep -Milliseconds 350 } catch { continue }
        $holds = $false
        try {
            foreach ($ci in $cb.FindAll($TD, $liCond)) {
                if ("$($ci.Current.Name)" -like "*$Item*") { $holds = $true; break }
            }
        } catch { }
        if ($holds) {
            Write-Host "  expanded the step's picker that holds '$Item'" -ForegroundColor Green
            return $exp
        }
        try { $exp.Collapse(); Start-Sleep -Milliseconds 150 } catch { }
    }
    Write-Host "  .. the open step shows no picker with '$Item'; the editor is taken with the field as it is" -ForegroundColor Yellow
    return $null
}

# The macro editor's shots, one row each: the macro picked in the Macros
# list by its name, whose first step is then opened in place. Combo names an
# item of a picker in that step, which is shown expanded. Switch names a
# switch of that step, turned on for the frame through its own pattern and
# off again after: the rows under Pressure-Scaled Rate show only while it
# is on. A shot with a row in the anchor table is framed from there. The
# macros are STEP 0's.
$script:MacroShots = @(
    @{ Shot = "macro-disconnect";       Macro = "Sleep Controller"; Combo = "Triggering Device" },
    @{ Shot = "macro-move-mouse";       Macro = "Center Cursor" },
    @{ Shot = "macro-repeat-key";       Macro = "Rapid Fire" },
    @{ Shot = "macro-turbo";            Macro = "Rapid Fire"; Switch = "Pressure-Scaled Rate" },
    @{ Shot = "macro-switch-layer";     Macro = "Aim Layer" },
    @{ Shot = "macro-set-chroma-color"; Macro = "Key Glow" },
    @{ Shot = "macro-open-menu";        Macro = "Open Abilities"; Combo = "Ability Bar" }
)

# The Macros part's shots on the controller page that is open, the Xbox
# slot's. pad-macros is the part with Quick Combo picked. macro-add-from-list
# is the same with the Add from List picker open: an Expand picks nothing,
# and an input is added only on a pick. Then the table's shots. Every pick
# is a list item's selection pattern and every scroll the section's own
# scroll pattern, so the pointer stays parked.
function Capture-MacroShots {
    $wanted = @($script:MacroShots | Where-Object { Want $_.Shot })
    $headWanted = @(@("pad-macros", "macro-add-from-list") | Where-Object { Want $_ })
    if ($wanted.Count -eq 0 -and $headWanted.Count -eq 0) { return }
    $all = @($headWanted) + @($wanted | ForEach-Object { $_.Shot })
    if (-not (Tab "Macros")) { Refuse-Shots $all "the Macros part did not open"; return }
    Dismiss-AssignBanner | Out-Null
    if ($headWanted.Count -gt 0) {
        if (Select-PadListItem -ListAid "MacroList" -Name "Quick Combo") {
            Set-PadScroll "MacrosSectionScroll"
            if (Want "pad-macros") { Start-Sleep -Milliseconds 500; Cap "pad-macros" }
            if (Want "macro-add-from-list") {
                $open = Open-PadPicker -Name "Add from List"
                if ($open) { Cap "macro-add-from-list" -AllowModal; Close-PadPicker $open }
                else { Refuse-Shots @("macro-add-from-list") "the Add from List picker did not open" }
            }
        } else {
            Refuse-Shots $headWanted "the Macros list holds no Quick Combo"
        }
    }
    foreach ($m in $wanted) {
        if (-not (Select-PadListItem -ListAid "MacroList" -Name $m.Macro)) {
            Refuse-Shots @($m.Shot) "the Macros list holds no $($m.Macro)"
            continue
        }
        Set-PadScroll "MacrosSectionScroll"
        $step = Select-PadListItem -ListAid "ActionsList" -Index 0
        if (-not $step) { Refuse-Shots @($m.Shot) "the first step of $($m.Macro) did not open"; continue }
        $switched = $null
        if ($m.ContainsKey("Switch")) {
            try {
                $sw = Find-UIA -Parent $step -Name $m.Switch -CT ([System.Windows.Automation.ControlType]::CheckBox)
                $swp = $sw.GetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern)
                if ($swp.Current.ToggleState -ne [System.Windows.Automation.ToggleState]::On) { $swp.Toggle(); $switched = $swp; Start-Sleep -Milliseconds 600 }
            } catch {
                Refuse-Shots @($m.Shot) "the step's $($m.Switch) switch would not turn on"
                continue
            }
        }
        if ($script:PadAnchors.ContainsKey($m.Shot) -and -not (Show-PadAnchor $m.Shot)) {
            Refuse-Shots @($m.Shot) "its part of the editor did not come into view"
            if ($switched) { try { $switched.Toggle() } catch { } }
            continue
        }
        $open = if ($m.ContainsKey("Combo")) { Expand-StepCombo -Step $step -Item $m.Combo } else { $null }
        Start-Sleep -Milliseconds 500
        Cap $m.Shot
        Close-PadPicker $open
        if ($switched) { try { $switched.Toggle(); Start-Sleep -Milliseconds 400 } catch { } }
    }
    Set-PadScroll "MacrosSectionScroll"
}

# The three shots of a mapping row's options on the Xbox slot, each on a row
# Write-SlotStructures set up: the row is picked through the list and shown
# under the picture with its options open (Open-PickedRow). A row is opened
# only for a shot that was asked for. A pick stays for the slot, so the
# recipe ends by letting go of it (Drop-RowPick). mapping-source-shaping is
# taken first, on a row opened in the list itself.
$script:RowOptionShots = @(
    @{ Shot = "mapping-sensitivity";   Output = "Left Stick X" },
    @{ Shot = "mapping-rapid-trigger"; Output = "Right Trigger" },
    @{ Shot = "pad-stick-trim";        Output = "Left Trigger" }
)
function Capture-RowOptionShots {
    $rows = @($script:RowOptionShots | Where-Object { Want $_.Shot })
    $shaping = Want "mapping-source-shaping"
    if ($rows.Count -eq 0 -and -not $shaping) { return }
    # A source's own line in the List view: the Right Stick X row, whose
    # first source Write-SlotStructures gave shaping and two inputs to wait
    # on. Selecting the row opens it in place, and its own scroll pattern
    # brings the whole of it into the list's view.
    if ($shaping) {
        $shRow = if (Tab "Mappings") { Select-MappingRow -Output "Right Stick X" } else { $null }
        if ($shRow) {
            try { $shRow.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { }
            Start-Sleep -Milliseconds 600
            Cap "mapping-source-shaping"
        } else {
            Refuse-Shots @("mapping-source-shaping") "the Right Stick X row did not open in the list"
        }
    }
    foreach ($r in $rows) {
        if (Open-PickedRow -Output $r.Output -Label $r.Shot) { Cap $r.Shot }
        else { Refuse-Shots @($r.Shot) "the $($r.Output) row's options did not open under the picture" }
    }
    Drop-RowPick | Out-Null
}

# The SDL Mapping card (#600 item 45) of the DualSense on the Xbox slot, from
# its title down with its More row open: how SDL reads the controller, its
# row, and beside each row of the slot the place SDL's row gives it
# (features/controller-database.md). The Right Trigger row reads "differs",
# since Write-SlotStructures made its source a Rapid Trigger. SDL reads only
# a controller that is connected, so this frame needs a real DualSense: a
# stand-in row's card says that the device is not connected, and then the
# frame is refused. A start of PadForge can take the controller away for some
# seconds, so the reading is waited for.
function Read-SdlMappingTexts {
    $page = Find-UIA -Aid "DevicesPageView"
    $panel = if ($page) { Find-UIA -Parent $page -Aid "Devices_PanelScroll" } else { $null }
    if (-not $panel) { return }
    $texts = New-Object System.Windows.Automation.PropertyCondition(
        [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
        [System.Windows.Automation.ControlType]::Text)
    foreach ($el in (Find-AllSafe $panel $texts)) { try { "$($el.Current.Name)" } catch { } }
}
function Capture-SdlMappingCard {
    if (-not (Want "devices-sdl-mapping") -or $script:RefusedShots -contains "devices-sdl-mapping") { return }
    Write-Host "[7.0.0] Devices: the SDL Mapping card"
    Nav "Devices"; Start-Sleep -Milliseconds 800
    if (-not (Select-DeviceByName36 "DualSense Wireless Controller")) {
        Refuse-Shots @("devices-sdl-mapping") "no DualSense Wireless Controller row"
        Close-DeviceFolds
        return
    }
    $readAs = @()
    $clock = [System.Diagnostics.Stopwatch]::StartNew()
    while ($readAs.Count -eq 0 -and $clock.Elapsed.TotalSeconds -lt 30) {
        $readAs = @(Read-SdlMappingTexts | Where-Object { $_.StartsWith("A gamepad, ", [StringComparison]::Ordinal) })
        if ($readAs.Count -eq 0) { Start-Sleep -Seconds 1 }
    }
    if ($readAs.Count -eq 0) {
        Refuse-Shots @("devices-sdl-mapping") "SDL reads no DualSense. This frame needs one that is connected"
        Close-DeviceFolds
        return
    }
    Write-Host "  read as: $($readAs[0])"
    $more = Find-UIA -Aid "Devices_More_SdlMapping"
    $fold = $null
    try {
        $fold = $more.GetCurrentPattern([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
        $fold.Expand()
        Start-Sleep -Milliseconds 600
    } catch { }
    $differs = @(Read-SdlMappingTexts | Where-Object { $_.EndsWith(", differs", [StringComparison]::Ordinal) })
    if ($fold -and $differs.Count -gt 0) {
        Write-Host "  marked: $($differs -join ' | ')"
        Cap-Device "devices-sdl-mapping"
    } else {
        Refuse-Shots @("devices-sdl-mapping") "the card's More row shows no row of the Xbox slot that differs from SDL's"
    }
    if ($fold) { try { $fold.Collapse() } catch { } }
    Close-DeviceFolds
}

# A row that a mouse steers (#600, features/mouse-steering.md): Left Stick X
# of the Xbox slot on Mouse Travel X with Centering on Spring, open in the
# List view with its settings. The merged mouse joins the slot for it, as the
# two mice of Capture-PeripheralTabs do, so it runs after every other shot of
# that slot's rows. Two restarts: the assignment, then the row
# (Set-MouseSteeringRow).
function Capture-MouseSteering {
    if (-not (Want "pad-mouse-steering") -or $script:RefusedShots -contains "pad-mouse-steering") { return }
    Write-Host "[7.0.0] Xbox slot: a row that a mouse steers"
    $okS = Ensure-DeviceAssigned -DeviceNamePart "All Mice (Merged)" -PadIndex 0 -SlotType 0 `
        -XmlPath $PadForgeXml -ExePath $PadForgeExe
    if (-not (@($okS)[-1] -eq $true)) {
        Refuse-Shots @("pad-mouse-steering") "the merged mouse was not staged on the Xbox slot"
        return
    }
    $script:MouseSteering = $true
    Ensure-MacrosLoaded -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
    # The next write of the settings file gives the row its own sources back.
    $script:MouseSteering = $false
    Start-Sleep -Milliseconds 2000
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    $ppS = Open-SlotPage -Type 0 -Label "Xbox slot (Mouse Steering)"
    if ($ppS) { Dismiss-AssignBanner | Out-Null }
    $steerRow = if ($ppS -and (Tab "Mappings")) { Select-MappingRow -Output "Left Stick X" } else { $null }
    $steerName = ""
    if ($steerRow) {
        try { $steerName = "$($steerRow.Current.Name)" } catch { }
        try { $steerRow.GetCurrentPattern([System.Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView() } catch { }
        Start-Sleep -Milliseconds 600
    }
    if ($steerName -like "*Mouse Travel*" -and (Find-UIA -Name "Travel to Full Lock")) { Cap "pad-mouse-steering" }
    else { Refuse-Shots @("pad-mouse-steering") "the Left Stick X row did not open on Mouse Travel X (it reads '$steerName')" }
    Drop-RowPick | Out-Null
}


# The Voice Macros dialog, opened from the picked microphone's Settings card.
function Capture-VoiceDialog {
    if (-not (Want "voice-phrases")) { return }
    # The dialog behind "Manage Voice Macros" is where phrases are registered.
    # Modal FluentWindows never appear in the UIA root child scan, so this
    # clicks the button, finds the modal that comes up, captures it and
    # closes it.
    # The button is among the Settings card's tools (#574), brought into view
    # first.
    Scroll-PaneToAnchor -Anchor "Manage Voice Macros" | Out-Null
    $voiceBtn = Find-UIA -Name "Manage Voice Macros" -CT ([System.Windows.Automation.ControlType]::Button)
    if ($voiceBtn) {
        Click-El $voiceBtn -Label "Manage Voice Macros" -Delay 1200 | Out-Null
        # The Voice Macros dialog (RegisterVoicePhraseDialog) is a wpf-ui
        # FluentWindow shown via ShowDialog, the same family as Pair /
        # NFC-register / the gesture recorder: Close-AnyModal CANNOT see it
        # (RootElement's Window enumeration never surfaces these), so the
        # 2026-08-19 run left it up, it disabled the main window, and every
        # later Cap photographed this dialog frozen over the Devices page
        # (midi-input, dsu-port-box, remote-link, devices-nfc,
        # nfc-live-preview, settings-community-configs all shipped as the
        # Voice Macros modal).
        #
        # Find it by ENUMERATION, not by foreground. Get-ForegroundDialogHwnd
        # needs the modal to hold foreground at the exact call moment and
        # returned Zero here, so the close was a no-op against Zero and the
        # dialog stayed up through the whole rest of the run.
        #
        # The frame waits for the dialog to be found. Taken before the
        # search, a dialog that never opened left the Devices page saved
        # under voice-phrases, as nfc-register once was.
        $voiceDlg = Find-DialogHwndByEnum
        if ($voiceDlg -and [IntPtr]$voiceDlg -ne [IntPtr]::Zero) {
            Cap "voice-phrases" -AllowModal
            Close-DialogHwnd $voiceDlg
        } else {
            Refuse-Shots @("voice-phrases") "the Voice Macros dialog did not open"
        }
        Close-AnyModal | Out-Null
    } else {
        Refuse-Shots @("voice-phrases") "'Manage Voice Macros' button not found"
    }
}


if ($Only.Count -gt 0) {
    Write-Host ""
    Write-Host "=== FOCUSED PASS ($($Only.Count) target(s)) ===" -ForegroundColor Cyan
    # PadForge saves its settings once it has loaded them, and that
    # "Settings saved" line outlasted Cap's own 12 s wait when the first
    # frame came at once: about.png of 2026-10-23 carried it.
    Wait-AfterRestartSave

    # Devices page, one selected device, one or more shots off that selection.
    $deviceTargets = @(
        @{ Match = "NFC";           Shots = @("devices-nfc", "nfc-live-preview") },
        @{ Match = "MIDI Keyboard"; Shots = @("midi-input", "midi-input-mode-devices-page") },
        @{ Match = "Microphone";    Shots = @("devices-voice") },
        @{ Match = "Consumer Control"; Shots = @("devices-consumer") },
        @{ Match = "PlayStation Move"; Shots = @("devices-move") },
        # The full product name. A bare "DualSense" also matches the
        # web-controller lane's "DualSense Web Controller 1" rows, which sort
        # ahead of the pad and have no Power section at all.
        @{ Match = "DualSense Wireless Controller"; Shots = @("devices-dualsense", "devices-power") },
        @{ Match = "Head Tracker"; Shots = @("devices-head-tracking") },
        # The synthetic analog keyboard (STEP 0).
        @{ Match = "Razer Huntsman V3 Pro"; Shots = @("devices-analog-keyboard") }
    )
    foreach ($t in $deviceTargets) {
        $wanted = @($t.Shots | Where-Object { Want $_ })
        if ($wanted.Count -eq 0) { continue }
        Write-Host "[focused] Devices: $($t.Match)"
        Nav "Devices"; Start-Sleep -Milliseconds 800
        if (Select-DeviceByName36 $t.Match) {
            foreach ($shot in $wanted) { Cap-Device $shot }
        } else {
            Refuse-Shots $wanted "no '$($t.Match)' row"
        }
        Close-DeviceFolds
    }

    if (Want "voice-phrases") {
        Write-Host "[focused] Devices: Voice Macros"
        Nav "Devices"; Start-Sleep -Milliseconds 800
        if (Select-DeviceByName36 "Microphone") { Capture-VoiceDialog }
        else { Refuse-Shots @("voice-phrases") "no Microphone device row" }
        Close-DeviceFolds
    }

    # Devices-page shots that need the PANEL scrolled, which is a different
    # scroll viewer from the device list.
    if (Want "devices-quick-charge") {
        Write-Host "[focused] Devices: Quick Charge row"
        Nav "Devices"; Start-Sleep -Milliseconds 800
        if (Select-DeviceByName36 "DualSense Wireless Controller") {
            # The row is in the Settings card near the panel's top (#574), so
            # the scroll can end at its first step.
            if (Scroll-PaneToAnchor -Anchor "Disconnect Bluetooth When Plugged In over USB") {
                Cap "devices-quick-charge"
            } else {
                Refuse-Shots @("devices-quick-charge") "Quick Charge row never came into view"
            }
            ScrollPane -Clicks 40
        } else {
            Refuse-Shots @("devices-quick-charge") "no DualSense Wireless Controller row"
        }
        Close-DeviceFolds
    }

    # The 6.1.0 panel for several devices and the Hidden fold (#611). Checks
    # Want, and writes the staging's assignments when the run has none.
    Capture-DevicesPickAndHidden

    # The Remote Link, Head Tracking and Motion Server pages of Extras, whose
    # shots need SEVERAL anchors in one frame (Capture-ExtrasPages). The
    # Lightbar Mirrors shot left with its section (#494): the Razer Chroma,
    # Logitech LIGHTSYNC and SteelSeries GG device rows replaced it.
    Capture-ExtrasCatalog
    Capture-ExtrasPages

    # Scrolled page sections. A fixed click count is a guess about page
    # LENGTH, and the page keeps growing: -40 reached the Community Configs
    # card when it was written and, once the Diagnostics section landed above
    # it, photographed HidHide instead. Scroll in steps and stop when the
    # anchor is actually on screen, so the shot cannot silently drift onto a
    # neighboring card.
    #
    # An anchor is matched as the view renders it, since a TextBlock's UIA
    # Name is what it draws. No title is uppercased in the view, so every
    # anchor is written as its string reads.
    $scrollTargets = @(
        # remote-link, dashboard-head-tracking and dsu-port-box are taken by
        # Capture-ExtrasPages above: each needs BOTH ends of its page in the
        # frame, which a single anchor cannot promise.
        # A Settings row names its group (#574): the page shows one group's
        # cards at a time. The five driver frames all frame the one Drivers
        # card, by its HIDMaestro row (the group's button is named Drivers
        # too), and settings-hidhide opens HidHide Options at its foot.
        @{ Shot = "settings-assignment-prompts"; Page = "Settings"; Group = "Input";    Anchor = "Assignment Prompts";       After = -4 },
        @{ Shot = "settings-handheld-buttons";  Page = "Settings";  Group = "Hardware"; Anchor = "Hardware Support";         After = 0 },
        @{ Shot = "settings-community-configs"; Page = "Settings";  Group = "Data";     Anchor = "Community Configs"; After = -10; Check = "Enable Community Configs" },
        @{ Shot = "settings-battery-alerts";    Page = "Settings";  Group = "Input";    Anchor = "Battery Alerts";           After = -6 },
        @{ Shot = "settings-drivers";           Page = "Settings";  Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
        @{ Shot = "settings-bthps3";            Page = "Settings";  Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
        @{ Shot = "settings-driver-cards";      Page = "Settings";  Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
        @{ Shot = "driver-status-flames";       Page = "Settings";  Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
        @{ Shot = "settings-hidhide";           Page = "Settings";  Group = "Drivers";  Anchor = "Whitelisted Applications"; After = -6; Options = $true },
        @{ Shot = "settings-steamvr";           Page = "Settings";  Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
        @{ Shot = "settings-diagnostics";       Page = "Settings";  Group = "Data";     Anchor = "Diagnostics";              After = -14 }
    )
    foreach ($t in $scrollTargets) {
        if (-not (Want $t.Shot)) { continue }
        Write-Host "[focused] $($t.Page) section: $($t.Shot)"
        if ($t.ContainsKey("Group")) {
            if (-not (Open-SettingsGroup $t.Group)) { Refuse-Shots @($t.Shot) "the $($t.Group) group did not open"; continue }
        } else {
            Nav $t.Page; Start-Sleep -Milliseconds 900
        }
        $optionsOpened = $t.ContainsKey("Options") -and (Set-HidHideOptions $true)
        if ($t.ContainsKey("Options") -and -not $optionsOpened) { Refuse-Shots @($t.Shot) "HidHide Options did not open"; continue }
        # A row may name a check box its card shows on. The staged settings
        # leave Community Configs off for the Workshop's cold-forge frame,
        # and the card hides its other controls while it is off. The full
        # run takes the card after Get Profiles' Community tab has turned it on. The
        # box is put back once the frame is taken.
        $wasOn = $null
        if ($t.ContainsKey("Check")) {
            $toggledAt = Get-Date
            $wasOn = Set-CheckBoxState -Name $t.Check -On $true
            if ($null -eq $wasOn) { Refuse-Shots @($t.Shot) "no '$($t.Check)' check box would turn on"; continue }
            if (-not $wasOn) {
                # Turning the box on sets off PadForge's save 2 s later, and
                # its "Settings saved" message then shows for 5 to 10 s: on
                # 2026-10-23 it was still there 12 s into the frame's own
                # wait. Both are waited out first.
                [void](Wait-SettingsSaved -Since $toggledAt -TimeoutMs 6000)
                [void](Wait-MessageClear -TimeoutSec 15)
            }
        }
        if (Scroll-ToAnchor -Anchor $t.Anchor) {
            # An anchor in view proves the card STARTS on screen, not that it
            # FITS: the Community Configs heading landed on the last visible
            # line with its opt-in checkbox and buttons below the fold. Where a
            # card is taller than its heading, keep scrolling past the anchor.
            if ($t.ContainsKey("After")) {
                ScrollContent -Clicks $t.After
                Start-Sleep -Milliseconds 500
            }
            Cap $t.Shot
        } else {
            Refuse-Shots @($t.Shot) "anchor '$($t.Anchor)' never came into view"
        }
        if ($wasOn -eq $false) { Set-CheckBoxState -Name $t.Check -On $false | Out-Null }
        if ($optionsOpened) { Set-HidHideOptions $false | Out-Null }
        ScrollContent -Clicks 80
    }

    if (Want "settings-updates") {
        Write-Host "[focused] Settings section: settings-updates"
        Capture-UpdatesCard
        ScrollContent -Clicks 80
    }
    Capture-SettingsSearch
    # The 6.1.0 theme builder and Record a Problem. Each checks Want.
    Capture-ThemeBuilder
    Capture-RecordProblemCard

    # The 5.0.0 recipes that need no slot staging. Each one checks Want
    # itself.
    Capture-WebPlainSection
    Capture-InputEngineCard
    Capture-LightGunSection
    Capture-PairDialog
    Capture-StarterGallery
    # The 5.2.0 cards and the Custom Formats window. Each checks Want.
    Capture-GameModsCard
    Capture-GameTelemetryCard
    Capture-TelemetryFormatEditor
    Capture-FalconSettingsCard
    Capture-KeyboardScreensCard
    # The 5.3.0 cards, rows and windows. Each checks Want.
    Capture-TwitchChatShots
    Capture-ScreenOverlayCard
    Capture-MapKeyLights
    Capture-ImportPreview
    # The 6.0.0 Crosshair, Magnifier, Automation and Plugins pages. Each
    # checks Want.
    Capture-CrosshairCard
    Capture-MagnifierCard
    Capture-AutomationCard
    Capture-PluginsCard
    # The 6.1.0 Touch Controller page and its Arrange window. Checks Want.
    Capture-TouchControllerShots

    # Unscrolled whole-page shots.
    $pageTargets = @(
        @{ Shot = "dashboard"; Page = "Dashboard" },
        # The same view under the two names the docs crop: the Polling rate
        # figure and a controller card. The full run takes all three together.
        @{ Shot = "dashboard-polling-readout"; Page = "Dashboard" },
        @{ Shot = "dashboard-slot-card"; Page = "Dashboard" },
        @{ Shot = "profiles";  Page = "Profiles" },
        @{ Shot = "devices";   Page = "Devices" },
        @{ Shot = "devices-facet-chips"; Page = "Devices" },
        @{ Shot = "settings";  Page = "Settings" },
        @{ Shot = "about";     Page = "About" }
    )
    foreach ($t in $pageTargets) {
        if (-not (Want $t.Shot)) { continue }
        Write-Host "[focused] page: $($t.Shot)"
        # The Settings frame is the General group, as the full run takes it.
        # The page opens on the group it was left on, and the 6.0.0 retake
        # photographed Hardware under this name.
        if ($t.Shot -eq "settings") {
            if (Open-SettingsGroup "General") { Cap "settings" } else { Refuse-Shots @("settings") "the General group did not open" }
            continue
        }
        Nav $t.Page; Start-Sleep -Milliseconds 800
        # The Devices frame shows the board's pick, the DualSense, with the
        # folds closed, as the full run takes it.
        if ($t.Page -eq "Devices") {
            Reset-DeviceFilters | Out-Null
            Select-DeviceByName36 "DualSense Wireless Controller" | Out-Null
            Close-DeviceFolds
            Set-DeviceListTop
        }
        Cap $t.Shot
    }

    # Pad-page tab shots on the PlayStation slot. These need an assignment
    # (the Audio group only appears when the slot's selected device has a
    # speaker) and, for the DSP shot, the EQ seeded ON so the curve and rows
    # render. Both are data, so both are written by XML and the app restarted,
    # the same way Ensure-DeviceAssigned and Seed-AudioDsp do it for the full
    # run. The full run's Seed-AudioDsp call sits inside the setup block that
    # -Only deliberately skips, which is why the first targeted run reported
    # "no focused recipe" for this name.
    $psTabTargets = @(
        @{ Shot = "pad-audio";     Tab = "Audio" },
        # The Gyro group from its top, as the full run takes it.
        @{ Shot = "pad-gyro";      Tab = "Gyro" },
        # The Touchpad section from its top, Swipe Haptics and Click
        # Haptics (#622) among its cards, as the full run takes it.
        @{ Shot = "pad-touchpad";  Tab = "Touchpad" },
        # Framed from the first card of the DSP chain (the anchor table).
        @{ Shot = "pad-audio-dsp"; Tab = "Audio"; Anchor = $true },
        # The touchpad's Momentum knobs under its mouse output's More row,
        # with the Gyro card's Aim Engage Button beside them.
        @{ Shot = "pad-touchpad-momentum"; Tab = "Touchpad"; Anchor = $true },
        # The Gyro Tilt line, framed from its card (the anchor table), as the
        # full run takes it on the same slot.
        @{ Shot = "pad-gyro-tilt"; Tab = "Gyro"; Anchor = $true },
        # A picker on its other choice and back (Cap-WithChoice), as the full
        # run takes them.
        @{ Shot = "pad-adaptive-triggers"; Tab = "Adaptive Triggers"; Aid = "AT_LeftTriggerMode"; Choice = "Weapon" },
        @{ Shot = "pad-lighting"; Tab = "Lighting"; Aid = "LightingModeBox"; Choice = "Audio Bands: Three Colors, Hard Transitions" },
        # The same card on the mode it opens on, Player Number with Input
        # Reactive off, the only one with the Keep the Game's Color row (#629).
        @{ Shot = "pad-lighting-game-color"; Tab = "Lighting"; Anchor = $true }
    )
    $psWanted = @($psTabTargets | Where-Object { Want $_.Shot })
    if ($psWanted.Count -gt 0) {
        Write-Host "[focused] PlayStation slot: $(($psWanted | ForEach-Object { $_.Shot }) -join ', ')"
        # PlayStation is pad index 1 in creation order (Xbox 0, PlayStation 1).
        Ensure-DeviceAssigned -DeviceNamePart "DualSense Wireless Controller" -PadIndex 1 -SlotType 1 `
            -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
        Seed-AudioDsp -DeviceGuid "bbbb2222-3333-4444-5555-666677778888" -DeviceNamePart "DualSense Wireless Controller" -PadIndex 1 `
            -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null

        # Two restarts just happened. Re-attach the UIA root before the
        # slot's page is asked for.
        Start-Sleep -Milliseconds 2500
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        if (Open-SlotPage -Type 1 -Label "PlayStation slot") {
            # The device-gated groups come onto the page only after the
            # slot's config binds and capability gating propagates, up to
            # ~10 s on a cold bring-up. Wait for the Audio group the way the
            # full run waits for Adaptive Triggers, instead of asking once
            # and giving up.
            $audioTab = Wait-PadTab -Name "Audio" -Tries 12 -DelayMs 1000
            if (-not $audioTab) {
                $names = if (Find-UIA -Aid "PadPageView") { (Get-PadSectionNames) -join ', ' } else { '(no PadPageView)' }
                Write-Host "  !! The Audio group never appeared. Sections seen: $names" -ForegroundColor Red
            }
            foreach ($t in $psWanted) {
                # Each shot starts from its group's top: the one before it
                # may have scrolled the column. The Audio group's arrival
                # says the DualSense's groups are on the page.
                if ($audioTab -and (Tab $t.Tab)) {
                    Start-Sleep -Milliseconds 900
                    if ($t.ContainsKey("Anchor") -and -not (Show-PadAnchor $t.Shot)) {
                        Refuse-Shots @($t.Shot) "its card did not come into view"
                        continue
                    }
                    Start-Sleep -Milliseconds 500
                    if ($t.ContainsKey("Choice")) { Cap-WithChoice -Shot $t.Shot -Aid $t.Aid -Choice $t.Choice }
                    else { Cap $t.Shot }
                } else {
                    Refuse-Shots @($t.Shot) "the DualSense's groups were not on the page, or the $($t.Tab) group did not open"
                }
            }
        } else {
            Refuse-Shots @($psWanted | ForEach-Object { $_.Shot }) "the PlayStation slot's page did not open"
        }
    }

    # ── The PlayStation slot's picture on the DualSense and the Nintendo
    #    slot's picture, through the full run's functions ──
    if (Want "pad-playstation-configbar") {
        Write-Host "[focused] PlayStation slot: pad-playstation-configbar"
        $psCb = Open-SlotPage -Type 1 -Label "PlayStation slot (config bar)"
        if ($psCb) {
            Tab "Preview" | Out-Null
            Start-Sleep -Milliseconds 600
            Dismiss-AssignBanner | Out-Null
            [void](Capture-PlayStationConfigBar -PadPage $psCb)
        } else { Refuse-Shots @("pad-playstation-configbar") "the PlayStation slot's page did not open" }
    }
    Capture-NintendoConfigBar

    # ── The 2D controller preview: Xbox slot, then PlayStation slot ──
    # A run asking for nothing but these opens every pad page in 2D from the
    # saved setting (STEP 0), so Set-ViewMode has nothing to click. A mixed run
    # toggles, waits for the app to save the view, and puts 3D back at the end.
    # The view is one global setting, so the PlayStation page opens in the same
    # view.
    $twoDWanted = @($script:TwoDShots | Where-Object { Want $_ })
    if ($twoDWanted.Count -gt 0) {
        Write-Host "[focused] 2D controller preview: $($twoDWanted -join ', ')"
        # Under -StageAll the full pass's staging already made these
        # assignments, the settings-file writes for the Xbox pad and the
        # mouse included. Repeating them toggled the Xbox pad off and on a
        # second time and restarted the app twice, so the two blocks below
        # run only without it.
        $staged = $true
    }
    if ($twoDWanted.Count -gt 0 -and -not $script:Staged) {
        # The full pass's own staging for slots 1 and 2. Assigning through the
        # Devices page runs auto-map, which gives the Xbox slot the mapped rows
        # the annotation chips draw from. Writing MapTo alone leaves every row
        # without a source. A failed assignment skips the shots rather than
        # photographing a slot that is not staged.
        Nav "Devices"; Start-Sleep -Milliseconds 1500
        $staged = $true
        foreach ($a in @(@("DualSense Wireless Controller", "1", $false), @("DualSense Wireless Controller", "2", $false),
                         @("Xbox Series X GIP", "1", $true), @("Logitech G29", "1", $false))) {
            $ok = if ($a[2]) { Assign-DeviceToSlot -DeviceNamePart $a[0] -SlotNumberLabel $a[1] -Reassert | Select-Object -Last 1 }
                  else { Assign-DeviceToSlot -DeviceNamePart $a[0] -SlotNumberLabel $a[1] | Select-Object -Last 1 }
            if ($ok -ne $true) { $staged = $false }
        }
        # The app writes its settings 2 s after the last change
        # (SettingsService.PersistQuietMs), and Ensure-DeviceAssigned kills it
        # first thing. Wait until every assignment above is in the file, as
        # saved after the last click.
        if ($staged) {
            # Slots 1 and 2 on the Devices page: the Xbox slot (type 0) and
            # the PlayStation slot (type 1).
            $staged = Wait-SavedAssignments -LastClick (Get-Date) -Pairs @(
                @("DualSense Wireless Controller", 0), @("DualSense Wireless Controller", 1),
                @("Xbox Series X GIP", 0), @("Logitech G29", 0))
        }
    }
    if ($twoDWanted.Count -gt 0 -and -not $staged) {
        Refuse-Shots $twoDWanted "the slots were not staged"
    }
    if ($twoDWanted.Count -gt 0 -and $staged -and -not $script:Staged) {
        $x = Ensure-DeviceAssigned -DeviceNamePart "Xbox Series X GIP" -PadIndex 0 -SlotType 0 `
            -XmlPath $PadForgeXml -ExePath $PadForgeExe | Select-Object -Last 1
        # Every synthetic device is offline, so nothing above starts the
        # engine. The full pass forges because the merged mouse, a real device,
        # sits on the keyboard-and-mouse slot (pad 3 in creation order). Without
        # it the sidebar's foot reads 0 Hz Idle beside a set that reads Forging.
        $m = Ensure-DeviceAssigned -DeviceNamePart "All Mice (Merged)" -PadIndex 3 -SlotType 4 `
            -XmlPath $PadForgeXml -ExePath $PadForgeExe | Select-Object -Last 1
        if ($x -ne $true -or $m -ne $true) {
            Refuse-Shots $twoDWanted "the Xbox or keyboard-and-mouse slot was not staged"
            $staged = $false
        }
    }
    if ($twoDWanted.Count -gt 0 -and $staged) {
        Start-Sleep -Milliseconds 2500
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        $padPage = Open-SlotPage -Type 0 -Label "Xbox slot"
        if ($padPage) {
            Tab "Preview" | Out-Null
            Start-Sleep -Milliseconds 600
            Dismiss-AssignBanner | Out-Null
            Wait-EngineForging | Out-Null
            if (Set-ViewMode '2D') {
                Start-Sleep -Milliseconds 600
                Cap "pad-controller-2d"
                Capture-2DAnnotationOverlay
                if (Want "2d-touchpad-finger-dots") {
                    $psPage = Open-SlotPage -Type 1 -Label "PlayStation slot"
                    if ($psPage) {
                        Tab "Preview" | Out-Null
                        Start-Sleep -Milliseconds 1500
                        Dismiss-AssignBanner | Out-Null
                        Wait-EngineForging | Out-Null
                        # The 2D art follows the preset, so the frame is
                        # taken only on the DualSense preset, as in the
                        # full pass.
                        $psPresetNow = "$(Get-PresetText)"
                        if ($psPresetNow -like "*DualSense*" -and $psPresetNow -notlike "*Edge*") { Cap "2d-touchpad-finger-dots" }
                        else { Refuse-Shots @("2d-touchpad-finger-dots") "the PlayStation slot's preset reads '$psPresetNow', not the DualSense" }
                    } else {
                        Refuse-Shots @("2d-touchpad-finger-dots") "the PlayStation pad page did not open"
                    }
                }
                # A 2D-only run stays in 2D. A mixed run needs 3D back for what follows.
                if (-not $script:Start2D -and -not (Set-ViewMode '3D')) {
                    $script:StateFailures += "the 3D view did not come back after the 2D preview shots"
                    Write-Host "  !! 3D view did not come back" -ForegroundColor Red
                }
            } else {
                Refuse-Shots $twoDWanted "the 2D view did not open"
            }
        } else {
            Refuse-Shots $twoDWanted "the Xbox pad page did not open"
        }
    }

    # ── Profiles page, and the modal that hangs off it ──
    if (Want "profiles-external-control") {
        Write-Host "[focused] Profiles: external control card"
        Nav "Profiles"; Start-Sleep -Milliseconds 900
        Capture-ExternalControl
    }
    if (Want "profile-polling-override") {
        Write-Host "[focused] Profiles: edit dialog polling override"
        Capture-ProfilePollingOverride
    }

    # ── Xbox slot: the source pickers ──
    # Capture-SourcePicker reads the full run's slot 1: the DualSense
    # assigned through the Devices page, so the app maps its rows and it is
    # every row's primary, with the Aim shift layer beside the base one.
    # A focused run skips that staging, so stage it the same way here:
    # assign in the UI, let the save land, then write the macros and layers.
    # A settings-file assignment alone maps no rows.
    $pickWanted = @($script:SourcePickerTargets | Where-Object { Want $_.Shot })
    if ($pickWanted.Count -gt 0) {
        Write-Host "[focused] Xbox slot: DualSense and the Aim layer for the source pickers"
        $dsOk = $true
        if (-not $script:Staged) {
            Nav "Devices"; Start-Sleep -Milliseconds 1200
            $dsOk = Assign-DeviceToSlot -DeviceNamePart "DualSense Wireless Controller" -SlotNumberLabel "1"
        }
        if (Assert-Staged $dsOk "assigning DualSense Wireless Controller to slot 1") {
            # The leading comma keeps a one-pair list a list of pairs. @(@(a, b))
            # flattens to a and b, and indexing the 0 threw under StrictMode,
            # which Wait-SavedAssignments reports as an unreadable file.
            Assert-Staged (Wait-SavedAssignments -LastClick (Get-Date) -Pairs @(
                , @("DualSense Wireless Controller", 0))) "saving the DualSense assignment" | Out-Null
            Ensure-MacrosLoaded -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
            Write-Host "[focused] Source pickers: $(($pickWanted | ForEach-Object { $_.Shot }) -join ', ')"
            Capture-SourcePickerSet $pickWanted
        }
    }

    # ── Xbox slot: the Macros and Menus parts ──
    # Both need slot 0's authored content, which the setup block writes
    # whether or not -Only is in play (Ensure-MacrosLoaded is inside the
    # assignment block, so a focused run rebuilds it here instead). The two
    # recipes are the full run's (Capture-MacroShots, Capture-MenuShots), and
    # each takes what was asked for.
    $xboxSlotTargets = @(@($script:MacroShots | ForEach-Object { $_.Shot }) +
        @("pad-macros", "macro-add-from-list", "pad-menus", "menu-macro-cell", "menu-open-menu-cell", "menu-icon-packs") +
        @($script:MenuStyleShots | ForEach-Object { $_.Shot }))
    $xboxWanted = @($xboxSlotTargets | Where-Object { Want $_ })
    if ($xboxWanted.Count -gt 0) {
        Write-Host "[focused] Xbox slot: $($xboxWanted -join ', ')"
        Ensure-MacrosLoaded -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
        Start-Sleep -Milliseconds 2000
        $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        if (Open-SlotPage -Type 0 -Label "Xbox slot (Macros and Menus)") {
            Capture-MacroShots
            Capture-MenuShots
        } else {
            Refuse-Shots $xboxWanted "the Xbox slot's page did not open"
        }
    }

    # ── Xbox slot: the 3D view, the Guide Button LED and Bass Shakers ──
    # The full run takes these on its Xbox slot tour: the 3D view on the slot's
    # first tab with the default device selected, then the Guide LED card with
    # the Xbox pad selected, and Bass Shakers right after it, the pad still
    # selected. Without -StageAll the Xbox pad is written onto the slot here.
    # The Sticks, Force Feedback, Impulse Triggers and Wheel frames joined it
    # in the 6.1.0 prep, which had to retake them.
    $xboxTourShots = @("pad-controller-3d", "pad-config-tabs", "pad-mapping-annotations", "3d-model-annotation-overlay",
                       "pad-sticks", "pad-sticks-deadzone-dropdown", "pad-sticks-sensitivity-dropdown", "pad-sticks-boundary-calibration",
                       "pad-triggers", "pad-triggers-sensitivity-dropdown", "pad-trigger-instrument",
                       "pad-forcefeedback", "pad-motor-activity",
                       "pad-trigger-routing", "pad-lighting-guide-led", "pad-bass-shakers", "pad-impulse-triggers", "pad-wheel")
    $xboxTourWanted = @($xboxTourShots | Where-Object { Want $_ })
    if ($xboxTourWanted.Count -gt 0) {
        Write-Host "[focused] Xbox slot tour: $($xboxTourWanted -join ', ')"
        $needXboxPad = (Want "pad-lighting-guide-led") -or (Want "pad-bass-shakers") -or (Want "pad-impulse-triggers")
        if ($needXboxPad -and -not $script:Staged) {
            Ensure-DeviceAssigned -DeviceNamePart "Xbox Series X GIP" -PadIndex 0 -SlotType 0 `
                -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        }
        if ((Want "pad-wheel") -and -not $script:Staged) {
            Ensure-DeviceAssigned -DeviceNamePart "Logitech G29" -PadIndex 0 -SlotType 0 `
                -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        }
        $ppT = Open-SlotPage -Type 0 -Label "Xbox slot (tour)"
        if ($ppT) {
            # The 3D view as the page opens, its header's section row, and
            # the view with its tags and leader lines, which a fresh page
            # shows (Capture-AnnotationOverlay). Cap passes over a name
            # that was not asked for.
            $viewWanted = @(@("pad-controller-3d", "pad-config-tabs", "pad-mapping-annotations", "3d-model-annotation-overlay") | Where-Object { Want $_ })
            if ($viewWanted.Count -gt 0) {
                Tab "Preview" | Out-Null
                Dismiss-AssignBanner | Out-Null
                Wait-ModelStill -CeilingMs 3000
                Cap "pad-controller-3d"
                Cap "pad-config-tabs"
                Capture-AnnotationOverlay -Aid "AnnotationToggle" -Label "Annotation toggle (3D)" `
                    -Shots @("pad-mapping-annotations", "3d-model-annotation-overlay") `
                    -FallbackPoint { param($p, $s) @([int]($p.Right - 113 * $s), [int]($p.Top + 22 * $s)) }
            }
            # The stick cards and their Range part, as the full run takes
            # them after the mapping rows.
            if (Want "pad-sticks") {
                if (Tab "Sticks") { Start-Sleep -Milliseconds 500; Cap "pad-sticks" }
                else { Refuse-Shots @("pad-sticks") "the Sticks part did not open" }
            }
            # The two stick pickers open, through the full run's function.
            if ((Want "pad-sticks-deadzone-dropdown") -or (Want "pad-sticks-sensitivity-dropdown")) {
                if (Tab "Sticks") {
                    Capture-PadPickerFrame -Shot "pad-sticks-deadzone-dropdown" -Aid "DeadZoneShapeCombo" -Refusal "the Deadzone Shape picker did not open"
                    Capture-PadPickerFrame -Shot "pad-sticks-sensitivity-dropdown" -Aid "SensitivityBothCombo" -Refusal "the Sensitivity picker did not open"
                } else {
                    Refuse-Shots @(@("pad-sticks-deadzone-dropdown", "pad-sticks-sensitivity-dropdown") | Where-Object { Want $_ }) "the Sticks part did not open"
                }
            }
            if (Want "pad-sticks-boundary-calibration") {
                if ((Tab "Sticks") -and (Show-PadAnchor "pad-sticks-boundary-calibration")) { Start-Sleep -Milliseconds 400; Cap "pad-sticks-boundary-calibration" }
                else { Refuse-Shots @("pad-sticks-boundary-calibration") "the Range part did not come into view" }
            }
            # The trigger cards, their Sensitivity picker open, and their RAW
            # and OUT bars, as the full run takes them after the sticks.
            if (Want "pad-triggers") {
                if (Tab "Triggers") { Start-Sleep -Milliseconds 500; Cap "pad-triggers" }
                else { Refuse-Shots @("pad-triggers") "the Triggers part did not open" }
            }
            if (Want "pad-triggers-sensitivity-dropdown") {
                $open = if ((Tab "Triggers") -and (Show-PadAnchor "pad-triggers-sensitivity-dropdown")) { Open-PadPicker -Aid "TriggerPresetCombo" } else { $null }
                if ($open) { Cap "pad-triggers-sensitivity-dropdown"; Close-PadPicker $open }
                else { Refuse-Shots @("pad-triggers-sensitivity-dropdown") "the trigger's Sensitivity picker did not open" }
            }
            if (Want "pad-trigger-instrument") {
                if ((Tab "Triggers") -and (Show-PadAnchor "pad-trigger-instrument")) { Start-Sleep -Milliseconds 400; Cap "pad-trigger-instrument" }
                else { Refuse-Shots @("pad-trigger-instrument") "the trigger's RAW bar did not come into view" }
            }
            # The Force Feedback group and its Motor Activity well, before the
            # Xbox pad is picked, as the full run takes them.
            if (Want "pad-forcefeedback") {
                if (Tab "Force Feedback") { Cap "pad-forcefeedback" }
                else { Refuse-Shots @("pad-forcefeedback") "the Force Feedback group did not open" }
            }
            if (Want "pad-motor-activity") {
                if ((Tab "Force Feedback") -and (Show-PadAnchor "pad-motor-activity")) { Start-Sleep -Milliseconds 400; Cap "pad-motor-activity" }
                else { Refuse-Shots @("pad-motor-activity") "the motor activity panel did not come into view" }
            }
            # The Audio Rumble card with Trigger Routing under it, before
            # the Xbox pad is picked, as the full run takes it.
            if (Want "pad-trigger-routing") {
                if ((Tab "Force Feedback") -and (Show-PadAnchor "pad-trigger-routing")) { Start-Sleep -Milliseconds 400; Cap "pad-trigger-routing" }
                else { Refuse-Shots @("pad-trigger-routing") "the Audio Rumble card did not come into view" }
            }
            if ($needXboxPad) {
                if (Select-MappedDevice "Xbox Series X GIP") {
                    if (Want "pad-lighting-guide-led") {
                        if ((Tab "Lighting") -and (Show-PadAnchor "pad-lighting-guide-led")) {
                            Start-Sleep -Milliseconds 700
                            Cap-WithChoice -Shot "pad-lighting-guide-led" -Within "GuideLedCard" -Choice "Fixed Brightness"
                        }
                        else { Refuse-Shots @("pad-lighting-guide-led") "the Xbox pad's Guide Button LED card did not come into view" }
                    }
                    if (Want "pad-bass-shakers") {
                        if (Tab "Bass Shakers") { Start-Sleep -Milliseconds 800; Cap "pad-bass-shakers" }
                        else { Refuse-Shots @("pad-bass-shakers") "the Bass Shakers group did not open" }
                    }
                    if (Want "pad-impulse-triggers") {
                        if (Tab "Impulse Triggers") { Start-Sleep -Milliseconds 700; Cap "pad-impulse-triggers" }
                        else { Refuse-Shots @("pad-impulse-triggers") "the Impulse Triggers group did not open" }
                    }
                } else { Refuse-Shots @("pad-lighting-guide-led", "pad-bass-shakers", "pad-impulse-triggers") "the Xbox pad is not in the Driven by line" }
            }
            # The G29's Wheel group, as the full run takes it.
            if (Want "pad-wheel") {
                if ((Select-MappedDevice "Logitech G29") -and (Tab "Wheel")) { Start-Sleep -Milliseconds 700; Cap "pad-wheel" }
                else { Refuse-Shots @("pad-wheel") "the G29's Wheel group did not open" }
            }
        } else { Refuse-Shots $xboxTourWanted "the Xbox slot did not open" }
    }

    # ── Xbox slot: the Centering card in Vehicle mode, the Release Test
    #    window after a run, and the Gyro card's Engage line (6.0.0) ──
    # Each checks Want, and each stages what a run with no staging lacks.
    Capture-WheelCentering
    Capture-WheelReleaseTest
    Capture-GyroEngage

    # ── The Profiles page's In front now line, and the Extended, Keyboard +
    #    Mouse, MIDI and VR slots' own frames ──
    # The full run's recipes. Each checks Want, and each stages what a run
    # with no staging lacks.
    Capture-ForegroundReadout
    Capture-ExtendedSlot
    Capture-KbmSlot
    Capture-MidiSlot
    Capture-VrSlot

    # ── Extended slot: the Wii Remote's Pointer and Grip cards, and the
    #    Valve personas ──
    $extWanted = @(@("pad-gyro-grip", "pad-pointer", "wii-pointer-mode",
                     "pad-extended-steam-controller", "pad-extended-steam-deck") |
                   Where-Object { Want $_ })
    if ($extWanted.Count -gt 0) {
        Write-Host "[focused] Extended slot: $($extWanted -join ', ')"
        # Extended is VirtualControllerType 2. Ensure-DeviceAssigned resolves
        # the pad index from the type rather than trusting a number, and the
        # slot's page opens through its sidebar entry, found by the type too.
        $wiiWanted = @(@("pad-gyro-grip", "pad-pointer", "wii-pointer-mode") | Where-Object { Want $_ })
        if ($wiiWanted.Count -gt 0) {
            Ensure-DeviceAssigned -DeviceNamePart "Wii Remote" -PadIndex 4 -SlotType 2 `
                -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
        }
        if ($wiiWanted.Count -gt 0) {
            if (-not (Open-SlotPage -Type 2 -Label "Extended slot (Wii Remote)")) {
                Refuse-Shots $wiiWanted "the Extended slot's page did not open"
            } else {
                # The dropdown carries the device's full product name, and the
                # owner's real pad is enumerated as "Nintendo Wii Remote", so
                # the synthetic is skipped as a duplicate. Match the substring
                # both forms share rather than either exact label.
                if (-not (Select-MappedDevice "Wii Remote")) {
                    Refuse-Shots $wiiWanted "the Wii Remote is not in the Extended slot's Driven by line, so its assignment did not land"
                } else {
                    if (Want "pad-gyro-grip") {
                        # Grip is a fold card of the Gyro group, GyroGripCard,
                        # brought to the top of the section's column.
                        if ((Tab "Gyro") -and (Show-PadAnchor "pad-gyro-grip")) {
                            Start-Sleep -Milliseconds 900
                            Cap "pad-gyro-grip"
                        } else { Refuse-Shots @("pad-gyro-grip") "the Grip card did not come into view" }
                    }
                    if ((Want "pad-pointer") -or (Want "wii-pointer-mode")) {
                        # The Pointer group gates on HasIrCamera, which
                        # propagates a few seconds after the slot binds.
                        if (-not (Wait-PadTab -Name "Pointer" -Tries 8 -DelayMs 800)) {
                            Refuse-Shots @("pad-pointer", "wii-pointer-mode") "the Pointer group never appeared"
                        } else {
                            Start-Sleep -Milliseconds 800
                            if (Want "pad-pointer") { Cap "pad-pointer" }
                            if (Want "wii-pointer-mode") {
                                # The Pointer Mode picker, by its name and
                                # through its own patterns.
                                if (Select-PadComboItem -ComboName "Pointer Mode" -ItemName "FPS Mouse") {
                                    Start-Sleep -Milliseconds 900
                                    Cap "wii-pointer-mode"
                                } else { Refuse-Shots @("wii-pointer-mode") "the Pointer Mode picker did not take FPS Mouse" }
                            }
                        }
                    }
                }
            }
        }
        # Extended is pad index 4 in creation order, which the preset is
        # written by. Its page opens through the slot's sidebar entry.
        foreach ($vpF in @(
            @{ Shot = "pad-extended-steam-controller"; Id = "steam-controller-2" },
            # steam-deck-composite, not the plain steam-deck: only the
            # composite has an entry in ValveReportPackers.ByProfileId, so
            # the plain id falls back to a generic gamepad frame and is the
            # least representative of the five. Both resolve to the same
            # Deck body in the picture in Buttons.
            @{ Shot = "pad-extended-steam-deck";       Id = "steam-deck-composite" })) {
            if (-not (Want $vpF.Shot)) { continue }
            if (-not (Set-SlotPreset -PadIndex 4 -ProfileId $vpF.Id -XmlPath $PadForgeXml -ExePath $PadForgeExe -ClearCustomize)) {
                Refuse-Shots @($vpF.Shot) "the $($vpF.Id) preset could not be written to the Extended slot"
                continue
            }
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
            if (-not (Open-SlotPage -Type 2 -Label "Extended slot ($($vpF.Id))")) {
                Refuse-Shots @($vpF.Shot) "the Extended slot's page did not open"
                continue
            }
            Tab "Preview" | Out-Null
            # The Helix host rebuilds the persona's mesh on the profile
            # change. The frame is done once the controller view has held
            # still for 300 ms.
            Wait-ModelStill -CeilingMs 3000
            Dismiss-AssignBanner | Out-Null
            Wait-EngineForging | Out-Null
            # ASK THE CONTROL WHAT IT IS SHOWING. The file said the id had
            # landed and the page was still on Custom.
            $seenV = Get-PresetText
            if (-not $seenV -or $seenV -notmatch '(?i)steam') {
                Refuse-Shots @($vpF.Shot) "the preset reads '$seenV', not a Valve persona"
                continue
            }
            Write-Host "  preset on screen: $seenV" -ForegroundColor Green
            Cap $vpF.Shot
        }
    }

    # ── Mapping grid editors: the Xbox slot's rows and the PlayStation
    #    slot's Motion Roll row ──
    # The rows exist only after an auto-map, and an auto-map runs only on an
    # assignment made through the Devices page, so this stages the way the 2D
    # entry does, then lets Ensure-MacrosLoaded write the rows these shots show
    # (Write-SlotStructures) with the app closed.
    $xboxGridShots = @("pad-mappings", "mapping-source-shaping", "mapping-sensitivity", "mapping-rapid-trigger", "pad-stick-trim", "icon-picker",
        "devices-sdl-mapping", "pad-mouse-steering")
    $gridWanted = @($xboxGridShots | Where-Object { Want $_ })
    $motionWanted = Want "mapping-motion-rows"
    if ($gridWanted.Count -gt 0 -or $motionWanted) {
        Write-Host "[focused] Mapping grid: $((@($gridWanted) + @(if ($motionWanted) { 'mapping-motion-rows' })) -join ', ')"
        $gridStaged = $true
        $pairs = @()
        # -StageAll made these assignments already, through the same Devices
        # page clicks, so the wait below only confirms they are saved.
        if (-not $script:Staged) { Nav "Devices"; Start-Sleep -Milliseconds 1500 }
        if ($gridWanted.Count -gt 0 -and -not $script:Staged) {
            foreach ($a in @(@("DualSense Wireless Controller", "1", $false), @("Xbox Series X GIP", "1", $true))) {
                $ok = if ($a[2]) { Assign-DeviceToSlot -DeviceNamePart $a[0] -SlotNumberLabel $a[1] -Reassert | Select-Object -Last 1 }
                      else { Assign-DeviceToSlot -DeviceNamePart $a[0] -SlotNumberLabel $a[1] | Select-Object -Last 1 }
                if ($ok -ne $true) { $gridStaged = $false }
            }
            $pairs += , @("DualSense Wireless Controller", 0)
            $pairs += , @("Xbox Series X GIP", 0)
        }
        if ($gridWanted.Count -gt 0 -and $script:Staged) {
            $pairs += , @("DualSense Wireless Controller", 0)
            $pairs += , @("Xbox Series X GIP", 0)
        }
        if ($motionWanted) {
            if (-not $script:Staged) {
                $ok = Assign-DeviceToSlot -DeviceNamePart "DualSense Wireless Controller" -SlotNumberLabel "2" | Select-Object -Last 1
                if ($ok -ne $true) { $gridStaged = $false }
            }
            $pairs += , @("DualSense Wireless Controller", 1)
        }
        if ($gridStaged) { $gridStaged = Wait-SavedAssignments -LastClick (Get-Date) -Pairs $pairs }
        if (-not $gridStaged) {
            Refuse-Shots (@($gridWanted) + @(if ($motionWanted) { "mapping-motion-rows" })) "the grid slots were not staged"
        } else {
            Ensure-MacrosLoaded -XmlPath $PadForgeXml -ExePath $PadForgeExe | Out-Null
            Start-Sleep -Milliseconds 2000
            $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
            if ($gridWanted.Count -gt 0) {
                $ppG = Open-SlotPage -Type 0 -Label "Xbox slot (Mappings)"
                if ($ppG -and (Tab "Mappings")) {
                    Dismiss-AssignBanner | Out-Null
                    Start-Sleep -Milliseconds 800
                    Cap "pad-mappings"
                    if (Want "icon-picker") { Capture-IconPicker }
                    # Each row's options open only for a shot that was asked
                    # for, and the last leaves a fresh process behind it.
                    Capture-RowOptionShots
                } else { Refuse-Shots $gridWanted "the Xbox slot's Mappings tab did not open" }
                Capture-SdlMappingCard
            }
            if ($motionWanted) {
                $ppP = Open-SlotPage -Type 1 -Label "PlayStation slot (Motion Roll)"
                if ($ppP) { Dismiss-AssignBanner | Out-Null; Capture-MotionRow }
                else { Refuse-Shots @("mapping-motion-rows") "the PlayStation pad page did not open" }
            }
        }
    }

    # Last: it changes the PlayStation slot's preset for the rest of the run.
    Capture-Ds3Preset

    # The web controller's pages, then the 5.1.0 recipes, then the
    # colorways: the language shots take the interface out of English and
    # put it back, and the colorways' scene rewrites the staged settings.
    Capture-Workshop
    Capture-AddController
    Capture-HomeFirstRun
    Capture-Search
    Capture-WebShots
    Capture-PlayPageShots
    Capture-RemotePlayLive
    Capture-WatchShots
    Capture-UninstallPreviews
    Capture-MouseSteering
    Capture-PeripheralTabs
    Capture-ScreenColorLighting
    Capture-FalconPadShots
    Capture-LanguageShots
    Capture-Colorways

    # Next to last: the haptic-tone controls put the 2015 Steam Controller
    # on slot 1 alone, and the 2026 one's frames put it on slot 2 alone.
    # Last of all: the DualShock 3's frames take every other
    # device off slot 1, as the tail does.
    Capture-AudioHapticControls
    Capture-SteamGripShots
    Capture-Ds3Shots

    # Missed means this run did not write it. Existence alone passed the four
    # picker shots of the 5.0.0 prep's first targeted run, which no focused
    # recipe took, because run 11 had left files under their names.
    $missed = @($Only | Where-Object {
        $mp = Join-Path $script:OutputDir "$_.png"
        -not (Test-Path $mp) -or ($script:CaptureRunStart -and (Get-Item $mp).LastWriteTime -lt $script:CaptureRunStart)
    })
    if ($missed.Count -gt 0) {
        # A name the run did not write is a shot it did not take, so it
        # counts toward the exit code as a refused shot does. A recipe that
        # stopped before its Cap or its Refuse-Shots, or a name no focused
        # recipe takes, leaves no fresh file, and only this list counts it.
        # A name a recipe already refused is not added again.
        $script:RefusedShots += @($missed | Where-Object { $script:RefusedShots -notcontains $_ })
        Write-Host ""
        Write-Host "!! -Only names with no focused recipe (or that failed): $($missed -join ', ')" -ForegroundColor Red
        Write-Host "!! Add them to the focused pass rather than running the whole harness." -ForegroundColor Red
    }
    Write-Host ""
    Write-Host "Focused pass done." -ForegroundColor Green
    # Not a return. A return here left the script from inside the try, so the
    # lines below the finally never ran: the transcript stayed open,
    # capture.lock kept this PID, and the run ended with exit code 0 whatever
    # it had refused. The flag skips the passes behind this one instead.
    $script:FocusedPassRan = $true
}

# An -Only run ends at the focused pass. From here to STEP 4 are the per-page
# passes and the tail, which run only when the focused pass did not.
if (-not $script:FocusedPassRan) {
# ==============================================================================
# STEP 3: Capture all pages
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 3: Capture pages ===" -ForegroundColor Cyan
$n = 0
# Count of NUMBERED blocks below, which is what Next() advances, not the number
# of screenshots (several blocks take more than one shot). This read 62, so a
# complete run ended far short of its own total and looked like it had skipped
# steps on a script that runs for many minutes.
#
# 39, not the 37 Next calls written in the source: the one inside the Gyro /
# Audio / Touchpad loop runs three times, so it contributes 3 rather than 1.
$total = 39

function Next { $script:n++; return $script:n }

if (-not $SkipToTail) {
# ---- 1. Home ----
# Home took the Dashboard's place in PadForge 6 (#574). Its sidebar entry
# kept the id Nav_Dashboard, so Nav still asks for "Dashboard", and the
# shots keep the file names the docs link.
Write-Host "[$(Next)/$total] Home"
Nav "Dashboard"; Start-Sleep -Milliseconds 500; Cap "dashboard"
# A Home slot card (Dashboard.md) and the live polling-rate readout on the
# engine card (Input-Precision.md). Both live in Home's top view: the engine
# card carries the live Hz between its state and its Stop button while the
# engine is forging (5 slots exist by now), and the slot cards sit under it
# and the offer, when there is one. Same unscrolled view as "dashboard". The
# docs crop to the region they document.
Cap "dashboard-polling-readout"
Cap "dashboard-slot-card"

# ---- 2. Profiles ----
Write-Host "[$(Next)/$total] Profiles"
Nav "Profiles"; Cap "profiles"

# External control (#366): the External Control card at the page's foot
# (#574), which says what Automation allows and opens its page (#600).
Capture-ExternalControl
# The In front now line (#574), through the recipe the focused pass uses.
Capture-ForegroundReadout

# ---- 3. Devices ----
Write-Host "[$(Next)/$total] Devices"
Nav "Devices"
Start-Sleep -Milliseconds 500
# The canonical devices shots show the whole list: All and an empty search.
# The search box and the Show segments (#574) keep the shot's old name, so
# its links hold.
Reset-DeviceFilters | Out-Null
# The board's pick, the DualSense, with the folds and Details closed. The
# page opens with no device picked, so the pick is made before both shots.
if (-not (Select-DeviceByName36 "DualSense Wireless Controller")) {
    Write-Host "  !! no DualSense Wireless Controller row -- capturing without that pick" -ForegroundColor Yellow
}
Close-DeviceFolds
Set-DeviceListTop
Cap "devices-facet-chips"
Cap "devices"
# The panel for several devices and the Hidden fold (#611), on the staged
# assignments, before any slot's shots change them.
Capture-DevicesPickAndHidden

# ---- 4-12. Xbox slot (slot 0 -- macros/mappings/sticks/triggers/ff here) ----
# A controller's page opens through its sidebar entry, found by the slot's
# type (Open-SlotPage).
Write-Host ""
Write-Host "--- Xbox Slot ---" -ForegroundColor Yellow
if (Open-SlotPage -Type 0 -Label "Xbox slot") {

    # 4. Controller 3D view
    Write-Host "[$(Next)/$total] Controller - 3D view"
    Tab "Preview" | Out-Null
    Wait-ModelStill -CeilingMs 3000
    Cap "pad-controller-3d"

    # 4a. The header's section row (Controller-Slots.md): the six sections,
    # with the parts of Buttons under them. Same view as the 3D shot. The
    # docs point at the row.
    Cap "pad-config-tabs"

    # 4b. Mapping annotations on the 3D model (3D-and-2D-Visualization.md +
    # 3D-Model-System.md). The annotation toggle (glyph E8EC, top-right of the
    # model host) flips the chip/leader-line/trigger-bar overlay on. The Xbox
    # slot carries an auto-mapped multi-device grid, so chips have rows to draw.
    # AutomationId "AnnotationToggle" belongs to the 3D view's toggle button.
    # Where a search misses it, its point is measured from the picture. The
    # check is Capture-AnnotationOverlay's, and it matters here because the 2D
    # shots below share this switch.
    Capture-AnnotationOverlay -Aid "AnnotationToggle" -Label "Annotation toggle (3D)" `
        -Shots @("pad-mapping-annotations", "3d-model-annotation-overlay") `
        -FallbackPoint { param($p, $s) @([int]($p.Right - 113 * $s), [int]($p.Top + 22 * $s)) }

    # 5. Controller 2D view. Set-ViewMode waits for the app to save the view
    # it asked for before anything is saved under a 2D name: an unverified
    # click shipped the 3D view as all three 2D shots, twice.
    Write-Host "[$(Next)/$total] Controller - 2D view"
    if (Set-ViewMode '2D') {
        Start-Sleep -Milliseconds 600
        Cap "pad-controller-2d"
        # 5a. Annotation overlay on the 2D preview (2D-Overlay-System.md).
        Capture-2DAnnotationOverlay
        if (-not (Set-ViewMode '3D')) {
            $script:StateFailures += "the 3D view did not come back after pad-controller-2d"
            Write-Host "  !! 3D view did not come back" -ForegroundColor Red
        }
        Start-Sleep -Milliseconds 500
    } else {
        Refuse-Shots @("pad-controller-2d", "2d-annotation-overlay") "the 2D view did not open"
    }

    # 7. Mappings.
    Write-Host "[$(Next)/$total] Mappings"
    if (Tab "Mappings") { Start-Sleep -Milliseconds 800; Cap "pad-mappings" }
    else { Refuse-Shots @("pad-mappings") "the Mappings part did not open" }

    # 7a. The icon picker, from the shift layer dialog the list's head opens.
    Capture-IconPicker

    # 7b. Four rows' shots, each on a row Write-SlotStructures set up
    # (Capture-RowOptionShots):
    #   Right Stick X, first: its shaped source's own line, opened in the
    #     List view (mapping-source-shaping).
    #   Left Stick X: the generic Sensitivity knob, which rides a row whose
    #     primary descriptor is a plain "Axis N"
    #     (SourceCoercion.IsGenericSensitivityDescriptor), here "Axis 0".
    #   Right Trigger: Primary Mode Rapid Trigger and its Distance.
    #   Left Trigger: Combine Stick Trim and its settings.
    # Each row is picked through the list, which leaves its control picked
    # for the slot, so the recipe ends by letting go of it (Drop-RowPick),
    # and the page is opened again for the sections that follow.
    Write-Host "  Mapping: rows' options (Source Shaping, Sensitivity, Rapid Trigger, Stick Trim)"
    Capture-RowOptionShots
    Open-SlotPage -Type 0 -Label "Xbox slot (after the rows)" | Out-Null

    # 8. Sticks (default view with curves and deadzone shapes visible)
    Write-Host "[$(Next)/$total] Sticks"
    if (Tab "Sticks") { Start-Sleep -Milliseconds 500; Cap "pad-sticks" }
    else { Refuse-Shots @("pad-sticks") "the Sticks part did not open" }

    # 9. Sticks: the deadzone shape picker open. The picker is under the
    # stick's More row, which Tab opened with the section's other cards. It
    # is brought into view and expanded through its own pattern.
    Write-Host "[$(Next)/$total] Sticks - deadzone shape dropdown"
    Capture-PadPickerFrame -Shot "pad-sticks-deadzone-dropdown" -Aid "DeadZoneShapeCombo" -Refusal "the Deadzone Shape picker did not open"

    # 10. Sticks: the sensitivity preset picker open.
    Write-Host "[$(Next)/$total] Sticks - sensitivity preset dropdown"
    Capture-PadPickerFrame -Shot "pad-sticks-sensitivity-dropdown" -Aid "SensitivityBothCombo" -Refusal "the Sensitivity picker did not open"

    # 10a. Boundary calibration (Stick-Deadzones.md): the Range part with the
    # Calibrate Boundary button and the circularity readout, under the
    # stick's More row. The live measured-edge outline and circularity
    # percent only fill in during a real stick sweep (hardware), so this
    # captures the resting Range controls: the button, its reset and the
    # four caps below.
    Write-Host "  Sticks: boundary calibration (Range part)"
    if (Show-PadAnchor "pad-sticks-boundary-calibration") { Start-Sleep -Milliseconds 400; Cap "pad-sticks-boundary-calibration" }
    else { Refuse-Shots @("pad-sticks-boundary-calibration") "the Range part did not come into view" }

    # 11. Triggers
    Write-Host "[$(Next)/$total] Triggers"
    if (Tab "Triggers") { Start-Sleep -Milliseconds 500; Cap "pad-triggers" }
    else { Refuse-Shots @("pad-triggers") "the Triggers part did not open" }

    # 12. Triggers: the sensitivity preset picker open.
    Write-Host "[$(Next)/$total] Triggers - sensitivity preset dropdown"
    $open = if (Show-PadAnchor "pad-triggers-sensitivity-dropdown") { Open-PadPicker -Aid "TriggerPresetCombo" } else { $null }
    if ($open) { Cap "pad-triggers-sensitivity-dropdown"; Close-PadPicker $open }
    else { Refuse-Shots @("pad-triggers-sensitivity-dropdown") "the trigger's Sensitivity picker did not open" }

    # 12a. Live trigger instrument (Trigger-Deadzones.md): the RAW and OUT
    # bars and the quarter-arc travel gauge under each trigger's curve
    # editor. Bars read zero at rest (no live pull), which still shows the
    # two-stage layout and the arc gauge the page documents.
    Write-Host "  Triggers: live instrument (RAW/OUT + arc)"
    if (Show-PadAnchor "pad-trigger-instrument") { Start-Sleep -Milliseconds 400; Cap "pad-trigger-instrument" }
    else { Refuse-Shots @("pad-trigger-instrument") "the trigger's RAW bar did not come into view" }

    # 13. Force Feedback
    Write-Host "[$(Next)/$total] Force Feedback"
    if (Tab "Force Feedback") { Cap "pad-forcefeedback" }
    else { Refuse-Shots @("pad-forcefeedback") "the Force Feedback group did not open" }

    # 13-0. Live motor activity (Force-Feedback.md): one track for each
    # motor, on which the Raw and Output bars are drawn, beside Test Rumble.
    # Both read zero without a game sending rumble, so the frame shows the
    # empty tracks and their percents.
    Write-Host "  Force Feedback: motor activity panel"
    if (Show-PadAnchor "pad-motor-activity") { Start-Sleep -Milliseconds 400; Cap "pad-motor-activity" }
    else { Refuse-Shots @("pad-motor-activity") "the motor activity panel did not come into view" }

    # 13a. Trigger Routing: the Audio Rumble card with the Trigger Routing
    # card under it.
    Write-Host "[$(Next)/$total] Trigger Routing"
    if (Show-PadAnchor "pad-trigger-routing") { Start-Sleep -Milliseconds 400; Cap "pad-trigger-routing" }
    else { Refuse-Shots @("pad-trigger-routing") "the Audio Rumble card did not come into view" }

    # 13b. Impulse Triggers: switch the mapped device to the Xbox Series X pad
    # (HasRumbleTriggers) so its Impulse Triggers group appears on this slot.
    Write-Host "[$(Next)/$total] Impulse Triggers"
    if (Select-MappedDevice "Xbox Series X GIP") {
        if (Tab "Impulse Triggers") { Start-Sleep -Milliseconds 700; Cap "pad-impulse-triggers" }
        else { Refuse-Shots @("pad-impulse-triggers") "the Impulse Triggers group did not open" }
    } else { Refuse-Shots @("pad-impulse-triggers") "the Xbox pad is not in the Driven by line" }

    # 13c. Wheel: switch to the synthetic G29 so its Wheel group (rotation range,
    # auto-center, RPM LEDs) appears. Retry the device-combo walk: run 1 missed the
    # G29 in the dropdown on the first pass (flaky UIA combo enumeration right after
    # the Impulse-Triggers device switch).
    Write-Host "[$(Next)/$total] Wheel"
    $wheelSel = $false
    for ($ws = 0; $ws -lt 3 -and -not $wheelSel; $ws++) {
        $wheelSel = Select-MappedDevice "Logitech G29"
        if (-not $wheelSel) { Start-Sleep -Milliseconds 900 }
    }
    if ($wheelSel) {
        if (Tab "Wheel") {
            Start-Sleep -Milliseconds 700; Cap "pad-wheel"
            # 13c-1. The Centering card in Vehicle mode with its More rows
            # open (#588), on the same group.
            Capture-WheelCentering -OnPage
        }
        else { Refuse-Shots (@("pad-wheel") + $script:WheelCenteringShots) "the Wheel group did not open" }
    } else { Refuse-Shots (@("pad-wheel") + $script:WheelCenteringShots) "the G29 is not in the Driven by line" }
    # 13d. Guide Button LED (#209): the Xbox pad is XInput-pathed, so the
    # Lighting group surfaces the Guide LED brightness card (the lightbar
    # card hides for a guide-LED-only device).
    Write-Host "[$(Next)/$total] Guide Button LED"
    if (Select-MappedDevice "Xbox Series X GIP") {
        # One canonical name: the wiki references pad-lighting-guide-led.
        # Fixed Brightness shows the brightness slider under the Mode row.
        if ((Tab "Lighting") -and (Show-PadAnchor "pad-lighting-guide-led")) {
            Start-Sleep -Milliseconds 700
            Cap-WithChoice -Shot "pad-lighting-guide-led" -Within "GuideLedCard" -Choice "Fixed Brightness"
        }
        else { Refuse-Shots @("pad-lighting-guide-led") "the Xbox pad's Guide Button LED card did not come into view" }
    } else { Refuse-Shots @("pad-lighting-guide-led") "the Xbox pad is not in the Driven by line" }

    # 13e. Bass Shakers. This tab had NO capture step at all, while
    # features/bass-shakers.md and features/force-feedback.md both carried a
    # <!-- SCREENSHOT: pad-bass-shakers --> placeholder that has therefore
    # never been filled. It is a SLOT-tier tab (Xbox and PlayStation slots
    # surface it, PadViewModel gates it), so it needs no device switch.
    Write-Host "[$(Next)/$total] Bass Shakers"
    if (Tab "Bass Shakers") { Start-Sleep -Milliseconds 800; Cap "pad-bass-shakers" }
    else { Refuse-Shots @("pad-bass-shakers") "the Bass Shakers group did not open" }

    # Return the selection to the DualSense so later navigation is predictable.
    Select-MappedDevice "DualSense" | Out-Null

    # 13f. The Gyro card's Engage line on the DualSense, with the Layer row
    # this slot's Aim layer puts on it and the Gyro On rows.
    Capture-GyroEngage -OnPage

    # 6. Macros. The settings file answers whether the macros loaded: a
    # frame of an empty list is worse than a missing one. Every macro shot
    # on 2026-08-09 shipped as the same empty pane, because nothing asked
    # whether a macro existed.
    Write-Host "[$(Next)/$total] Macros"
    $macroNames = @("Quick Combo", "Volume Control", "Sleep Controller", "Center Cursor", "Rapid Fire", "Aim Layer", "Key Glow", "Open Abilities")
    $macroSeen = 0
    try {
        $mkChk = Read-SettingsXml $PadForgeXml
        $mkRoot = $mkChk.PadForgeSettings.SelectSingleNode("Macros")
        if ($mkRoot) { $macroSeen = @($mkRoot.SelectNodes("Macro")).Count }
    } catch { $macroSeen = 0 }
    Write-Host "  macros in settings: $macroSeen"
    $script:MacrosPresent = ($macroSeen -gt 0)

    # Empty list: repair it rather than shrug. Write the macros with the app
    # closed (the state proven to load them), restart, open the slot's page
    # again and look again. Only if it is STILL empty are the macro shots
    # skipped.
    if (-not $script:MacrosPresent) {
        Write-Host "  !! macro list empty -- repairing" -ForegroundColor Yellow
        if (Ensure-MacrosLoaded -XmlPath $PadForgeXml -ExePath $PadForgeExe) {
            Open-SlotPage -Type 0 -Label "Xbox slot (macro repair)" | Out-Null
            $macroSeen = 0
            try {
                $mkChk2 = Read-SettingsXml $PadForgeXml
                $mkRoot2 = $mkChk2.PadForgeSettings.SelectSingleNode("Macros")
                if ($mkRoot2) { $macroSeen = @($mkRoot2.SelectNodes("Macro")).Count }
            } catch { $macroSeen = 0 }
            $script:MacrosPresent = ($macroSeen -gt 0)
            if ($script:MacrosPresent) { Write-Host "  macro list repaired ($macroSeen in settings)" -ForegroundColor Green }
        }
    }

    if (-not $script:MacrosPresent) {
        Write-Host "  !! NO MACROS IN THE LIST after repair. Every macro shot is refused" -ForegroundColor Red
        Write-Host "  !! rather than shipping blank panes. Check element ORDER in the" -ForegroundColor Red
        Write-Host "  !! injected <Macro> XML: XmlSerializer drops the whole array on" -ForegroundColor Red
        Write-Host "  !! an out-of-order element." -ForegroundColor Red
        Refuse-Shots (@("pad-macros", "macro-add-from-list") + @($script:MacroShots | ForEach-Object { $_.Shot })) "the settings file holds no macros"
    } else {
        Write-Host "  macros in settings: $macroSeen of $($macroNames.Count)" -ForegroundColor Green
        # 6a. The Macros part with Quick Combo picked, the Add from List
        # picker open (Macros.md), and one editor for each action the docs
        # show: Disconnect (#162), Move Mouse, Repeat Key, Turbo, Switch
        # Layer (#377) and Set Chroma Color (#468).
        Capture-MacroShots
    }

} else {
    # Every frame of the block above, its recipes' frames included.
    Refuse-Shots (@("pad-controller-3d", "pad-config-tabs", "pad-mapping-annotations", "3d-model-annotation-overlay",
            "pad-controller-2d", "2d-annotation-overlay", "pad-mappings", "icon-picker", "mapping-source-shaping") +
        @($script:RowOptionShots | ForEach-Object { $_.Shot }) +
        @("pad-sticks", "pad-sticks-deadzone-dropdown", "pad-sticks-sensitivity-dropdown", "pad-sticks-boundary-calibration",
            "pad-triggers", "pad-triggers-sensitivity-dropdown", "pad-trigger-instrument", "pad-forcefeedback",
            "pad-motor-activity", "pad-trigger-routing", "pad-impulse-triggers", "pad-wheel") +
        $script:WheelCenteringShots +
        @("pad-lighting-guide-led", "pad-bass-shakers", "pad-gyro-engage", "pad-macros", "macro-add-from-list") +
        @($script:MacroShots | ForEach-Object { $_.Shot })) "the Xbox slot's page did not open"
}

# ---- 13g. The Release Test window after a run, drawn by the build ----
Capture-WheelReleaseTest

# ---- 13a-b. PlayStation slot: Adaptive Triggers and Lighting ----
# These groups are on a PlayStation slot's page alone. The page opens
# through the slot's sidebar entry, found by its type (Open-SlotPage).
Write-Host ""
Write-Host "--- PlayStation Slot ---" -ForegroundColor Yellow
# Give the conditional Adaptive Triggers and Lighting groups time to
# come onto the page via the PadPage code-behind's
# hasAdaptiveTriggers / hasLightbar gating, then land on the preview
# so the PadPage is fully realized for the shots that follow. The
# capability flags depend on HM profile load, which can take several
# seconds for a fresh slot.
$padPage = Open-SlotPage -Type 1 -Label "PlayStation slot"
if ($padPage) {
    # Wait for the Adaptive Triggers group. It comes onto the page
    # only after the slot's PlayStationSlotConfig is bound and
    # capability gating has propagated. Up to ~10s on a cold HM
    # bring-up.
    $atVisible = Wait-PadTab -Name "Adaptive Triggers" -Tries 10 -DelayMs 1000
    Tab "Preview" | Out-Null
    Start-Sleep -Milliseconds 600
    $sectionsSeen = @(Get-PadSectionNames)
    Write-Host "  PadPage sections visible to UIA: $((Get-Count $sectionsSeen)) (AT visible: $atVisible)"
    for ($ti = 0; $ti -lt (Get-Count $sectionsSeen); $ti++) {
        Write-Host "    [$ti] Name='$($sectionsSeen[$ti])'"
    }

    # The PlayStation slot's picture on the DualSense
    # (Capture-PlayStationConfigBar, which both passes call).
    Write-Host "[$(Next)/$total] PlayStation config bar / Controller view"
    $psOnDualSense = Capture-PlayStationConfigBar -PadPage $padPage

    # 2D touchpad finger dots (2D-Overlay-System.md): the DualSense 2D
    # preview shows the touchpad. The orange/blue finger dots only render
    # under live touch (hardware), so this captures the resting 2D preview
    # with the touchpad in frame. Toggle to 2D via the view-mode button
    # (top-left of the model host, same offset the Xbox 2D shot uses),
    # capture, toggle back to 3D so the AT/Lighting shots stay on 3D.
    # The 2D art follows the preset (ControllerModel2DView picks it from
    # the profile id), so the frame is held to the same DualSense check
    # as the config bar.
    Write-Host "  PlayStation: 2D touchpad preview"
    if (-not $psOnDualSense) {
        Refuse-Shots @("2d-touchpad-finger-dots") "the preset line was not set to the DualSense"
    } elseif (Set-ViewMode '2D') {
        Start-Sleep -Milliseconds 700
        Cap "2d-touchpad-finger-dots"
        if (-not (Set-ViewMode '3D')) {
            $script:StateFailures += "the 3D view did not come back after 2d-touchpad-finger-dots"
            Write-Host "  !! 3D view did not come back" -ForegroundColor Red
        }
        Start-Sleep -Milliseconds 500
    } else {
        Refuse-Shots @("2d-touchpad-finger-dots") "the 2D view did not open"
    }

    # The Left Trigger on the Weapon effect, so its graph and its rows show
    # (features/adaptive-triggers.md), and back to Off after.
    Write-Host "[$(Next)/$total] Adaptive Triggers"
    if (Tab "Adaptive Triggers") {
        Start-Sleep -Milliseconds 700
        Cap-WithChoice -Shot "pad-adaptive-triggers" -Aid "AT_LeftTriggerMode" -Choice "Weapon"
    } else {
        Refuse-Shots @("pad-adaptive-triggers") "the Adaptive Triggers group is not on the page"
    }

    # The lightbar on an audio-band mode, so the three band colors show
    # (features/lighting.md), and back to Player Number after.
    Write-Host "[$(Next)/$total] Lighting"
    if (Tab "Lighting") {
        Start-Sleep -Milliseconds 700
        Cap-WithChoice -Shot "pad-lighting" -Aid "LightingModeBox" -Choice "Audio Bands: Three Colors, Hard Transitions"
        # Back on Player Number, with Input Reactive off, the card has the
        # Keep the Game's Color row (#629), and no other mode has it.
        if (Show-PadAnchor "pad-lighting-game-color") { Start-Sleep -Milliseconds 400; Cap "pad-lighting-game-color" }
        else { Refuse-Shots @("pad-lighting-game-color") "the Keep the Game's Color row did not come into view" }
    } else {
        Refuse-Shots @("pad-lighting", "pad-lighting-game-color") "the Lighting group is not on the page"
    }

    # The DualSense on this slot also surfaces Gyro (#120 engage gate),
    # Audio (#147 haptic tones expanded the tab), and Touchpad. Capture
    # each by name. Tab finds each group afresh, since a selection
    # can change which groups the page holds. These follow
    # SelectedMappedDevice, so they are present whenever the
    # DualSense is the slot's selected device.
    foreach ($gt in @(
        @{ Name = "Gyro";     File = "pad-gyro" },
        @{ Name = "Audio";    File = "pad-audio" },
        @{ Name = "Touchpad"; File = "pad-touchpad" }
    )) {
        Write-Host "[$(Next)/$total] $($gt.Name)"
        if (Tab $gt.Name) {
            Start-Sleep -Milliseconds 700
            Cap $gt.File

            # 4.3.0 additions sit lower in two of these groups. Gyro
            # Tilt (#292) is a fold card under the gyro rows, and the
            # touchpad Momentum knobs (#291) are under the mouse output's
            # More row. Each is framed from the anchor table, on the same
            # visit.
            if ($gt.Name -eq "Gyro") {
                Write-Host "  Gyro: tilt envelope card (#292)"
                if (Show-PadAnchor "pad-gyro-tilt") { Start-Sleep -Milliseconds 400; Cap "pad-gyro-tilt" }
                else { Refuse-Shots @("pad-gyro-tilt") "the Gyro Tilt card did not come into view" }
            }
            elseif ($gt.Name -eq "Touchpad") {
                Write-Host "  Touchpad: momentum knobs (#291)"
                if (Show-PadAnchor "pad-touchpad-momentum") { Start-Sleep -Milliseconds 400; Cap "pad-touchpad-momentum" }
                else { Refuse-Shots @("pad-touchpad-momentum") "the touchpad's More row did not come into view" }
            }
            elseif ($gt.Name -eq "Audio") {
                # 4.3.2: the DSP chain (#347) sits under Output Path,
                # crossfeed picker then the graphic EQ curve and rows
                # then the limiter. Seed-AudioDsp wrote the EQ on so
                # the curve and rows render rather than an empty box.
                Write-Host "  Audio: DSP chain, crossfeed + graphic EQ + limiter (#347)"
                if (Show-PadAnchor "pad-audio-dsp") { Start-Sleep -Milliseconds 500; Cap "pad-audio-dsp" }
                else { Refuse-Shots @("pad-audio-dsp") "the DSP chain's first card did not come into view" }
            }
        } else {
            Refuse-Shots @($gt.File) "the $($gt.Name) group is not on the page"
        }
    }

    # The Motion Roll row's options (#475), LAST on this slot: it picks
    # a mapping row and ends by letting go of it (Drop-RowPick).
    Capture-MotionRow
} else {
    Refuse-Shots @("pad-playstation-configbar", "2d-touchpad-finger-dots", "pad-adaptive-triggers", "pad-lighting", "pad-lighting-game-color",
        "pad-gyro", "pad-gyro-tilt", "pad-audio", "pad-audio-dsp", "pad-touchpad", "pad-touchpad-momentum",
        "mapping-motion-rows") "the PlayStation slot's page did not open"
    $n += 6   # PS block advances Next() six times (Gyro/Audio/Touchpad loop is three)
}

# ---- 13c. Nintendo slot (virtual Switch Pro, #246, 4.1.0) ----
# One shot: the Switch Pro's picture with its preset line.
Write-Host ""
Write-Host "--- Nintendo Slot ---" -ForegroundColor Yellow
Write-Host "[$(Next)/$total] Nintendo config bar"
Capture-NintendoConfigBar

# ---- 14. Extended slot ----
# The slots' recipes are functions both passes call (Capture-ExtendedSlot,
# Capture-KbmSlot, Capture-MidiSlot, Capture-VrSlot).
Write-Host ""
Write-Host "--- Extended Slot ---" -ForegroundColor Yellow
Write-Host "[$(Next)/$total] Extended config bar"
Write-Host "[$(Next)/$total] Extended schematic view"
Capture-ExtendedSlot

# ---- 16. KBM slot ----
Write-Host ""
Write-Host "--- KBM Slot ---" -ForegroundColor Yellow
Write-Host "[$(Next)/$total] Keyboard+Mouse preview"
Write-Host "[$(Next)/$total] KBM SOCD"
Write-Host "[$(Next)/$total] KBM stick momentum (trackball)"
Write-Host "[$(Next)/$total] Mouse gestures"
Capture-KbmSlot

# ---- 17. MIDI slot ----
Write-Host ""
Write-Host "--- MIDI Slot ---" -ForegroundColor Yellow
Write-Host "[$(Next)/$total] MIDI config bar"
Capture-MidiSlot

# ---- 17b. VR slot (#49, 4.2.0) ----
Write-Host ""
Write-Host "--- VR Slot ---" -ForegroundColor Yellow
Write-Host "[$(Next)/$total] VR preview + config bar + mappings"
Capture-VrSlot

# ---- 18-20. Settings (three scroll positions) ----
Write-Host ""
Write-Host "--- Settings ---" -ForegroundColor Yellow

# 18. Settings top: the General group.
Write-Host "[$(Next)/$total] Settings - top"
if (Open-SettingsGroup "General") { Cap "settings" } else { Refuse-Shots @("settings") "the General group did not open" }

# 18a. The Updates card, which needs a finished update check in its frame.
Capture-UpdatesCard
# 18a-and. The search, on "notify".
Capture-SettingsSearch
# 18a-and-a. The theme builder (#591), opened from the Appearance card.
Capture-ThemeBuilder
# 18a-bis. The Input Engine card, in the Input group.
Capture-InputEngineCard
# 18a-ter. The 5.2.0 Novint Falcon and Keyboard Screens cards.
Capture-FalconSettingsCard
Capture-KeyboardScreensCard

# 18b-20b. Every scrolled Settings card, by ANCHOR rather than by a click
# count. A fixed scroll is a guess about page LENGTH, and a card added above
# another pushes every count below it out by a card. The focused pass has
# been anchor-driven since 2026-08.
#
# The page's five groups (PadForge 6, #574), each opened by its button
# before its cards are looked for: General (Language, Appearance, Window,
# Updates), Input (Input Engine, Assignment Prompts, Battery Alerts),
# Hardware (Hardware Support), Drivers (one card of drivers, HidHide Options
# at its foot) and Data & Privacy (Community Configs, Settings File,
# Diagnostics). An anchor in view proves the card STARTS on screen, not that
# it FITS, so each entry carries the extra scroll its card needs below its
# heading.
#
# The SteamVR row shows its install location only while SteamVR is ABSENT
# and Uninstall only for a PadForge-owned install, so what it captures
# depends on the machine's state. Both are honest. settings-drivers,
# settings-bthps3, settings-driver-cards, driver-status-flames and
# settings-steamvr are docs pages pointing at the one Drivers card, framed
# by its HIDMaestro row since the group's button is named Drivers too.
Write-Host "[$(Next)/$total] Settings - cards"
$settingsCards = @(
    @{ Shot = "settings-assignment-prompts"; Group = "Input";    Anchor = "Assignment Prompts";       After = -4 },
    @{ Shot = "settings-handheld-buttons";   Group = "Hardware"; Anchor = "Hardware Support";         After = 0 },
    @{ Shot = "settings-battery-alerts";     Group = "Input";    Anchor = "Battery Alerts";           After = -6 },
    @{ Shot = "settings-hidhide";            Group = "Drivers";  Anchor = "Whitelisted Applications"; After = -6; Options = $true },
    @{ Shot = "settings-drivers";            Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
    @{ Shot = "settings-bthps3";             Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
    @{ Shot = "settings-driver-cards";       Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
    @{ Shot = "driver-status-flames";        Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
    @{ Shot = "settings-steamvr";            Group = "Drivers";  Anchor = "HIDMaestro";               After = 0 },
    @{ Shot = "settings-diagnostics";        Group = "Data";     Anchor = "Diagnostics";              After = -14 }
)
foreach ($sc in $settingsCards) {
    # Opening the group scrolls back to the top, so each search starts level.
    if (-not (Open-SettingsGroup $sc.Group)) { Refuse-Shots @($sc.Shot) "the $($sc.Group) group did not open"; continue }
    $optionsOpened = $sc.ContainsKey("Options") -and (Set-HidHideOptions $true)
    if ($sc.ContainsKey("Options") -and -not $optionsOpened) { Refuse-Shots @($sc.Shot) "HidHide Options did not open"; continue }
    if (Scroll-ToAnchor -Anchor $sc.Anchor) {
        if ($sc.After -ne 0) { ScrollContent -Clicks $sc.After }
        Start-Sleep -Milliseconds 500
        Cap $sc.Shot
    } else {
        Refuse-Shots @($sc.Shot) "anchor '$($sc.Anchor)' never came into view"
    }
    if ($optionsOpened) { Set-HidHideOptions $false | Out-Null }
}
# Record a Problem on the Diagnostics card (#600).
Capture-RecordProblemCard

# Scroll back up
ScrollContent -Clicks 90

# ---- 21. About ----
Write-Host "[$(Next)/$total] About"
Nav "About"; Cap "about"

# Search, after the controller pages the run has opened.
try {
    Capture-Search
} catch {
    $script:StateFailures += "Search failed: $($_.Exception.Message)"
    Write-Host "  !! Search failed: $($_.Exception.Message)" -ForegroundColor Red
}

# ---- 22. Add a Controller and the first page -- captured with the scenes ----
Write-Host "[$(Next)/$total] Add a Controller and the first page -- captured with the scenes"
}

# ==============================================================================
# STEP 3b: New 3.6.0 sections (Pointer group, NFC, Consumer Control, Power/battery)
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 3b: 3.6.0 new sections ===" -ForegroundColor Cyan

Start-Sleep -Milliseconds 1100


# Robust device selection on the Devices page: the card list is vertically
# virtualized, so a target lower than the ~12 realized rows must be scrolled
# into view first. Scroll the card list (left half of the window) to the top,
# then step down, searching the realized rows after each step. ScrollAt sign
# follows ScrollContent: positive = up, negative = down.

if ($SkipToTail) {
    # Tail mode: the middle pass is skipped. The xml already carries the
    # full run's assignments, except the Wii Remote one that failed in the
    # aborted run. Make it on the fresh UIA tree (idempotent: the toggle
    # short-circuits when already on).
    Nav "Devices"; Start-Sleep -Milliseconds 1200
    Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "Wii Remote" -SlotNumberLabel "4") "assigning Wii Remote to slot 4" | Out-Null
}

# --- Pointer group (Wii Remote on the Extended slot) ---
# The Wii Remote rides the Extended slot, whose page opens through its
# sidebar entry. The Pointer group gates on HasIrCamera, which only the Wii
# Remote has among the slot's devices, so it is selected first, and the
# gate propagates a few seconds after the slot binds.
Write-Host "[3b] Pointer tab"
$ptrDone = $false
if (Open-SlotPage -Type 2 -Label "Extended slot (Pointer)") {
    Select-MappedDevice "Wii Remote" | Out-Null
    Tab "Preview" | Out-Null
    $ptrVisible = Wait-PadTab -Name "Pointer" -Tries 6 -DelayMs 800
    Write-Host ("    sections: " + ((Get-PadSectionNames) -join ', '))
    if ($ptrVisible -and (Tab "Pointer")) {
        Start-Sleep -Milliseconds 800; Cap "pad-pointer"; $ptrDone = $true
        # Pointer Mode set to FPS Mouse (Wii-Controllers.md), so the card
        # shows the picker and the FPS Speed slider, which FPS Mouse alone
        # has. The picker is found by its name and driven through its own
        # patterns.
        if (Select-PadComboItem -ComboName "Pointer Mode" -ItemName "FPS Mouse") {
            Start-Sleep -Milliseconds 700
            Cap "wii-pointer-mode"
        } else { Refuse-Shots @("wii-pointer-mode") "the Pointer Mode picker did not take FPS Mouse" }

        # Grip card (#392). Taken here because this is the one point in the
        # run where the Wii Remote is both assigned and SELECTED: the Held As
        # dropdown is what turns a Remote held sideways or in a Wii Wheel
        # into a flat pad, so the card belongs on the device it was written
        # for, not on a DualSense that only ever points forward. The group
        # gates on HasGyro OR HasAccel (PadPage.xaml.cs), the widening #392
        # made for accelerometer-only remotes. Grip is a fold card of the
        # Gyro group, GyroGripCard, brought to the top of its column.
        Write-Host "  Wii Remote: Grip card (#392)"
        if ((Tab "Gyro") -and (Show-PadAnchor "pad-gyro-grip")) {
            Start-Sleep -Milliseconds 1200
            Cap "pad-gyro-grip"
        } else {
            Refuse-Shots @("pad-gyro-grip") "the Grip card did not come into view on the Wii Remote"
        }
    }
}
if (-not $ptrDone) {
    Write-Host "  !! Pointer tab not reachable" -ForegroundColor Yellow
    Refuse-Shots @("pad-pointer", "wii-pointer-mode", "pad-gyro-grip") "the Extended slot showed no Pointer group for the Wii Remote"
}

# ---- Valve personas on the Extended slot (#337 / #338) ----
# Two Extended presets that carry a whole Valve pad: its USB identity, its
# control names in the grid, and its own body in Buttons' picture. Both shots
# are Buttons' picture with the persona picked, so the 3D model is the subject.
#
# Runs AFTER the Extended block's own captures (pad-extended-configbar,
# pad-extended-schematic, pad-extended-clone-device) and after the Pointer
# probe, because switching the preset rewrites what those shots frame. The
# preset is left on the last Valve persona; the owner's real settings ride
# the backup and are restored in STEP 4, and no later shot reads this slot.
#
# THE PRESET IS WRITTEN, NOT PICKED. The Extended picker is a plain WPF
# ComboBox over roughly 195 profiles and WPF virtualizes it, so only the
# realized rows exist in the automation tree: a name search finds whatever
# happens to be scrolled into being and reports "not in the picker" about
# entries that are plainly in the list. The slot's preset is one string in
# AppSettings/SlotProfileIds, indexed by PAD index, so write it.
#
# Extended is pad index 4 in creation order, which the preset is written
# by. Its page opens through the slot's sidebar entry.
Write-Host "[3b] Valve personas on the Extended slot"
$valvePresets = @(
    @{ Shot = "pad-extended-steam-controller"; Id = "steam-controller-2" },
    # steam-deck-composite, not the plain steam-deck: only the composite
    # has an entry in ValveReportPackers.ByProfileId, so the plain id falls
    # back to a generic gamepad frame. Both draw the same Deck body.
    @{ Shot = "pad-extended-steam-deck";       Id = "steam-deck-composite" }
)
foreach ($vp in $valvePresets) {
    if (-not (Want $vp.Shot)) { continue }
    if (-not (Set-SlotPreset -PadIndex 4 -ProfileId $vp.Id -XmlPath $PadForgeXml -ExePath $PadForgeExe -ClearCustomize)) {
        Refuse-Shots @($vp.Shot) "the $($vp.Id) preset could not be written to the Extended slot"
        continue
    }
    Start-Sleep -Milliseconds 2000
    $script:uiaWin = [System.Windows.Automation.AutomationElement]::FromHandle([IntPtr]$script:hwnd)
    if (-not (Open-SlotPage -Type 2 -Label "Extended slot ($($vp.Id))")) {
        Refuse-Shots @($vp.Shot) "the Extended slot's page did not open"
        continue
    }
    # The picture, so the persona's body is what the shot shows. The Helix
    # host rebuilds the mesh on the profile change, which the wait below
    # sees out.
    if (-not (Tab "Preview")) {
        Refuse-Shots @($vp.Shot) "the picture did not open"
        continue
    }
    Wait-ModelStill -CeilingMs 3000
    Dismiss-AssignBanner | Out-Null
    Wait-EngineForging | Out-Null
    $seenP = Get-PresetText
    if (-not $seenP -or $seenP -notmatch '(?i)steam') {
        Refuse-Shots @($vp.Shot) "the preset reads '$seenP', not a Valve persona"
        continue
    }
    Write-Host "  preset on screen: $seenP" -ForegroundColor Green
    Cap $vp.Shot
}

# ---- The DualShock 3's own model on the PlayStation slot (5.0.0) ----
Capture-Ds3Preset

# ---- The menu editor: a macro cell and icon packages (#390) ----
# All three shots come off ONE menu selection on the Xbox slot, which is where
# the injected macros live, so the macro cell can name a macro that exists.
#
# ASK THE SETTINGS FILE WHETHER THE MENU IS THERE. A frame of the Menus
# part's empty pane is worse than a missing one, and the file answers the
# question whatever the page shows.
$menuShots = @("pad-menus", "menu-macro-cell", "menu-open-menu-cell", "menu-icon-packs", "pad-menus-keyboard", "pad-menus-hotbar")
Write-Host "[3b] Menus: $($menuShots -join ', ') (#390)"
$menuSeen = 0
try {
    $mnChk = Read-SettingsXml $PadForgeXml
    $menuSeen = @($mnChk.PadForgeSettings.SelectNodes("SlotMappingSets/MappingSet/Menu")).Count
} catch { $menuSeen = 0 }
Write-Host "  menus in settings: $menuSeen"
if ($menuSeen -lt 1) {
    Refuse-Shots $menuShots "no menu in the settings file"
    Write-Host "  !! The frames are refused rather than shipping the Menus tab's empty-state pane. Write-SlotStructures" -ForegroundColor Red
    Write-Host "  !! authors it on slot 0; check that <SlotMappingSets> existed when it ran." -ForegroundColor Red
} else {
    # A menu's editor shows once the menu is picked in the list, which
    # Capture-MenuShots does by the menu's name.
    if (Open-SlotPage -Type 0 -Label "Xbox slot (Menus)") { Capture-MenuShots }
    else { Refuse-Shots $menuShots "the Xbox slot's page did not open" }
}

# --- The SDL Mapping card, while the Xbox slot is as the staging made it ---
Capture-SdlMappingCard

# --- Mapping source picker: Wii-family gated sources (#146/#151/#154) ---
# Each Wii device is swapped onto the XBOX slot (SlotNumber 1) ALONE so its
# mapping grid is single-source. The Xbox slot's normal captures are already done
# by now, so clearing it is safe; the config is restored from backup at the end.
# The grid Source combos expose no UIA peers, so Capture-SourcePicker opens the
# first row's combo by coordinate and type-aheads to the gated source.
Write-Host "[3b] Mapping source picker (Wii-family + abstract Gamepad sources)"
Nav "Devices"; Start-Sleep -Milliseconds 800
# Slim slot 1 down to the DualSense alone. The DualSense INTENTIONALLY stays
# assigned: it anchors every mapping row's PRIMARY source, so each swap-on
# picker device contributes exactly one sub-source per row and the expanded-row
# sub-source combo lands at the fixed 0.385 H Capture-SourcePicker clicks
# (the geometry of the accepted v4.0.0 wii-balance-sources frame).
Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "Xbox Series X GIP" -SlotNumberLabel "1" -Unassign) "unassigning Xbox Series X GIP from slot 1" | Out-Null
Assert-Staged (Assign-DeviceToSlot -DeviceNamePart "Logitech G29"      -SlotNumberLabel "1" -Unassign) "unassigning Logitech G29 from slot 1" | Out-Null
Capture-SourcePickerSet $script:SourcePickerTargets

# --- DualShock 3 (v4): motion tab + the Devices page's Details card ---
Write-Host "[3c] DualShock 3"
Capture-Ds3Shots

# --- Haptic-tone audio controls (Controller-Audio.md) ---
Capture-AudioHapticControls

# --- What the grips of a 2026 Steam Controller play (7.1.0) ---
Capture-SteamGripShots

# --- Devices page: the new 3.6.0 device types ---
Nav "Devices"; Start-Sleep -Milliseconds 900

# Capture the non-modal device panes (Consumer, Power) FIRST, then NFC last.
# The NFC "Register / Manage NFC Tags" dialog is modal; running it before the
# others left its dialog covering the screen and stole their captures.
Write-Host "[3b] Consumer Control device"
if (Select-DeviceByName36 "Consumer Control") { Cap "devices-consumer" }
else { Refuse-Shots @("devices-consumer") "no Consumer Control row" }
Close-DeviceFolds

# The UIA tree has degraded by this point in the run TWICE now
# (2026-07-30 cost the KBM shots, 2026-08-19 cost every device-row
# select from here to the end: devices-power, devices-move, the voice
# pair, midi-input, and the whole NFC block all read "not found after
# scroll" against rows plainly in the list). The KBM block already
# takes the fresh-process cure at its own head; this tail cluster is
# its sibling and gets the same one.
Reset-PadForgeUia -ExePath $PadForgeExe | Out-Null
Nav "Devices"; Start-Sleep -Milliseconds 800

Write-Host "[3b] Power / idle disconnect + battery, and Quick Charge (#372)"
Nav "Devices"; Start-Sleep -Milliseconds 600
# "DualSense Wireless Controller", not "DualSense". The web-controller lane
# creates rows named "DualSense Web Controller 1", they sort ahead of the pad,
# and a fragment match therefore selected a VIRTUAL device: the committed
# devices-power.png shows that row's dossier with no Power section in it at
# all, because a web:// device is not a disconnect target and has no battery.
# The full product name is unambiguous.
if (Select-DeviceByName36 "DualSense Wireless Controller") {
    Cap-Device "devices-power"
    # The Power rows are in the Settings card, near the top of the panel
    # (#574), its OWN scroll viewer on the right of the page, so the scroll
    # can end at its first step. ScrollContent's center hover lands in the
    # device list, so the pane scroller is what reaches it.
    if (Scroll-PaneToAnchor -Anchor "Disconnect Bluetooth When Plugged In over USB") {
        Cap "devices-quick-charge"
    } else {
        Refuse-Shots @("devices-quick-charge") "Quick Charge row never came into view"
        Write-Host "  !! it renders behind SelectedDevice.ShowQuickCharge, which needs a" -ForegroundColor Red
        Write-Host "  !! Bluetooth-pathed record or one whose serial parses as a BT address" -ForegroundColor Red
    }
    ScrollPane -Clicks 40
} else {
    Refuse-Shots @("devices-power", "devices-quick-charge") "no DualSense Wireless Controller row"
}
Close-DeviceFolds

# Head Tracker row (#355). The row exists only while HeadTrackingEnabled is
# on, which STEP 0 writes into the capture settings file.
Write-Host "[3b] Head Tracker device row"
Nav "Devices"; Start-Sleep -Milliseconds 600
if (Select-DeviceByName36 "Head Tracker") {
    Cap "devices-head-tracking"
} else {
    Refuse-Shots @("devices-head-tracking") "no Head Tracker row"
    Write-Host "  !! the row appears only with AppSettings/HeadTrackingEnabled true" -ForegroundColor Red
}
Close-DeviceFolds

# Analog keyboard row (#468): the synthetic Razer Huntsman V3 Pro from STEP 0.
# With no key moving, the Key Depth preview shows its press-a-key hint.
Write-Host "[5.0.0] Devices: analog keyboard"
Nav "Devices"; Start-Sleep -Milliseconds 600
if (Select-DeviceByName36 "Razer Huntsman V3 Pro") {
    Cap "devices-analog-keyboard"
} else {
    Refuse-Shots @("devices-analog-keyboard") "no Razer Huntsman V3 Pro row"
}
Close-DeviceFolds

# The gun's rows on the Wii Remote's panel (#485).
Capture-LightGunSection

# Voice macros (#317, 4.3.0). ShowManageVoicePhrases is true for a
# Microphone-type row, and for a DualSense over Bluetooth whose embedded
# mic carries the phrases. Microphone rows come from live Windows audio
# endpoints rather than the cached <Device> list, so there is no dummy to
# inject: this finds one by its TYPE line, which is exactly the match
# Select-DeviceByName36 already does for the consumer rows.
# PlayStation Move (#277). The row is injected synthetically above, and
# 4.3.1 renamed it: the short "PS Move" form no longer matches anything,
# because "PlayStation Move" does not contain it as a substring.
Write-Host "[3b] PlayStation Move"
Nav "Devices"; Start-Sleep -Milliseconds 600
if (Select-DeviceByName36 "PlayStation Move Motion") {
    Cap-Device "devices-move"
} else {
    Refuse-Shots @("devices-move") "no PlayStation Move row"
}
Close-DeviceFolds

Write-Host "[3b] Voice macros (microphone row)"
Nav "Devices"; Start-Sleep -Milliseconds 600
if (Select-DeviceByName36 "Microphone") {
    Cap "devices-voice"
    Capture-VoiceDialog
} else {
    Refuse-Shots @("devices-voice", "voice-phrases") "no Microphone device row"
}
Close-DeviceFolds

Write-Host "[3b] MIDI input device"
Nav "Devices"; Start-Sleep -Milliseconds 600
if (Select-DeviceByName36 "MIDI Keyboard") {
    # Framed from the Test Inputs card ($script:DevicePanelAnchors), as the
    # focused pass takes them.
    Cap-Device "midi-input"
    # Same Devices-page MIDI live preview under the 2D-Overlay-System.md name
    # (MIDI Input Mode), which references a distinct image file.
    Cap-Device "midi-input-mode-devices-page"
} else {
    Refuse-Shots @("midi-input", "midi-input-mode-devices-page") "no MIDI Keyboard row"
}
Close-DeviceFolds

# The extras' pages (PadForge 6, #574). The Dashboard's services became the
# Extras page: a catalog, and a page for each extra with its less-used rows
# under a More row. Home keeps the engine card and the virtual
# controllers (PageOrderContractTests holds both orders). A recipe reaches
# an extra by its key through Open-Extra, never by scrolling a long page,
# so a card added or moved cannot land a frame a section early or late, as
# the fixed scroll counts did while these were Dashboard sections.
#
# Remote Link, Head Tracking and the Motion Server's port box
# (DSU-Motion-Server.md), each on its own page with both ends of the frame
# named (Capture-ExtrasPages).
Write-Host "[3b] Extras pages"
Capture-ExtrasCatalog
Capture-ExtrasPages
# The web controller's plain HTTP address (5.0.0), framed from its heading.
Capture-WebPlainSection
# The 5.2.0 Game Mods and Game Telemetry cards and the Custom Formats window.
Capture-GameModsCard
Capture-GameTelemetryCard
Capture-TelemetryFormatEditor
# The 5.3.0 cards, rows and windows: Twitch Chat, Screen Overlay, Map Key
# Lights and the import preview.
Capture-TwitchChatShots
Capture-ScreenOverlayCard
Capture-MapKeyLights
Capture-ImportPreview
# The 6.0.0 Crosshair, Magnifier, Automation and Plugins pages.
Capture-CrosshairCard
Capture-MagnifierCard
Capture-AutomationCard
Capture-PluginsCard
# The 6.1.0 Touch Controller page and its Arrange window (#599).
Capture-TouchControllerShots

# The Pair dialog, every family it offers (Capture-PairDialog).
Capture-PairDialog

Write-Host "[3b] NFC reader device (last -- opens a modal dialog)"
Nav "Devices"; Start-Sleep -Milliseconds 600
if (Select-DeviceByName36 "NFC") {
    Cap "devices-nfc"
    # Live tag preview (NFC-Tags.md): with the NFC reader selected, the detail
    # pane lists the named tags plus an "Any NFC Tag" row. The tapped-row
    # highlight needs a live tag tap (hardware), so this captures the resting
    # named-tag list -- same selection, before the register/manage modal opens.
    Cap "nfc-live-preview"
    # The button is among the Settings card's tools (#574), brought into view
    # first.
    Scroll-PaneToAnchor -Anchor "Register / Manage NFC Tags" | Out-Null
    $nfcBtn = $null
    foreach ($b in (Find-AllSafe $script:uiaWin $btn36)) {
        if ($b.Current.Name -match "NFC Tag") { $nfcBtn = $b; break }
    }
    if ($nfcBtn) {
        Click-El $nfcBtn -Label "Register/Manage NFC Tags" -Delay 1300 | Out-Null
        # RegisterNfcTagDialog is a wpf-ui FluentWindow modal; grab its hwnd at open,
        # capture, then close with WM_CLOSE so it can't survive and hang the
        # web-capture step (Close-AnyModal can't see these FluentWindow modals).
        $nfcDlg = Get-ForegroundDialogHwnd
        # Same guard as wii-pair and the gesture recorder: if the modal did not
        # open, this saved the Devices page as nfc-register.png.
        if ($nfcDlg -ne [IntPtr]::Zero) { Cap "nfc-register" -AllowModal }
        else { Refuse-Shots @("nfc-register") "the NFC register dialog did not open" }
        Close-DialogHwnd $nfcDlg
        Close-AnyModal | Out-Null
    } else {
        Refuse-Shots @("nfc-register") "'Register / Manage NFC Tags' button not found"
    }
} else {
    Refuse-Shots @("devices-nfc", "nfc-live-preview", "nfc-register") "no NFC reader row"
}
Close-DeviceFolds
# Final safety: no leftover modal before the web-capture / cleanup steps.
Close-AnyModal | Out-Null

Write-Host ""
Write-Host "=== STEP 3c-ter: Profile edit dialog, polling override (#365) ===" -ForegroundColor Cyan
Capture-ProfilePollingOverride

Write-Host ""
Write-Host "=== STEP 3c-bis: Starter profile gallery (#256) ===" -ForegroundColor Cyan
Capture-StarterGallery

# ==============================================================================
# STEP 3d: Steam Workshop community configs (#9, v4.1.0)
# Owner-directed sequence: cold-forge opt-in, search performed with the game
# selected (Sonic X Shadow Generations), the game's config list, the manifest
# dossier for a selected config, then Save and Apply so the imported profile
# shows on the Profiles page. The import mutates ONLY the regenerated capture
# xml; the owner's real settings ride the backup and are restored in STEP 4.
# The dialog is a FluentWindow modal, UIA-shy from RootElement, so all
# in-dialog work goes through Find-DialogHwndByEnum + FromHandle and never
# walks the (disabled) main window while the modal is up.
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 3d: Steam Workshop (#9) ===" -ForegroundColor Cyan

Capture-Workshop

# Settings card for the feature (#9): scroll the Settings page to the bottom
# where the Community Configs card sits (opt-in now checked from the dialog
# enable, so the dependent legacy checkbox and cache/update buttons show).
Write-Host "[3d] Settings Community Configs card"
Open-SettingsGroup "Data" | Out-Null
# Scroll to the card's own heading, as the focused recipe does. A fixed -40
# was a guess at page length and the page grew past it: the 4.5.x frame and
# run 11 of the 5.0.0 prep both photographed Updates and Input Engine under
# this name.
ScrollContent -Clicks 90
if (Scroll-ToAnchor -Anchor "Community Configs") {
    ScrollContent -Clicks -10
    Start-Sleep -Milliseconds 500
    Cap "settings-community-configs"
} else {
    Refuse-Shots @("settings-community-configs") "anchor 'Community Configs' never came into view"
}
ScrollContent -Clicks 90

# Add a Controller, on a scene of its own that the recipe puts back.
try {
    Capture-AddController
} catch {
    $script:StateFailures += "Add a Controller failed: $($_.Exception.Message)"
    Write-Host "  !! Add a Controller failed: $($_.Exception.Message)" -ForegroundColor Red
}

# Home's first page, on a scene with no controller that the recipe puts back.
try {
    Capture-HomeFirstRun
} catch {
    $script:StateFailures += "Home's first page failed: $($_.Exception.Message)"
    Write-Host "  !! Home's first page failed: $($_.Exception.Message)" -ForegroundColor Red
}

# ---- 23. Web controller pages ----
# Every page in $script:WebShots, through the recipe the focused pass uses.
Write-Host "[$(Next)/$total] Web controller pages"
try {
    Capture-WebShots
} catch {
    $script:StateFailures += "the web controller pages failed: $($_.Exception.Message)"
    Write-Host "  !! the web controller pages failed: $($_.Exception.Message)" -ForegroundColor Red
}

# The page a phone opens for Remote Play, every row of $script:PlayShots.
try {
    Capture-PlayPageShots
} catch {
    $script:StateFailures += "Remote Play's page failed: $($_.Exception.Message)"
    Write-Host "  !! Remote Play's page failed: $($_.Exception.Message)" -ForegroundColor Red
}

# A device that asks and watches, for the card, the page and the title bar's
# mark, and the pictures of another PC, which the build draws.
try {
    Capture-RemotePlayLive
    Capture-WatchShots
} catch {
    $script:StateFailures += "Remote Play's card and windows failed: $($_.Exception.Message)"
    Write-Host "  !! Remote Play's card and windows failed: $($_.Exception.Message)" -ForegroundColor Red
}

# The 5.1.0 recipes: the uninstall previews, a mouse's Lighting and Force
# Feedback groups (two restarts, after every other shot of the Xbox slot), and
# the language shots, which take the interface out of English and put it
# back, so they come after every other shot but the colorways.
Write-Host ""
Write-Host "=== 5.1.0 surfaces ===" -ForegroundColor Cyan
try {
    Capture-UninstallPreviews
    Capture-MouseSteering
    Capture-PeripheralTabs
    Capture-ScreenColorLighting
    Capture-FalconPadShots
    Capture-LanguageShots
} catch {
    $script:StateFailures += "the 5.1.0 recipes failed: $($_.Exception.Message)"
    Write-Host "  !! the 5.1.0 recipes failed: $($_.Exception.Message)" -ForegroundColor Red
}

# ---- 39. The colorway gallery ----
# Last of all: its scene rewrites the staged settings, each colorway
# family's slot on the profile its colorways render, and STEP 4 puts the
# owner's file back after it.
Write-Host "[$(Next)/$total] Colorways"
try {
    Capture-Colorways
} catch {
    $script:StateFailures += "the colorways failed: $($_.Exception.Message)"
    Write-Host "  !! the colorways failed: $($_.Exception.Message)" -ForegroundColor Red
}

# The end of the passes behind the focused pass.
}

}
finally {
# ==============================================================================
# STEP 4: Cleanup (ALWAYS runs, including after a mid-run terminating error)
# ==============================================================================
Write-Host ""
Write-Host "=== STEP 4: Cleanup ===" -ForegroundColor Cyan

# Stop PadForge, restore XML. A run that stopped before taking its backup
# never replaced the settings file, so there is nothing to put back. A
# backup an earlier interrupted run left goes back here when the pre-flight
# had a marker's word for it, as the guards above would put it back. A
# backup the run has no such word for stays where it is, beside a settings
# file the run never wrote.
#
# The order is the point. PadForge is stopped first, because a live app saves
# its own state over a restored file. The marker goes as soon as the settings
# are back, before the backup does: a run that dies between the two leaves a
# backup with no marker beside a file with the same bytes, which the next run
# takes for what it is. The other order would leave a marker vouching for a
# backup the owner has since moved on from.
Write-Host "  Stopping PadForge..."
Get-Process PadForge -EA SilentlyContinue | Stop-Process -Force
Wait-PadForgeGone
if ((Test-Path $xmlBak) -and $script:BackupHoldsSettings) {
    # Once the run has taken its backup, the file about to be replaced is
    # the run's own capture file and its copy is a courtesy. Before that the
    # file may be anyone's, and it is not replaced unless the copy was made.
    $kept = $null
    $keptBak = $null
    try { $kept = Save-SettingsCopy $PadForgeXml }
    catch { Write-Host "  !! could not copy $PadForgeXml aside before the restore: $($_.Exception.Message)" -ForegroundColor Red }
    if ($kept -or $script:BackupTaken -or -not (Test-Path $PadForgeXml)) {
        Copy-Item $xmlBak $PadForgeXml -Force
        Remove-BackupMarker $xmlBak
        try {
            $keptBak = Save-SettingsCopy $xmlBak
            Remove-Item $xmlBak -Force
        } catch { Write-Host "  !! the backup could not be cleared and stays beside the restored file: $($_.Exception.Message)" -ForegroundColor Red }
        Write-Host "  Restored PadForge.xml from backup" -ForegroundColor Green
        if ($kept) { Write-Host "  The file it replaced is kept as $kept" -ForegroundColor DarkGray }
        if ($keptBak) { Write-Host "  The backup is kept as $keptBak" -ForegroundColor DarkGray }
    } else {
        Write-Host "  !! NOT restored: $PadForgeXml could not be copied aside first, and this run took no backup of its own. $xmlBak stays beside it for the next run to settle" -ForegroundColor Red
    }
} elseif (Test-Path $xmlBak) {
    Write-Host "  !! $xmlBak stays where it is. Nothing told this run that it holds the settings to put back, and the run never wrote the settings file" -ForegroundColor Red
} else {
    Write-Host "  No backup taken, so PadForge.xml was never replaced" -ForegroundColor DarkGray
}

# Clean up the temporary Edge profiles used for web screenshots.
foreach ($edgeTempProfile in @((Join-Path $env:TEMP "PadForge_EdgeCapture"), (Join-Path $env:TEMP "PadForge_EdgePlay"))) {
    if (Test-Path $edgeTempProfile) {
        Remove-Item $edgeTempProfile -Recurse -Force -EA SilentlyContinue
        Write-Host "  Cleaned up the temporary Edge profile $(Split-Path $edgeTempProfile -Leaf)"
    }
}

# Restore toast-notification settings to their pre-run values.
foreach ($tk in $toastKeys) {
    try {
        $prior = $toastPrior["$($tk.Path)|$($tk.Name)"]
        if ($null -eq $prior) { Remove-ItemProperty -Path $tk.Path -Name $tk.Name -EA SilentlyContinue }
        else { Set-ItemProperty -Path $tk.Path -Name $tk.Name -Value $prior -Type DWord }
    } catch { Write-Host "  !! toast restore failed for $($tk.Name): $_" -ForegroundColor Yellow }
}
Remove-Item $toastPriorPath -Force -EA SilentlyContinue
Write-Host "  Toast notification settings restored"

# Relaunch PadForge clean on the restored (owner) settings so the app is left
# running exactly as before the run.
Start-Process $PadForgeExe
Write-Host "  Relaunched PadForge on restored settings" -ForegroundColor Green


Write-Host ""
Write-Host "=== DONE ===" -ForegroundColor Cyan
# ==============================================================================
# COVERAGE AUDIT. Runs at the end of every capture, always.
# ==============================================================================
# Every wrong screenshot this project has shipped got through because nothing
# compared what the run PRODUCED against what the docs EXPECT. A stale image,
# a skipped step and a healthy one all look identical in a log full of green.
# So the run ends by answering three questions out loud:
#
#   1. Which images does a docs page reference that do not exist?   (broken)
#   2. Which images exist but are older than this run?              (stale)
#   3. Which images exist that no docs page and no site asset uses?  (orphan,
#      which in this project has always meant a page is missing its picture)
#
# None of these is fatal. All of them are printed. A run that ends with a
# non-empty list is a run whose output still needs work, and saying so here is
# the whole point.
$auditRoot = Split-Path (Split-Path $OutputDir -Parent) -Parent   # padforge.org
$mdFiles   = @(Get-ChildItem -Path (Split-Path $OutputDir -Parent) -Filter *.md -Recurse -EA SilentlyContinue)
$imgFiles  = @(Get-ChildItem -Path $OutputDir -Filter *.png -EA SilentlyContinue)

$referenced = New-Object System.Collections.Generic.HashSet[string]
foreach ($md in $mdFiles) {
    $txt = Get-Content $md.FullName -Raw -EA SilentlyContinue
    if (-not $txt) { continue }
    foreach ($m in [regex]::Matches($txt, '!\[[^\]]*\]\((?:\.\./)*images/([A-Za-z0-9._-]+)\)')) {
        $null = $referenced.Add($m.Groups[1].Value)
    }
}

$knownAssets = @("logo.png","icon.png","hidmaestro-logo-dark.png","hidmaestro-logo-light.png","about.png")
$runStart = $script:CaptureRunStart
if (-not $runStart) { $runStart = (Get-Date).AddHours(-6) }

$broken = @(); $stale = @(); $orphan = @()
foreach ($r in $referenced) {
    if (-not (Test-Path (Join-Path $OutputDir $r))) { $broken += $r }
}
foreach ($f in $imgFiles) {
    if ($knownAssets -contains $f.Name) { continue }
    if ($f.LastWriteTime -lt $runStart) { $stale += $f.Name }
    $base = [System.IO.Path]::GetFileNameWithoutExtension($f.Name)
    $usedBySite = $base -like "colorway-*"
    if (-not $usedBySite) {
        $siteJpg = Join-Path $auditRoot ("assets\screenshot-" + $base + ".jpg")
        if (Test-Path $siteJpg) { $usedBySite = $true }
    }
    if (-not $referenced.Contains($f.Name) -and -not $usedBySite) { $orphan += $f.Name }
}

Write-Host ""
Write-Host "=== COVERAGE AUDIT ===" -ForegroundColor Cyan
Write-Host ("  images produced/present : {0}" -f $imgFiles.Count)
Write-Host ("  referenced by docs      : {0}" -f $referenced.Count)
if ($broken.Count -gt 0) {
    Write-Host ("  BROKEN (referenced, missing): {0}" -f $broken.Count) -ForegroundColor Red
    foreach ($b in ($broken | Sort-Object)) { Write-Host "     $b" -ForegroundColor Red }
} else { Write-Host "  broken references       : 0" -ForegroundColor Green }
if ($stale.Count -gt 0) {
    Write-Host ("  STALE (older than this run): {0}" -f $stale.Count) -ForegroundColor Yellow
    foreach ($x in ($stale | Sort-Object)) { Write-Host "     $x" -ForegroundColor Yellow }
} else { Write-Host "  stale images            : 0" -ForegroundColor Green }
if ($orphan.Count -gt 0) {
    Write-Host ("  ORPHAN (used by nothing): {0}" -f $orphan.Count) -ForegroundColor Yellow
    Write-Host "     an orphan here has always meant a page is missing its picture" -ForegroundColor DarkGray
    foreach ($o in ($orphan | Sort-Object)) { Write-Host "     $o" -ForegroundColor Yellow }
} else { Write-Host "  orphan images           : 0" -ForegroundColor Green }
# A modal leak corrupts every shot after it, so it belongs in the audit
# beside the stale/broken counts rather than buried in the transcript.
if ($script:modalLeaks -gt 0) {
    Write-Host ("  MODAL LEAKS             : {0}  <-- shots after the leak are CORRUPT" -f $script:modalLeaks) -ForegroundColor Red
} else { Write-Host "  modal leaks             : 0" -ForegroundColor Green }
# A shot this run did not save keeps its old file, which the stale count
# alone would pass off as a quiet miss. Each name counts once, however many
# times a recipe refused it.
$notSaved = @($script:RefusedShots | Sort-Object -Unique)
if ($notSaved.Count -gt 0) {
    Write-Host ("  NOT SAVED               : {0}  <-- the run is INCOMPLETE" -f $notSaved.Count) -ForegroundColor Red
    foreach ($x in $notSaved) { Write-Host "     $x" -ForegroundColor Red }
} else { Write-Host "  shots not saved         : 0" -ForegroundColor Green }
if ((Get-Count $script:StateFailures) -gt 0) {
    Write-Host ("  FAILED STATE CHECKS     : {0}  <-- the run is INCOMPLETE" -f (Get-Count $script:StateFailures)) -ForegroundColor Red
    foreach ($x in $script:StateFailures) { Write-Host "     $x" -ForegroundColor Red }
} else { Write-Host "  failed state checks     : 0" -ForegroundColor Green }
Write-Host ""

Write-Host "Screenshots in: $OutputDir"
Write-Host ""
Get-ChildItem "$OutputDir\*.png" | Sort-Object Name | ForEach-Object {
    Write-Host ("  {0} ({1}KB)" -f $_.Name, [math]::Round($_.Length / 1024))
}
}

# Transcript closes LAST so the coverage audit above is recorded in the log.
# It used to stop before the audit ran, which meant the one report that says
# whether the run actually covered everything went to the console and nowhere else.
#
# Every run that reaches the end of the try comes through here, a focused run
# included. A run that stops on an exit inside the try, on an error or on
# CTRL+C runs the finally and not these lines.
Stop-Transcript | Out-Null
Remove-Item $lockPath -Force -EA SilentlyContinue
# The exit code is always written out. A script that simply ends leaves
# $LASTEXITCODE as the last native command set it, and
# capture_all_wrapper.ps1 passes that variable on.
if ((Get-Count $script:RefusedShots) -gt 0 -or (Get-Count $script:StateFailures) -gt 0) { exit 1 }
exit 0
