<#
.SYNOPSIS
指定フォルダー内のファイルの更新日時範囲を表示します。

.DESCRIPTION
指定フォルダー直下のファイルを対象に、最終更新日時（LastWriteTime）が
最も古いファイルと最も新しいファイル、およびその時間差を表示します。
サブフォルダーは検索しません。

.PARAMETER FolderPath
調査するフォルダーのパス。

.EXAMPLE
.\Get-FileTimeRange.ps1 -FolderPath C:\Data
#>
[CmdletBinding()]
param(
	[Parameter(Mandatory = $true)]
	[ValidateNotNullOrEmpty()]
	[string]$FolderPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

try
{
	$folderFullPath = [System.IO.Path]::GetFullPath($FolderPath)
}
catch
{
	throw "フォルダーパスを解決できません: $($_.Exception.Message)"
}

if( -not [System.IO.Directory]::Exists($folderFullPath) )
{
	throw "フォルダーが見つかりません: $folderFullPath"
}

$files = @(
	Get-ChildItem -LiteralPath $folderFullPath -File -Force
)

if( $files.Count -eq 0 )
{
	throw "指定フォルダーにファイルがありません: $folderFullPath"
}

$orderedFiles = @(
	$files | Sort-Object `
		-Property @{
			Expression = 'LastWriteTime'
			Ascending = $true
		}, @{
			Expression = 'FullName'
			Ascending = $true
		}
)
$oldestFile = $orderedFiles[0]
$newestFile = $orderedFiles[$orderedFiles.Count - 1]

[pscustomobject]@{
	FolderPath = $folderFullPath
	FileCount = $orderedFiles.Count
	OldestFileName = $oldestFile.Name
	OldestFilePath = $oldestFile.FullName
	OldestLastWriteTime = $oldestFile.LastWriteTime
	NewestFileName = $newestFile.Name
	NewestFilePath = $newestFile.FullName
	NewestLastWriteTime = $newestFile.LastWriteTime
	TimeDifference = $newestFile.LastWriteTime - $oldestFile.LastWriteTime
}
