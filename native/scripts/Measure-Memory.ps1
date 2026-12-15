param([string]$Executable=(Join-Path $PSScriptRoot '..\artifacts\win-x64\DesktopNook.exe'),[ValidateRange(1,100)][int]$Cycles=10,[string[]]$Variants=@('on-1','off-1','off-2','on-2'),[switch]$ProductionPlacement,[switch]$Software,[ValidateRange(0,200)][int]$NoteCards=0,
    [switch]$Standby, [switch]$FastStandby,
    [ValidateSet('Taskbar','Tray','Launch','Stop')][string]$WakeVia='Taskbar',
    [ValidateRange(1,86400)][int]$StandbySeconds=60, [ValidateRange(1,3600)][int]$ExpandedSeconds=10)
$ErrorActionPreference='Stop'
Add-Type @"
using System;using System.Runtime.InteropServices;
public static class AuditWindow {
[StructLayout(LayoutKind.Sequential)]public struct Memory {public uint Size,Faults;public UIntPtr PeakWorking,Working,PeakPaged,Paged,PeakNonPaged,NonPaged,Pagefile,PeakPagefile,Private,PrivateWorking;public ulong SharedCommit;}
[DllImport("psapi.dll",SetLastError=true)]public static extern bool GetProcessMemoryInfo(IntPtr process,ref Memory memory,uint size);
[DllImport("user32.dll")]public static extern bool ShowWindowAsync(IntPtr h,int state);
[DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
[StructLayout(LayoutKind.Sequential)]public struct Bounds {public int Left,Top,Right,Bottom;}
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr window,out Bounds rect);
[DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr window,int message,IntPtr w,IntPtr l,uint flags,uint timeout,out IntPtr result);
[DllImport("dwmapi.dll")] public static extern int DwmFlush();
[DllImport("user32.dll")]public static extern IntPtr SendMessage(IntPtr h,int message,IntPtr wParam,IntPtr lParam);
}
"@
$base=Join-Path $env:TEMP ('Qingxia-memory-audit-'+[guid]::NewGuid().ToString('N'));New-Item -ItemType Directory -Path $base|Out-Null
[IO.File]::WriteAllText((Join-Path $env:TEMP 'Qingxia-current-memory-audit.txt'),$base)
$exe=(Resolve-Path -LiteralPath $Executable).Path;$results=@()
foreach($variant in $Variants){
$mode=$variant.Split('-')[0];$root=Join-Path $base $variant;$data=Join-Path $root 'Data';$desktop=Join-Path $root 'Desktop';New-Item -ItemType Directory -Path $data,$desktop|Out-Null
$categories=@(0..5|ForEach-Object{@{Id=('c'+$_);Name=('测试分类'+$_)}})+@(@{Id='uncategorized';Name='未分类'})
$items=@(1..58|ForEach-Object{$id=[guid]::NewGuid().ToString('N');$file=('入口'+$_+'.url');$vault=Join-Path $data ('vault\'+$id);New-Item -ItemType Directory -Path $vault|Out-Null;$path=Join-Path $vault $file;[IO.File]::WriteAllText($path,"[InternetShortcut]`r`nURL=https://example.invalid/`r`n");@{Id=$id;Name=('入口'+$_);Kind='shortcut';CategoryId=$categories[($_-1)%7].Id;OriginalPath=(Join-Path $desktop $file);FileName=$file;Hash=(Get-FileHash $path).Hash}})
[IO.File]::WriteAllText((Join-Path $data 'state.json'),(@{Version=1;Categories=$categories;Items=$items}|ConvertTo-Json -Depth 7))
[IO.File]::WriteAllText((Join-Path $data 'preferences.json'),(@{CloseEndsProcess=$false;MotionMode=$mode}|ConvertTo-Json))
if($NoteCards -gt 0){
    $noteData=Join-Path $data 'Notes'
    New-Item -ItemType Directory -Path $noteData|Out-Null
    $project=[guid]::NewGuid().ToString('N')
    $records=@(1..$NoteCards|ForEach-Object{
        @{Id=[guid]::NewGuid().ToString('N');ProjectId=$project;Title="验证便签 $_";Kind='todo'
          Tasks=@(@{Text='检查状态';Done=$false},@{Text='保留备注';Done=$true})}
    })
    $notes=@{Format=2;Revision=1;LeftFraction=.646;ActiveProject=$project;RecordsInDisplayOrder=$true
        Categories=@(@{Project=@{Id=$project;Name='验证分类'};Records=$records})}
    [IO.File]::WriteAllText((Join-Path $noteData 'notes.json'),($notes|ConvertTo-Json -Depth 8))
}
if ($Standby) {
    $preferences = @{ CloseEndsProcess=$false; MotionMode=$mode; ColorTheme='glass'; PanelStyle='Aperture'; StandbyMinutes=5 }
    [IO.File]::WriteAllText((Join-Path $data 'preferences.json'), ($preferences | ConvertTo-Json))
    $appearance = Join-Path $data 'TaskbarAppearance'
    New-Item -ItemType Directory -Path $appearance | Out-Null
    $profile = @{ Format=1; Enabled=$true; Style='clear'; Color='#152D42'; Alpha=0; BlurRadius=9; FollowScenes=$false; FloatingLayout=$false }
    [IO.File]::WriteAllText((Join-Path $appearance 'settings.json'), ($profile | ConvertTo-Json))
}
$arguments=@('--sandbox',('"'+$root+'"'),'--autostart');if(-not $ProductionPlacement){$arguments+='--keep-open-verification'}
if($Software){$arguments+='--software-rendering'}
if ($Standby) {
    $arguments += '--standby-test'
    if ($FastStandby) { $arguments += '--fast-standby' }
}
$p=Start-Process -FilePath $exe -ArgumentList $arguments -WindowStyle Hidden -PassThru
try{
$null=$p.WaitForInputIdle(15000);Start-Sleep -Seconds 3;$p.Refresh();$h=$p.MainWindowHandle
if($h -eq [IntPtr]::Zero){throw 'No sandbox window'}
$samples=@();function Sample($stage){$p.Refresh();$m=[AuditWindow+Memory]::new();$m.Size=[Runtime.InteropServices.Marshal]::SizeOf($m);if(-not [AuditWindow]::GetProcessMemoryInfo($p.Handle,[ref]$m,$m.Size)){throw 'Private working set unavailable on this Windows version'};[pscustomobject]@{stage=$stage;privateWorkingSet=$m.PrivateWorking.ToUInt64();workingSet=$p.WorkingSet64;private=$p.PrivateMemorySize64;handles=$p.HandleCount;cpuMs=$p.TotalProcessorTime.TotalMilliseconds}}
$samples+=Sample 'startup-minimized'
[AuditWindow]::ShowWindowAsync($h,9)|Out-Null;Start-Sleep -Seconds 3;$samples+=Sample 'first-open'
foreach($n in 1..$Cycles){[AuditWindow]::SendMessage($h,0x112,[IntPtr]0xf020,[IntPtr]::Zero)|Out-Null;Start-Sleep -Milliseconds 650;[AuditWindow]::ShowWindowAsync($h,9)|Out-Null;Start-Sleep -Milliseconds 650}
$samples+=Sample ('after-'+$Cycles+'-cycles-open')
[AuditWindow]::SendMessage($h,0x112,[IntPtr]0xf020,[IntPtr]::Zero)|Out-Null;Start-Sleep -Seconds 3;$samples+=Sample 'idle-minimized-3s';Start-Sleep -Seconds 3;$samples+=Sample 'idle-minimized-6s'
if ($Standby) {
    $old = $p
    $indexBefore = (Get-FileHash -LiteralPath (Join-Path $data 'state.json')).Hash
    $notesPath = Join-Path $data 'Notes\notes.json'
    if ($NoteCards) { $notesBefore = (Get-FileHash -LiteralPath $notesPath).Hash }
    $standbyTimeout = if ($FastStandby) { 30000 } else { 325000 }
    if (!$old.WaitForExit($standbyTimeout)) { throw 'The warm UI did not yield to standby.' }
    $deadline = [datetime]::UtcNow.AddSeconds(10)
    do {
        Start-Sleep -Milliseconds 250
        $identity = Get-Content -LiteralPath (Join-Path $root 'instance.pid') -ErrorAction SilentlyContinue
    } until (($identity.Count -ge 2 -and $identity[0] -ne $old.Id) -or [datetime]::UtcNow -gt $deadline)
    $p = Get-Process -Id ([int]$identity[0])
    if ($p.Path -ne $exe -or $p.Id -eq $old.Id) { throw 'Unexpected standby owner.' }
    Start-Sleep -Seconds 3
    $p.Refresh()
    $h = $p.MainWindowHandle
    if (!$h -or ![AuditWindow]::IsIconic($h)) { throw 'Standby window missing or visible.' }
    if (!($p.Modules | Where-Object ModuleName -eq 'QingxiaTaskbarCore.dll')) { throw 'Isolated taskbar worker missing.' }
    $held = 0
    do {
        $sample = Sample "standby-${held}s"
        $samples += $sample
        if ($sample.privateWorkingSet -ge 50000000 -or $sample.private -ge 50000000) {
            $sample | ConvertTo-Json
            throw 'Standby exceeded the 50 MB budget.'
        }
        if ($held -eq $StandbySeconds) { break }
        $delay = [Math]::Min(10, $StandbySeconds - $held)
        Start-Sleep -Seconds $delay
        $held += $delay
    } while ($true)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    switch ($WakeVia) {
        'Taskbar' { [void][AuditWindow]::ShowWindowAsync($h,9) }
        'Tray' { [void][AuditWindow]::SendMessage($h,0x804a,[IntPtr]::Zero,[IntPtr]0x10400) }
        'Launch' {
            $again = Start-Process -FilePath $exe -ArgumentList @('--sandbox',('"'+$root+'"')) -WindowStyle Hidden -PassThru
            if (!$again.WaitForExit(7000)) { throw 'Duplicate launch did not exit.' }
        }
    }
    if ($WakeVia -ne 'Stop') {
        $bounds = [AuditWindow+Bounds]::new()
        $reply = [IntPtr]::Zero
        do {
            $p.Refresh()
            $window = $p.MainWindowHandle
            $shown = $window -and ![AuditWindow]::IsIconic($window) -and
                [AuditWindow]::GetWindowRect($window,[ref]$bounds) -and
                ($bounds.Right-$bounds.Left) -gt 300 -and ($bounds.Bottom-$bounds.Top) -gt 200 -and
                [AuditWindow]::SendMessageTimeout($window,0,[IntPtr]::Zero,[IntPtr]::Zero,2,25,[ref]$reply)
            if (!$shown) { Start-Sleep -Milliseconds 10 }
        } until ($shown -or $watch.ElapsedMilliseconds -gt 10000)
        if (!$shown) { throw "Standby wake failed via $WakeVia." }
        [void][AuditWindow]::DwmFlush()
        $wakeMs = $watch.ElapsedMilliseconds
        $samples += [pscustomobject]@{stage="presented-$WakeVia";elapsedMs=$wakeMs;nativePanel=($window -eq $h)}
        $elapsed = 0
        do {
            $sample = Sample "expanded-${elapsed}s"
            $samples += $sample
            if ([AuditWindow]::IsIconic($window) -or $p.MainWindowHandle -ne $window) { throw 'Panel left foreground mode during verification.' }
            if ($sample.privateWorkingSet -ge 50000000 -or $sample.private -ge 50000000) {
                $sample | ConvertTo-Json
                throw 'Expanded panel exceeded the 50 MB budget.'
            }
            if ($elapsed -ge $ExpandedSeconds) { break }
            $delay = [Math]::Min(5, $ExpandedSeconds-$elapsed)
            Start-Sleep -Seconds $delay
            $elapsed += $delay
        } while ($true)
    }
    if ((Get-FileHash -LiteralPath (Join-Path $data 'state.json')).Hash -ne $indexBefore -or
        ($NoteCards -and (Get-FileHash -LiteralPath $notesPath).Hash -ne $notesBefore)) {
        throw 'Collection or note data changed during standby.'
    }
} else {
    Start-Sleep -Seconds 9
    $samples+=Sample 'idle-minimized-15s'
}
$row=[pscustomobject]@{variant=$variant;cycles=$Cycles;items=58;categories=7;notes=$NoteCards;samples=$samples};$results+=$row;$row|ConvertTo-Json -Depth 7
[IO.File]::WriteAllText((Join-Path $base 'results.json'),($results|ConvertTo-Json -Depth 7))
}finally{$stop=Start-Process -FilePath $exe -ArgumentList @('--sandbox',('"'+$root+'"'),'--maintenance=stop') -WindowStyle Hidden -PassThru;$stop.WaitForExit();if($stop.ExitCode -ne 0){throw 'Sandbox stop failed'}}
}
