#Requires -Version 7.6
param([Parameter(Mandatory)][string]$NativeLibrary)

$ErrorActionPreference = 'Stop'
$timing = Get-Content -Raw -LiteralPath "$PSScriptRoot/NativeTiming.cs"
Add-Type -TypeDefinition $timing -CompilerOptions '/unsafe','/nullable:enable'
[NativeTiming]::Check($NativeLibrary)
