# Run in a child pwsh process on Linux only. No Storage or CIM module is loaded.
if (!$IsLinux) { throw 'Storage mocks require Linux' }
$ErrorActionPreference = 'Stop'
$code = Get-Content -Raw "$PSScriptRoot/../CODE.CLI/Deployment/Storage.ps1"
$code = $code.Remove($code.IndexOf('    $user ='), $code.IndexOf('    $part =') - $code.IndexOf('    $user ='))
$root = '\\?\Volume{11111111-1111-1111-1111-111111111111}\'
function Get-PnpDeviceProperty { @{Data=[datetime]'2026-01-01'} }
function Get-Disk {
    [pscustomobject]@{Number=1; BusType='USB'; Path='usb'; UniqueId='abc'; SerialNumber='123';
        HealthStatus='Healthy'; Size=64GB; PartitionStyle='MBR'; NumberOfPartitions=1; IsBoot=($env:CASE -eq 'boot')}
}
$script:size = 40GB
function Get-Partition($DriveLetter, $DiskNumber) {
    $number = if ($DriveLetter -eq 'C' -and $env:CASE -ne 'sibling') { 0 } else { 1 }
    [pscustomobject]@{PartitionNumber=1; DiskNumber=$number; Offset=1MB; DriveLetter='F'; Size=$script:size;
        AccessPaths=@($root); MbrType=12; Type='FAT32'}
}
function Get-Volume($Partition) {
    [pscustomobject]@{DriveLetter='F'; Path=$root; FileSystem='FAT32'; FileSystemLabel='OLD'}
}
function Get-CimInstance($class, $Filter) {
    switch ($class) {
        Win32_DiskDrive { @{PNPDeviceID='id'; Model='Test'; Manufacturer='Mock'} }
        Win32_LogicalDisk { @{DriveType=2} }
        Win32_Volume { [pscustomobject]@{DeviceID=$root; PageFilePresent=($env:CASE -eq 'paging'); SystemVolume=$false; BootVolume=$false} }
    }
}
function Remove-Partition { [Console]::WriteLine('remove') }
function New-Partition($InputObject, $Offset, $Size, $DriveLetter) {
    [Console]::WriteLine('create')
    $script:size = $Size
    [pscustomobject]@{PartitionNumber=1; DiskNumber=$InputObject.Number; Offset=$Offset; Size=$Size}
}
function Format-Volume($Partition, $FileSystem) { [Console]::WriteLine("format $FileSystem") }
function Set-Partition { [Console]::WriteLine('type') }
function Set-Volume { [Console]::WriteLine('relabel') }
function Write-VolumeCache { [Console]::WriteLine('flush') }
& ([scriptblock]::Create($code))
