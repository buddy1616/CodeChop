$ErrorActionPreference = 'Stop'
$WarningPreference = 'SilentlyContinue'
$ProgressPreference = 'SilentlyContinue'
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

function SingleResult($items, $name) {
    if (@($items).Count -ne 1 -or $null -eq $items) { throw "Missing or ambiguous $name" }
    return @($items)[0]
}

function Arrival {
    $property = SingleResult (Get-PnpDeviceProperty -InstanceId $hardware.PNPDeviceID -KeyName DEVPKEY_Device_LastArrivalDate) 'USB arrival'
    if ($property.Data -isnot [datetime]) { throw 'Unable to determine USB connection identity' }
    return $property.Data.Ticks
}

function CheckDisk {
    $current = SingleResult (Get-Disk -Number $disk.Number) 'physical disk'
    if ($current.Path -ne $disk.Path -or $current.UniqueId -ne $disk.UniqueId -or
        $current.SerialNumber -ne $disk.SerialNumber -or $current.BusType -ne 'USB' -or
        (Arrival) -ne $arrivalTime -or $current.IsBoot -or $current.IsSystem -or $current.IsReadOnly -or $current.IsOffline) {
        throw 'USB disconnected, replaced or protected'
    }
}

try {
    $request = [Console]::ReadLine() | ConvertFrom-Json
    $letter = $request.drive
    if ($letter -cnotmatch '^[A-Z]$') { throw 'Invalid USB letter' }
    $user = [Security.Principal.WindowsPrincipal]::new([Security.Principal.WindowsIdentity]::GetCurrent())
    if (!$user.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
        throw 'Administrator access required for disk inspection and volume flushing. Run codec from an elevated console.'
    }
    $part = SingleResult (Get-Partition -DriveLetter $letter) 'drive partition'
    $disk = SingleResult (Get-Disk -Number $part.DiskNumber) 'physical disk'
    $volume = SingleResult (Get-Volume -Partition $part) 'volume'
    $hardware = SingleResult (Get-CimInstance Win32_DiskDrive -Filter "Index=$($disk.Number)") 'disk hardware'
    $local = SingleResult (Get-CimInstance Win32_LogicalDisk -Filter "DeviceID='$letter`:'") 'local drive'
    if ($local.DriveType -notin 2,3 -or $disk.BusType -ne 'USB' -or $disk.PartitionStyle -notin 'MBR','GPT' -or
        $volume.DriveLetter -ne $letter -or $volume.Path -notmatch '^\\\\\?\\Volume\{[0-9a-f-]{36}\}\\$' -or
        $part.AccessPaths -notcontains $volume.Path -or $disk.HealthStatus -ne 'Healthy' -or
        !$disk.Path -or !$hardware.PNPDeviceID -or !$hardware.Model -or
        [string]::IsNullOrWhiteSpace($disk.UniqueId) -or [string]::IsNullOrWhiteSpace($disk.SerialNumber)) {
        throw 'Expected a uniquely identifiable local USB disk with a mounted partition'
    }
    $null = SingleResult (Get-Disk | Where-Object { $_.UniqueId -eq $disk.UniqueId }) 'disk unique ID'
    $arrivalTime = Arrival
    $protected = $disk.IsBoot -or $disk.IsSystem -or $disk.IsClustered -or $disk.BootFromDisk
    foreach ($root in $request.roots) {
        $other = SingleResult (Get-Partition -DriveLetter $root) "protected drive $root"
        if ($other.DiskNumber -eq $disk.Number) { $protected = $true }
    }
    # Permit ordinary basic data only. Reject ESP, recovery, dynamic and unknown types.
    $parts = @(Get-Partition -DiskNumber $disk.Number | Sort-Object Offset)
    if (!$parts.Count -or $parts.Count -ne $disk.NumberOfPartitions) { throw 'Incomplete partition inventory' }
    $summary = foreach ($p in $parts) {
        if ($p.IsSystem -or $p.IsBoot -or $p.IsHidden -or $p.IsOffline -or $p.IsShadowCopy -or
            ($disk.PartitionStyle -eq 'GPT' -and $p.GptType -ne '{ebd0a0a2-b9e5-4433-87c0-68b6b72699c7}') -or
            ($disk.PartitionStyle -eq 'MBR' -and [int]$p.MbrType -notin 6,7,11,12,14)) { $protected = $true }
        $v = SingleResult (Get-Volume -Partition $p) 'partition volume'
        $info = SingleResult (Get-CimInstance Win32_Volume | Where-Object { $_.DeviceID -eq $v.Path }) 'volume safety information'
        if ($info.PageFilePresent -ne $false -or $info.SystemVolume -ne $false -or $info.BootVolume -ne $false) { $protected = $true }
        "#$($p.PartitionNumber) $($p.DriveLetter) $($p.Type) $($v.FileSystem) offset=$($p.Offset) bytes=$($p.Size) $($p.Guid)"
    }
    $state = [ordered]@{
        Drive=$letter; Disk=[int]$disk.Number; Bus=[string]$disk.BusType; Capacity=$disk.Size
        Identity="$($disk.UniqueId) | $($disk.SerialNumber) | $($hardware.PNPDeviceID) | $($disk.Path) | $arrivalTime"
        Model="$($hardware.Manufacturer) $($hardware.Model)"; Layout=[string]$disk.PartitionStyle
        Partition=[int]$part.PartitionNumber; Size=$part.Size; Offset=$part.Offset
        Partitions=($summary -join '; '); FileSystem=[string]$volume.FileSystem
        Root=$volume.Path; Label=[string]$volume.FileSystemLabel; Protected=[bool]$protected
        ReadOnly=($disk.IsOffline -or $disk.IsReadOnly -or $part.IsReadOnly)
        Compatible=($disk.PartitionStyle -eq 'GPT' -or [int]$part.MbrType -in 11,12)
        ObjectId=$part.ObjectId; DeviceId=$disk.ObjectId; Signature=$disk.Signature; Guid=$disk.Guid
    }
    $snapshot = $state | ConvertTo-Json -Compress
    if ($request.action -eq 'Inspect') { [Console]::WriteLine($snapshot); exit 0 }
    if ($protected -or $state.ReadOnly -or $snapshot -cne $request.expected) {
        throw 'Device or partition changed, protected or read-only. No operation permitted.'
    }
    CheckDisk
    switch ($request.action) {
        'Flush' { Write-VolumeCache -DriveLetter $letter }
        'Preserve' { Set-Volume -InputObject $volume -NewFileSystemLabel $request.label }
        { $_ -in 'Format','ReplacePartition' } {
            if ($request.action -eq 'ReplacePartition') {
                if ($part.Size -le 30GB) { throw 'Unexpected partition size' }
                $offset = $part.Offset
                Remove-Partition -InputObject $part -Confirm:$false
                CheckDisk
                $part = SingleResult (New-Partition -InputObject $disk -Offset $offset -Size 30GB -DriveLetter $letter) 'new partition'
                if ($part.Offset -ne $offset -or $part.Size -ne 30GB -or $part.DiskNumber -ne $disk.Number) {
                    throw 'Unexpected replacement layout'
                }
            }
            $assigned = SingleResult (Get-Partition -DriveLetter $letter) 'format destination'
            if ($assigned.DiskNumber -ne $disk.Number -or $assigned.PartitionNumber -ne $part.PartitionNumber -or
                $assigned.Offset -ne $part.Offset -or $assigned.Size -ne $part.Size) { throw 'Format destination changed' }
            CheckDisk
            $null = Format-Volume -Partition $part -FileSystem FAT32 -NewFileSystemLabel $request.label -Confirm:$false
            if ($disk.PartitionStyle -eq 'MBR') {
                CheckDisk
                Set-Partition -InputObject $part -MbrType 12
            }
        }
        default { throw 'Unknown deployment operation' }
    }
} catch {
    [Console]::WriteLine($_.Exception.Message)
    exit 1
}
