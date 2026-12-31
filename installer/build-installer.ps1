param([Parameter(Mandatory=$true)][string]$WixExe,[Parameter(Mandatory=$true)][string]$UiExtension)
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$app=Join-Path $root 'app-1.1.0'
$out=Join-Path (Split-Path $root -Parent) 'Tirazh-Setup-1.1.0-x64.msi'
function EscapeXml([string]$value){[Security.SecurityElement]::Escape($value)}
function StableId([string]$path){'P'+[Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes($path.ToLowerInvariant()))).Substring(0,24)}
$payload=[Collections.Generic.List[object]]::new()
Get-ChildItem -LiteralPath $app -Recurse -File | ForEach-Object {
  $relative=[IO.Path]::GetRelativePath($app,$_.FullName)
  $payload.Add(@{Relative=$relative;Source='$(var.PackageRoot)\app-1.1.0\'+$relative})
}
Get-ChildItem -LiteralPath (Join-Path $root 'licenses') -Recurse -File | ForEach-Object {
  $relative=[IO.Path]::GetRelativePath($root,$_.FullName)
  $payload.Add(@{Relative=$relative;Source='$(var.PackageRoot)\'+$relative})
}
foreach($name in @('THIRD_PARTY_NOTICES.md','INSTALL.txt')){$payload.Add(@{Relative=$name;Source='$(var.PackageRoot)\'+$name})}
# Distribute the modified, reciprocally licensed WiX dialog source with the installer.
$payload.Add(@{Relative='InstallerSource\GbpInstallDir.wxs';Source='$(var.PackageRoot)\installer\GbpInstallDir.wxs'})
$dirs=@{''='INSTALLFOLDER'}
$xml=[Text.StringBuilder]::new('<Wix xmlns="http://wixtoolset.org/schemas/v4/wxs"><Fragment>')
foreach($entry in $payload) {
  $parent=[IO.Path]::GetDirectoryName($entry.Relative)
  $path=''
  foreach($part in ($parent -split '\\' | Where-Object {$_})) {
    $next=if($path){$path+'\'+$part}else{$part}
    if(!$dirs.ContainsKey($next)) {
      $dirs[$next]=StableId $next
      [void]$xml.Append('<DirectoryRef Id="'+$dirs[$path]+'"><Directory Id="'+$dirs[$next]+'" Name="'+(EscapeXml $part)+'" /></DirectoryRef>')
    }
    $path=$next
  }
}
$ids=[Collections.Generic.List[string]]::new()
foreach($entry in $payload) {
  $id=StableId $entry.Relative;$ids.Add($id)
  $directory=$dirs[[IO.Path]::GetDirectoryName($entry.Relative)]
  $guid=[Guid]::ParseExact([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes("GreenBatchPrint component "+$entry.Relative.ToLowerInvariant()))).Substring(0,32),"N").ToString()
  $fileId=if($entry.Relative -eq 'GreenBatchPrint.exe'){'AppExe'}else{'F'+$id}
  [void]$xml.Append('<DirectoryRef Id="'+$directory+'"><Component Id="'+$id+'" Guid="'+$guid+'"><File Id="'+$fileId+'" Source="'+(EscapeXml $entry.Source)+'" /><RegistryValue Root="HKCU" Key="Software\GreenBatchPrint\InstallerFiles" Name="'+$id+'" Type="integer" Value="1" KeyPath="yes" /></Component></DirectoryRef>')
}
foreach($directory in $dirs.Values) {
  $id='Clean'+$directory;$ids.Add($id)
  [void]$xml.Append('<DirectoryRef Id="'+$directory+'"><Component Id="'+$id+'" Guid="*"><RemoveFolder Id="R'+$directory+'" On="uninstall" /><RegistryValue Root="HKCU" Key="Software\GreenBatchPrint\InstallerFolders" Name="'+$directory+'" Type="integer" Value="1" KeyPath="yes" /></Component></DirectoryRef>')
}
[void]$xml.Append('<ComponentGroup Id="Payload">')
foreach($id in $ids){[void]$xml.Append('<ComponentRef Id="'+$id+'" />')}
[void]$xml.Append('</ComponentGroup></Fragment></Wix>')
$manifest=Join-Path $PSScriptRoot 'Payload.wxs'
[IO.File]::WriteAllText($manifest,$xml.ToString())
& $WixExe build (Join-Path $PSScriptRoot 'Package.wxs') $manifest (Join-Path $PSScriptRoot 'GbpInstallDir.wxs') -arch x64 -culture ru-ru -ext $UiExtension -d "PackageRoot=$root" -o $out
if($LASTEXITCODE -ne 0){throw "Ошибка сборки MSI: $LASTEXITCODE"}
$hash=(Get-FileHash -LiteralPath $out -Algorithm SHA256).Hash
Set-Content -LiteralPath ($out+'.sha256') -Value ($hash+'  '+[IO.Path]::GetFileName($out))
[pscustomobject]@{Installer=$out;Files=$payload.Count;Bytes=(Get-Item -LiteralPath $out).Length;SHA256=$hash}
