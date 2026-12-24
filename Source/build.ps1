param(
    [string]$OutputName = 'GT7GarageStudio.exe',
    [switch]$SelfTest
)
$ErrorActionPreference = 'Stop'
$studioFolder = Split-Path -Parent $MyInvocation.MyCommand.Path
$studioCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
# The compiler host may be 32-bit; /platform:x64 below still produces only
# 64-bit tools. This also avoids the incomplete SkipVerification metadata
# exposed by some Framework64 reference sets when compiling unsafe sources.
if (!(Test-Path -LiteralPath $studioCompiler)) {
    $studioCompiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
}
if ([IO.Path]::GetFileName($OutputName) -ne $OutputName -or [IO.Path]::GetExtension($OutputName) -ne '.exe') { throw 'OutputName must be an exe filename in the studio folder' }
$studioOutput = Join-Path (Split-Path -Parent $studioFolder) $OutputName
$studioSources = @('Backend.cs','LightCapabilities.cs','AeroPoseReader.cs','AeroController.cs','AeroPanel.cs','HudVisibilityController.cs','HudPanel.cs','HudShortcutHook.cs','StudioShortcutHook.cs','LightingShortcuts.cs','ActivationPanel.cs','ShortcutOverlay.cs','OverlayPresentationPolicy.cs','StudioSession.cs','ShotTimingController.cs','CameraController.cs','GarageLayout.cs','Math.cs','PadLease.cs','ControllerInput.cs','DualSenseInput.cs','KeyRepeat.cs','AdjustmentShortcuts.cs','StudioUpdate.cs','UpdatePanel.cs','StudioControls.cs','CompactLayout.cs','SafeMainForm.cs','CameraPanel.cs','ShotTimingPanel.cs','Program.cs') | ForEach-Object { Join-Path $studioFolder $_ }
& $studioCompiler /nologo /target:winexe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/resource:$(Split-Path -Parent $studioFolder)\validated-features.json,validated-features.json" "/win32icon:$studioFolder\Garage.ico" "/out:$studioOutput" @studioSources
if ($LASTEXITCODE -ne 0) { throw 'GUI build failed' }
if ($SelfTest) {
    $studioTestFolder = Join-Path $studioFolder 'test-results'
    New-Item -ItemType Directory -Path $studioTestFolder -Force | Out-Null
    $studioUpdateTest = Join-Path $studioTestFolder 'UpdateRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioUpdateTest" "$studioFolder\StudioUpdate.cs" "$studioFolder\UpdateRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Update test build failed' }
    & $studioUpdateTest
    if ($LASTEXITCODE -ne 0) { throw 'Update tests failed' }
    $studioNativeTest = Join-Path $studioTestFolder 'GarageStubSelfTest.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 "/out:$studioNativeTest" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\GarageStubSelfTest.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Camera self-test build failed' }
    & $studioNativeTest
    if ($LASTEXITCODE -ne 0) { throw 'Camera self-test failed' }
    $studioIntegrationTest = Join-Path $studioTestFolder 'IntegrationRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioIntegrationTest" "$studioFolder\Backend.cs" "$studioFolder\HudVisibilityController.cs" "$studioFolder\StudioSession.cs" "$studioFolder\ShotTimingController.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\IntegrationRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Integration test build failed' }
    & $studioIntegrationTest
    if ($LASTEXITCODE -ne 0) { throw 'Integration tests failed' }
    $studioUiTest = Join-Path $studioTestFolder 'UiRegression.exe'
    & $studioCompiler /nologo /target:exe /main:UiRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$studioUiTest" @studioSources "$studioFolder\UiRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'UI test build failed' }
    & $studioUiTest
    if ($LASTEXITCODE -ne 0) { throw 'UI tests failed' }
    $studioShotTest = Join-Path $studioTestFolder 'ShotTimingRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioShotTest" "$studioFolder\Backend.cs" "$studioFolder\HudVisibilityController.cs" "$studioFolder\StudioSession.cs" "$studioFolder\ShotTimingController.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\ShotTimingRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Shot timing test build failed' }
    & $studioShotTest
    if ($LASTEXITCODE -ne 0) { throw 'Shot timing tests failed' }
    $studioControllerTest = Join-Path $studioTestFolder 'ControllerInputRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /optimize+ /langversion:5 /codepage:65001 "/out:$studioControllerTest" "$studioFolder\ControllerInput.cs" "$studioFolder\DualSenseInput.cs" "$studioFolder\ControllerInputRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Controller test build failed' }
    & $studioControllerTest
    if ($LASTEXITCODE -ne 0) { throw 'Controller tests failed' }
    $studioIdentityTest = Join-Path $studioTestFolder 'BinaryIdentityRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 "/out:$studioIdentityTest" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\BinaryIdentityRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Binary identity test build failed' }
    & $studioIdentityTest
    if ($LASTEXITCODE -ne 0) { throw 'Binary identity tests failed' }
    $studioKeyboardTest = Join-Path $studioTestFolder 'KeyboardShortcutRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /optimize+ /langversion:5 /codepage:65001 "/out:$studioKeyboardTest" "$studioFolder\KeyRepeat.cs" "$studioFolder\KeyboardShortcutRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Keyboard shortcut test build failed' }
    & $studioKeyboardTest
    if ($LASTEXITCODE -ne 0) { throw 'Keyboard shortcut tests failed' }
    $studioCapabilityTest = Join-Path $studioTestFolder 'LightCapabilityRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioCapabilityTest" "$studioFolder\Backend.cs" "$studioFolder\LightCapabilities.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\LightCapabilityRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Light capability test build failed' }
    & $studioCapabilityTest
    if ($LASTEXITCODE -ne 0) { throw 'Light capability tests failed' }
    $studioOverlayTest = Join-Path $studioTestFolder 'ShortcutOverlayRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll "/out:$studioOverlayTest" "$studioFolder\ShortcutOverlay.cs" "$studioFolder\ShortcutOverlayRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Shortcut overlay test build failed' }
    & $studioOverlayTest
    if ($LASTEXITCODE -ne 0) { throw 'Shortcut overlay tests failed' }
    $studioHudTest = Join-Path $studioTestFolder 'HudVisibilityRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioHudTest" "$studioFolder\Backend.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\HudVisibilityController.cs" "$studioFolder\HudVisibilityRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'HUD visibility test build failed' }
    & $studioHudTest
    if ($LASTEXITCODE -ne 0) { throw 'HUD visibility tests failed' }
    $studioPolicyTest = Join-Path $studioTestFolder 'OverlayPresentationPolicyRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /optimize+ /langversion:5 /codepage:65001 "/out:$studioPolicyTest" "$studioFolder\OverlayPresentationPolicy.cs" "$studioFolder\OverlayPresentationPolicyRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Overlay presentation policy test build failed' }
    & $studioPolicyTest
    if ($LASTEXITCODE -ne 0) { throw 'Overlay presentation policy tests failed' }
    $studioHudHookTest = Join-Path $studioTestFolder 'HudShortcutHookRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /optimize+ /langversion:5 /codepage:65001 "/out:$studioHudHookTest" "$studioFolder\HudShortcutHook.cs" "$studioFolder\HudShortcutHookRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'HUD shortcut hook test build failed' }
    & $studioHudHookTest
    if ($LASTEXITCODE -ne 0) { throw 'HUD shortcut hook tests failed' }
    $studioExitTest = Join-Path $studioTestFolder 'ProcessExitRegression.exe'
    & $studioCompiler /nologo /target:exe /main:ProcessExitRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$studioExitTest" @studioSources "$studioFolder\ProcessExitRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Process exit test build failed' }
    & $studioExitTest
    if ($LASTEXITCODE -ne 0) { throw 'Process exit tests failed' }
    $studioShortcutTest = Join-Path $studioTestFolder 'StudioShortcutHookRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /optimize+ /langversion:5 /codepage:65001 "/out:$studioShortcutTest" "$studioFolder\StudioShortcutHook.cs" "$studioFolder\StudioShortcutHookRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Studio shortcut test build failed' }
    & $studioShortcutTest
    if ($LASTEXITCODE -ne 0) { throw 'Studio shortcut tests failed' }
    $studioLampCycleTest = Join-Path $studioTestFolder 'LightingShortcutsRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioLampCycleTest" "$studioFolder\Backend.cs" "$studioFolder\LightCapabilities.cs" "$studioFolder\LightingShortcuts.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\LightingShortcutsRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Lighting cycle test build failed' }
    & $studioLampCycleTest
    if ($LASTEXITCODE -ne 0) { throw 'Lighting cycle tests failed' }
    $studioPresenceTest = Join-Path $studioTestFolder 'GaragePresenceRegression.exe'
    & $studioCompiler /nologo /target:exe /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioPresenceTest" "$studioFolder\Backend.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\GaragePresenceRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Garage presence test build failed' }
    & $studioPresenceTest
    if ($LASTEXITCODE -ne 0) { throw 'Garage presence tests failed' }
    $studioActivationTest = Join-Path $studioTestFolder 'ActivationLifecycleRegression.exe'
    & $studioCompiler /nologo /target:exe /main:ActivationLifecycleRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$studioActivationTest" @studioSources "$studioFolder\UiRegression.cs" "$studioFolder\ActivationLifecycleRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Activation lifecycle test build failed' }
    & $studioActivationTest
    if ($LASTEXITCODE -ne 0) { throw 'Activation lifecycle tests failed' }
    $studioRecoveryTest = Join-Path $studioTestFolder 'SessionRecoveryRegression.exe'
    & $studioCompiler /nologo /target:exe /main:SessionRecoveryRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$studioRecoveryTest" @studioSources "$studioFolder\UiRegression.cs" "$studioFolder\SessionRecoveryRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Session recovery test build failed' }
    & $studioRecoveryTest
    if ($LASTEXITCODE -ne 0) { throw 'Session recovery tests failed' }
    $studioAeroCapabilityTest = Join-Path $studioTestFolder 'AeroCapabilityRegression.exe'
    & $studioCompiler /nologo /target:exe /main:AeroCapabilityRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioAeroCapabilityTest" "$studioFolder\Backend.cs" "$studioFolder\LightCapabilities.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\LightCapabilityRegression.cs" "$studioFolder\AeroCapabilityRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Aero capability test build failed' }
    & $studioAeroCapabilityTest
    if ($LASTEXITCODE -ne 0) { throw 'Aero capability tests failed' }
    $studioAeroUiTest = Join-Path $studioTestFolder 'AeroUiRegression.exe'
    & $studioCompiler /nologo /target:exe /main:AeroUiRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$studioAeroUiTest" @studioSources "$studioFolder\UiRegression.cs" "$studioFolder\ProcessExitRegression.cs" "$studioFolder\AeroUiRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Aero UI test build failed' }
    & $studioAeroUiTest
    if ($LASTEXITCODE -ne 0) { throw 'Aero UI tests failed' }
    $studioAeroControlTest = Join-Path $studioTestFolder 'AeroControlRegression.exe'
    & $studioCompiler /nologo /target:exe /main:AeroControlRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$studioAeroControlTest" @studioSources "$studioFolder\UiRegression.cs" "$studioFolder\AeroControlRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Aero control test build failed' }
    & $studioAeroControlTest
    if ($LASTEXITCODE -ne 0) { throw 'Aero control tests failed' }

    $studioAeroPoseTest = Join-Path $studioTestFolder 'AeroPoseReaderRegression.exe'
    & $studioCompiler /nologo /target:exe /main:AeroPoseReaderRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Web.Extensions.dll "/out:$studioAeroPoseTest" "$studioFolder\Backend.cs" "$studioFolder\LightCapabilities.cs" "$studioFolder\CameraController.cs" "$studioFolder\GarageLayout.cs" "$studioFolder\Math.cs" "$studioFolder\LightCapabilityRegression.cs" "$studioFolder\AeroPoseReader.cs" "$studioFolder\AeroPoseReaderRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Aero pose reader test build failed' }
    & $studioAeroPoseTest
    if ($LASTEXITCODE -ne 0) { throw 'Aero pose reader tests failed' }

    $studioAeroAnimationTest = Join-Path $studioTestFolder 'AeroAnimationRegression.exe'
    & $studioCompiler /nologo /target:exe /main:AeroAnimationRegression /platform:x64 /unsafe+ /optimize+ /langversion:5 /codepage:65001 /reference:System.Drawing.dll /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$studioAeroAnimationTest" @studioSources "$studioFolder\UiRegression.cs" "$studioFolder\AeroControlRegression.cs" "$studioFolder\AeroAnimationRegression.cs"
    if ($LASTEXITCODE -ne 0) { throw 'Aero animation test build failed' }
    & $studioAeroAnimationTest
    if ($LASTEXITCODE -ne 0) { throw 'Aero animation tests failed' }



}
Get-Item -LiteralPath $studioOutput
