# ApexTrace

**Telemetry and 3D lap replay for Le Mans Ultimate** · [简体中文](README.zh-CN.md)

[![Release](https://img.shields.io/github/v/release/luoluoduo218-png/ApexTrace?display_name=tag)](https://github.com/luoluoduo218-png/ApexTrace/releases/latest)
[![Windows x64](https://img.shields.io/badge/Windows-x64-1674D1)](https://github.com/luoluoduo218-png/ApexTrace/releases/latest)
[![License](https://img.shields.io/badge/license-MIT-24946B)](LICENSE)

Replay two laps on the same road, find where the gap opened and follow the brake, throttle and steering traces through that corner. ApexTrace runs locally on Windows and reads LMU telemetry without changing the game.

**[Download v0.8.0 for Windows x64](https://github.com/luoluoduo218-png/ApexTrace/releases/download/v0.8.0/ApexTrace-v0.8.0-win-x64.zip)** · [Release notes and checksums](https://github.com/luoluoduo218-png/ApexTrace/releases/tag/v0.8.0) · [Source ZIP](https://github.com/luoluoduo218-png/ApexTrace/releases/download/v0.8.0/ApexTrace-v0.8.0-source.zip)

![Two laps at Spa in 3D chase view with separate speed, gear and pedal readouts](docs/images/3d-comparison.png)

**Blue is the current lap. Orange is the reference.** Choose **Distance** to compare lines and inputs at the same point on track, or **Time** to watch the gap grow. The cars can pass through one another. Drag to orbit, right-drag to pan and scroll to zoom. Click the view and press **F** or **R** to follow a car. Double-click to reset the camera.

## First session

1. Extract the Windows ZIP and launch **ApexTrace.exe**. The portable build includes its runtime. It is unsigned, so Windows may show a publisher warning.
2. Check the LMU installation folder in **Settings**. For live recording, enable **Plugins** in LMU and enter a drivable session.
3. In **Live capture**, start recording. Complete a few clean laps, end the recording and save it to **Sessions**.
4. Open **Compare laps** to review two timed laps. Saved `.apextrace` sessions work with LMU closed. You can also import supported native DuckDB recordings from `UserData\Telemetry`.

## Follow a time loss through a corner

In this Spa example, lap 16 finishes **0.952 s** behind lap 7. Sector 2 is quicker, but sector 3 costs **0.856 s**. Select a corner to see how much time changed on entry, mid-corner and exit. The replay and traces move together. Positive deltas mean the current lap took longer.

![Spa comparison with sector splits, a selected corner and synchronized speed and pedal traces](docs/images/lap-comparison.png)

| Review the session | Practice one corner |
| --- | --- |
| [![Lap overview with valid laps and fragments](docs/images/multi-lap-overview.png)](docs/images/multi-lap-overview.png) | [![Corner drill with a loop and a throttle comparison](docs/images/driving-coach.png)](docs/images/driving-coach.png) |
| Separate timed laps from pit laps and fragments. Check the spread before picking a reference. | Loop a section at half speed. Check the suggested action against the traces. Estimated target lines are labeled separately from driven laps. |

## See the road under the car

ApexTrace reconstructs a road from recorded positions and track-relative data. Saving compatible sessions can fill gaps in the same layout. The road profile shows elevation, grade, banking and coverage. Missing observations and estimated edges remain distinguishable. You can optionally add CSV boundaries or an OBJ surface you have permission to use.

| Replay at Daytona | Banking and elevation |
| --- | --- |
| [![Daytona replay with a synchronized dashboard and event timeline](docs/images/lap-replay.png)](docs/images/lap-replay.png) | [![Daytona road profile showing banking and coverage](docs/images/road-profile.png)](docs/images/road-profile.png) |

## Separate driving changes from setup changes

**Pit history** splits runs at pit visits, garage resets and interruptions. Where continuous samples support it, the app reports time in the lane, stopped time and fuel added. A garage visit alone cannot establish which settings changed.

**Setup advice** screens comparable laps and explains exclusions. Confirm the adjustable controls and their available directions for this car. Tyre pressure tests also require a known target. With too little evidence the app keeps the observations visible and defers the adjustment. To test one change, lock at least three comparable laps as A and select B from another session in the same car and layout.

[![Setup screening with two comparable laps out of seven and a recommendation to collect more evidence](docs/images/setup-advice.png)](docs/images/setup-advice.png)

## Local data and development

- Live capture reads `LMU_Data`. ApexTrace does not inject into LMU, write settings back to the car or decrypt protected game archives.
- Sessions and recovery checkpoints live under `%LOCALAPPDATA%\ApexTrace\Sessions` and `%LOCALAPPDATA%\ApexTrace\Temp`. Check exports for personal information before sharing.
- The UI supports English, Simplified Chinese and German. See the [language pack guide](docs/LANGUAGE_PACKS.md) and [Chinese product tour](README.zh-CN.md).

Build on Windows x64 with PowerShell 7. The bootstrap script installs the pinned .NET 10 SDK locally if needed.

```powershell
git clone https://github.com/luoluoduo218-png/ApexTrace.git
cd ApexTrace
.\scripts\test.ps1
.\scripts\publish.ps1 -VerifyUI
```

The publish script produces `ApexTrace-完整版\ApexTrace.exe` and `ApexTrace-完整版.zip` in the project root. For a development preview, run [ApexTrace-预览.cmd](ApexTrace-预览.cmd). Private test recordings are optional and excluded from source archives. See [verification notes](docs/VERIFICATION.md).

Issues and contributions are welcome. Please keep personal recordings, credentials and protected game files out of public reports.

[MIT License](LICENSE) · [Third-party notices](THIRD_PARTY_NOTICES.md)

ApexTrace is an independent community project. It has no affiliation with Studio 397, Motorsport Games, the FIA World Endurance Championship or Le Mans Ultimate. All trademarks belong to their respective owners.
