$ErrorActionPreference = 'Stop'
$updates = [Collections.Generic.List[object]]::new()
$lock = $null
$preserveBackup = $false

try {
    $parent = Get-Process -Id $config.ParentPid -ErrorAction SilentlyContinue
    if ($parent -and !$parent.WaitForExit(30000)) {
        throw 'TinyExplorer did not close within 30 seconds.'
    }

    $root = [IO.Path]::GetFullPath($config.Destination)
    $payload = Join-Path $config.Directory 'payload'
    $backup = Join-Path $config.Directory 'backup'
    $lock = [IO.FileStream]::new((Join-Path $root '.tinyexplorer-update.lock'), [IO.FileMode]::CreateNew,
        [IO.FileAccess]::Write, [IO.FileShare]::None, 4096, [IO.FileOptions]::DeleteOnClose)

    foreach ($file in Get-ChildItem -LiteralPath $payload -File -Recurse) {
        $relative = $file.FullName.Substring($payload.Length + 1)
        $target = Join-Path $root $relative
        $folder = [IO.Path]::GetDirectoryName($target)
        for ($ancestor = [IO.DirectoryInfo]::new($folder); $ancestor; $ancestor = $ancestor.Parent) {
            if ($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
                throw "The update destination contains a redirected folder: $($ancestor.FullName)"
            }
        }
        [void][IO.Directory]::CreateDirectory($folder)
        $exists = [IO.File]::Exists($target)
        $saved = Join-Path $backup $relative
        if ($exists) {
            if ([IO.File]::GetAttributes($target) -band [IO.FileAttributes]::ReparsePoint) {
                throw "The update destination contains a redirected file: $target"
            }
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($saved))
            [IO.File]::Copy($target, $saved)
        }
        $temporary = Join-Path $folder ".tinyexplorer-$([guid]::NewGuid()).tmp"
        try {
            [IO.File]::Copy($file.FullName, $temporary)
            if ($exists) {
                $updates.Add(@{ Target = $target; Backup = $saved; Existed = $true })
                [IO.File]::Replace($temporary, $target, [NullString]::Value)
            } else {
                [IO.File]::Move($temporary, $target)
                $updates.Add(@{ Target = $target; Backup = $saved; Existed = $false })
            }
        } finally {
            [IO.File]::Delete($temporary)
        }
    }
} catch {
    $failure = $_.Exception.Message
    for ($i = $updates.Count - 1; $i -ge 0; $i--) {
        $entry = $updates[$i]
        try {
            if ($entry.Existed) {
                [IO.File]::Copy($entry.Backup, $entry.Target, $true)
            } else {
                [IO.File]::Delete($entry.Target)
            }
        } catch {
            $preserveBackup = $true
        }
    }
    if ($preserveBackup) { $failure += "`nBackup: $backup" }
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($failure, 'TinyExplorer')
} finally {
    if ($lock) { $lock.Dispose() }
    $work = [IO.DirectoryInfo]::new($config.Directory)
    $temp = [IO.DirectoryInfo]::new([IO.Path]::GetTempPath())
    if (!$preserveBackup -and $work.Parent.FullName -eq $temp.FullName.TrimEnd([IO.Path]::DirectorySeparatorChar) -and
        $work.Name -match '^TinyExplorer-update-[0-9a-f]{32}$' -and
        !($work.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $work.FullName -Recurse -Force -ErrorAction SilentlyContinue
    }
}

if (!$preserveBackup -and (!$parent -or $parent.HasExited)) {
    Start-Process -FilePath $config.Executable -WorkingDirectory $config.Destination
}
