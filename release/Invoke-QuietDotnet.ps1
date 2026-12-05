#Requires -Version 7.0
# Invoke this script in its own pwsh process; it sets a process-wide Windows flag.
[CmdletBinding(PositionalBinding = $false)]
param(
    [string] $EncodedArguments,
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]] $DotnetArguments
)

$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $false
if (!$IsWindows) { throw 'Invoke-QuietDotnet.ps1 requires Windows.' }
if ($EncodedArguments) {
    # Pass MSBuild switches as data so pwsh -File keeps their colons and spaces.
    $json = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($EncodedArguments))
    $DotnetArguments = [string[]] (ConvertFrom-Json -InputObject $json -NoEnumerate)
}

Add-Type -TypeDefinition @'
using System.Runtime.InteropServices;
public static class Contour4DotnetErrorMode {
    [DllImport("kernel32.dll")]
    public static extern uint SetErrorMode(uint mode);
    [DllImport("kernel32.dll")]
    public static extern uint GetErrorMode();
}
'@

$originalMode = [Contour4DotnetErrorMode]::GetErrorMode()
try {
    # Children inherit this flag; other existing processes and OS settings are unchanged.
    [void] [Contour4DotnetErrorMode]::SetErrorMode($originalMode -bor 0x0002)
    & dotnet @DotnetArguments
    $result = $LASTEXITCODE
} finally {
    [void] [Contour4DotnetErrorMode]::SetErrorMode($originalMode)
}
exit $result
