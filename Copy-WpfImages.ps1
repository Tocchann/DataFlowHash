<#
.SYNOPSIS
WPF/WIC で扱える画像拡張子を持つファイルをコピーします。

.DESCRIPTION
コピー元フォルダー以下を再帰的に走査し、WPF/WIC に登録されているデコーダーの
拡張子と一致するファイルだけをコピーします。ファイル内容はデコードせず、
拡張子だけで高速に判定します。コピー元からの相対パスは維持され、コピー先に
同名ファイルがある場合はスキップします。

.PARAMETER SourceFolder
画像を検索するコピー元フォルダー。

.PARAMETER DestinationFolder
画像のコピー先フォルダー。

.PARAMETER ListSupportedExtensions
ファイルをコピーせず、WPF/WIC に登録されている画像拡張子の一覧を表示します。

.EXAMPLE
.\Copy-WpfImages.ps1 -SourceFolder C:\Images -DestinationFolder C:\ExportedImages

.EXAMPLE
.\Copy-WpfImages.ps1 -ListSupportedExtensions
#>
[CmdletBinding()]
param(
	[Parameter(Mandatory = $true, ParameterSetName = 'Copy')]
	[ValidateNotNullOrEmpty()]
	[string]$SourceFolder,

	[Parameter(Mandatory = $true, ParameterSetName = 'Copy')]
	[ValidateNotNullOrEmpty()]
	[string]$DestinationFolder,

	[Parameter(Mandatory = $true, ParameterSetName = 'List')]
	[switch]$ListSupportedExtensions
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Get-NormalizedFullPath
{
	param(
		[Parameter(Mandatory = $true)]
		[string]$Path
	)

	$fullPath = [System.IO.Path]::GetFullPath($Path)
	$pathRoot = [System.IO.Path]::GetPathRoot($fullPath)
	while( $fullPath.Length -gt $pathRoot.Length -and
		($fullPath.EndsWith([System.IO.Path]::DirectorySeparatorChar) -or
		 $fullPath.EndsWith([System.IO.Path]::AltDirectorySeparatorChar)) )
	{
		$fullPath = $fullPath.Substring(0, $fullPath.Length - 1)
	}
	return $fullPath
}

if( -not [System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform(
	[System.Runtime.InteropServices.OSPlatform]::Windows
) )
{
	throw 'このスクリプトは WPF を使用するため Windows でのみ実行できます。'
}

if( -not ('WpfImageCopy.WicCodec' -as [type]) )
{
	Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace WpfImageCopy
{
	[ComImport]
	[Guid("00000100-0000-0000-C000-000000000046")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	internal interface IEnumUnknown
	{
		[PreserveSig]
		int Next(
			uint celt,
			[MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.IUnknown, SizeParamIndex = 0)]
			[Out] object[] rgelt,
			out uint pceltFetched);

		int Skip(uint celt);
		int Reset();
		int Clone(out IEnumUnknown ppenum);
	}

	[ComImport]
	[Guid("ec5ec8a9-c395-4314-9c77-54d7a935ff70")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	internal interface IWICImagingFactory
	{
		[PreserveSig] int Slot00();
		[PreserveSig] int Slot01();
		[PreserveSig] int Slot02();
		[PreserveSig] int Slot03();
		[PreserveSig] int Slot04();
		[PreserveSig] int Slot05();
		[PreserveSig] int Slot06();
		[PreserveSig] int Slot07();
		[PreserveSig] int Slot08();
		[PreserveSig] int Slot09();
		[PreserveSig] int Slot10();
		[PreserveSig] int Slot11();
		[PreserveSig] int Slot12();
		[PreserveSig] int Slot13();
		[PreserveSig] int Slot14();
		[PreserveSig] int Slot15();
		[PreserveSig] int Slot16();
		[PreserveSig] int Slot17();
		[PreserveSig] int Slot18();
		[PreserveSig] int Slot19();

		[PreserveSig]
		int CreateComponentEnumerator(
			uint componentTypes,
			uint options,
			[MarshalAs(UnmanagedType.Interface)] out IEnumUnknown ppIEnumUnknown);
	}

	[ComImport]
	[Guid("d8cd007f-d08f-4191-9bfc-236ea7f0e4b5")]
	[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
	internal interface IWICBitmapDecoderInfo
	{
		[PreserveSig] int Slot00();
		[PreserveSig] int Slot01();
		[PreserveSig] int Slot02();
		[PreserveSig] int Slot03();
		[PreserveSig] int Slot04();
		[PreserveSig] int Slot05();
		[PreserveSig] int Slot06();
		[PreserveSig] int Slot07();
		[PreserveSig] int Slot08();
		[PreserveSig] int Slot09();
		[PreserveSig] int Slot10();
		[PreserveSig] int Slot11();
		[PreserveSig] int Slot12();
		[PreserveSig] int Slot13();

		[PreserveSig]
		int GetFileExtensions(
			uint cchFileExtensions,
			[MarshalAs(UnmanagedType.LPArray, ArraySubType = UnmanagedType.U2)]
			char[] wzFileExtensions,
			out uint pcchActual);
	}

	public static class WicCodec
	{
		public static string[] GetDecoderFileExtensions()
		{
			var factoryType = Type.GetTypeFromCLSID(
				new Guid("cacaf262-9370-4615-a13b-9f5539da4c0a")
			);
			var factoryObject = Activator.CreateInstance(factoryType);
			var factory = (IWICImagingFactory)factoryObject;
			IEnumUnknown enumerator = null;
			var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

			try
			{
				Marshal.ThrowExceptionForHR(
					factory.CreateComponentEnumerator(0x1, 0, out enumerator)
				);

				var components = new object[1];
				uint fetched;
				while (enumerator.Next(1, components, out fetched) == 0 && fetched == 1)
				{
					var component = components[0];
					try
					{
						var decoderInfo = (IWICBitmapDecoderInfo)component;
						uint required;
						Marshal.ThrowExceptionForHR(
							decoderInfo.GetFileExtensions(0, null, out required)
						);
						var characters = new char[required];
						Marshal.ThrowExceptionForHR(
							decoderInfo.GetFileExtensions(required, characters, out required)
						);

						var value = new string(characters);
						foreach (var item in value.Split(','))
						{
							var extension = item.Trim('\0', ' ', '\t', '\r', '\n', '*');
							if (extension.Length == 0)
							{
								continue;
							}
							if (extension[0] != '.')
							{
								extension = "." + extension;
							}
							extensions.Add(extension);
						}
					}
					finally
					{
						if (component != null)
						{
							Marshal.ReleaseComObject(component);
						}
					}
				}
			}
			finally
			{
				if (enumerator != null)
				{
					Marshal.ReleaseComObject(enumerator);
				}
				Marshal.ReleaseComObject(factoryObject);
			}

			var result = new List<string>(extensions);
			result.Sort(StringComparer.OrdinalIgnoreCase);
			return result.ToArray();
		}
	}
}
'@
}

try
{
	$supportedExtensions = [WpfImageCopy.WicCodec]::GetDecoderFileExtensions()
}
catch
{
	throw "WPF/WIC の画像拡張子一覧を取得できませんでした: $($_.Exception.Message)"
}

if( $ListSupportedExtensions )
{
	$supportedExtensions
	return
}

try
{
	$sourceRoot = Get-NormalizedFullPath -Path $SourceFolder
	$destinationRoot = Get-NormalizedFullPath -Path $DestinationFolder
}
catch
{
	throw "フォルダーパスを解決できません: $($_.Exception.Message)"
}

if( -not [System.IO.Directory]::Exists($sourceRoot) )
{
	throw "コピー元フォルダーが見つかりません: $sourceRoot"
}

$sourceComparisonPath = $sourceRoot
if( -not $sourceComparisonPath.EndsWith([System.IO.Path]::DirectorySeparatorChar) )
{
	$sourceComparisonPath += [System.IO.Path]::DirectorySeparatorChar
}

if( [string]::Equals(
	$sourceRoot,
	$destinationRoot,
	[System.StringComparison]::OrdinalIgnoreCase
) -or $destinationRoot.StartsWith(
	$sourceComparisonPath,
	[System.StringComparison]::OrdinalIgnoreCase
) )
{
	throw 'コピー先はコピー元と同一、またはコピー元の配下には指定できません。'
}

$enumerationErrors = @()
$files = @(
	Get-ChildItem -LiteralPath $sourceRoot -File -Recurse -Force `
		-ErrorAction SilentlyContinue -ErrorVariable enumerationErrors
)
foreach( $enumerationError in $enumerationErrors )
{
	Write-Warning "フォルダーの列挙中にエラーが発生しました: $($enumerationError.Exception.Message)"
}

$copiedCount = 0
$skippedCount = 0
$excludedCount = 0
$failedCount = 0
$processedCount = 0
$fileCount = $files.Count

foreach( $file in $files )
{
	$processedCount++
	$percentComplete = [int](($processedCount / $fileCount) * 100)
	Write-Progress -Activity '画像ファイルをコピー中' `
		-Status "フォルダー: $($file.DirectoryName)" `
		-CurrentOperation "$processedCount / ${fileCount}: $($file.Name)" `
		-PercentComplete $percentComplete

	$extension = [System.IO.Path]::GetExtension($file.Name)
	if( -not $extension -or $supportedExtensions -notcontains $extension )
	{
		$excludedCount++
		Write-Verbose "WPF/WIC の対応拡張子ではないため対象外: $($file.FullName)"
		continue
	}

	$relativePath = $file.FullName.Substring($sourceRoot.Length).TrimStart(
		[System.IO.Path]::DirectorySeparatorChar,
		[System.IO.Path]::AltDirectorySeparatorChar
	)
	$destinationPath = [System.IO.Path]::Combine($destinationRoot, $relativePath)

	if( [System.IO.File]::Exists($destinationPath) )
	{
		$skippedCount++
		Write-Verbose "コピー先に同名ファイルが存在するためスキップ: $destinationPath"
		continue
	}

	try
	{
		[System.IO.Directory]::CreateDirectory(
			[System.IO.Path]::GetDirectoryName($destinationPath)
		) | Out-Null
		[System.IO.File]::Copy($file.FullName, $destinationPath)
		$copiedCount++
	}
	catch
	{
		$failedCount++
		Write-Warning "コピーに失敗しました: $($file.FullName) -> $destinationPath ($($_.Exception.Message))"
	}
}

Write-Progress -Activity '画像ファイルをコピー中' -Completed

[pscustomobject]@{
	SourceFolder = $sourceRoot
	DestinationFolder = $destinationRoot
	Copied = $copiedCount
	Skipped = $skippedCount
	Excluded = $excludedCount
	Failed = $failedCount
}
