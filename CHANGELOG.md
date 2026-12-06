# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.0.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.2.4] - 2026-12-06

### Fixed
- Avoid spurious `Stopped` transitions and repeated warning balloons when physical RAM is below threshold (`Normal` idle state) while system commit fluctuates around 90%.
- Add a 5-percentage-point hysteresis band (`CommitStopPercent - 5%`) and continuous clock tracking to `PressurePolicy.SampleWithCommit` so high-commit stops do not oscillate between `Stopped` and `Recovering`.
- Debounce tray stop-warning balloons per pressure episode (resetting only after returning to `Normal` or pausing monitoring) and localize common stop reasons in the status dialog.

## [1.2.3] - 2026-09-11

### Fixed
- Protect OneDrive and critical Windows processes from automatic working-set trimming.
- Stop automatic global standby-list purges that can increase paging and sync churn.
- Treat ineffective or negative memory reclamation as a failed action and back off before retrying.
- Keep the runtime target at .NET Framework 4.8; the newer SDK is build-time only.

## [1.2.2] - 2026-08-07

### Changed
- **UI Notifications Overhaul**: Completely removed legacy Windows System Balloon Tips (which are frequently suppressed by Windows Focus Assist/Notification settings). Replaced all notifications with guaranteed **TopMost MessageBox** dialogs.
- **Focus Mode Enhancement**: The Focus Mode completion dialog now explicitly extracts and displays the target foreground application's name and PID to provide clear visual confirmation of the protected process.
- **Silent Background Operation**: The WMI automatic background memory release now operates in completely silent mode (log only) to prevent interruptive popups during gaming or full-screen activities.

## [1.2.1] - 2026-08-06

### Added
- **Intelligent Dynamic Layout**: UI now features intelligent dynamic layout scaling that automatically calculates and adapts its dimensions based on system font size and localized string lengths.

## [1.2.0] - 2026-08-06

### Added
- **Native C# (.NET Framework 4.8 WinForms) Implementation**: Complete application rewrite from PowerShell to native C# for native Windows 10/11 compatibility with zero extra runtime requirements.
- **Dynamic Responsive Auto-Layout**: Full WinForms `TableLayoutPanel` & `SystemFonts` DPI scaling integration for all dialogs (zero hardcoded coordinates).
- **CLI Language Override**: Added `--en` command line flag to force English UI rendering.
- **NSIS Installer**: Standard installer package (`WinMemoryOpt-Setup-1.2.0.exe`) replacing PowerShell installation scripts.
- **Traditional Chinese Winget Manifest**: Added `zh-TW` locale manifest (`Optico.WinMemoryOpt.locale.zh-TW.yaml`).

### Security & Performance Fixes
- **Kernel Token & Process Handle Leak Fix**: Added explicit `CloseHandle` for `OpenProcessToken` and `Dispose()` for all native `Process` objects to prevent kernel handle leaks during memory optimization cycles. Fixed additional `Process.GetCurrentProcess()` handle leaks.
- **Race Condition Safety**: Refactored process aggregation logic (`GetHeavyProcesses`) to gracefully handle `InvalidOperationException` scenarios occurring when target processes terminate unexpectedly during optimization scans.
- **Math Boundary Condition Checks**: Added robust `0` value division checks in memory utilization calculations and virtual memory tracking to prevent divide-by-zero crashes.
- **NotifyIcon GDI Handle Preservation**: Fixed GDI handle lifecycle management in dynamic icon rendering to prevent tray icon invalidation.
- **Performance & Footprint**: Improved startup performance and reduced memory footprint (~40MB RAM usage).

### Retained
- **Full Feature Preservation**: Retained and optimized all v1.1.0 core functionality (multi-mode memory optimization, Focus Mode with 5s countdown, dynamic tray icon, targeted trimmer, and event log threshold recommendations).

## [1.1.0] - 2026-07-06

### Added
- **Smart Decision Engine**: Replaced the previous basic trigger with a sophisticated `DecisionEngine` that runs safely within the UI thread to bypass WMI event blocking.
- **Per-Process API Selection**: Implemented a `BadAppsDB` list. Known memory hogs (Chrome, Edge, VS Code, Discord, Teams) are aggressively suppressed, while standard apps receive gentle trimming.
- **Universal Foreground Protection**: The engine now actively detects and skips the foreground application using `GetForegroundProcessId()`, guaranteeing zero stutter during active use.
- **Dynamic Defense Posture**: The system now dynamically shifts between `Standard`, `Guarded`, and `Aggressive` postures based on historical crash counts from Windows Event Logs.
- **Decision Audit Trail**: The log file now provides structured reasoning for every action (e.g., `Action -> Suppressing: chrome.exe | Rule: Matched BadAppsDB`).
- **Health Gate**: Added a hard 60% memory usage gate inside the decision logic to completely eliminate edge-case oscillation and event storms.

### Fixed
- **Critical Blocking Bug**: Fixed an issue where the WMI `__InstanceModificationEvent` was successfully detecting memory spikes but the action block was permanently suspended by the `[System.Windows.Forms.Application]::Run()` UI loop. The trigger mechanism now uses the synchronous UI timer.

## [1.0.0] - 2026-07-04

### Added
- **Focus Mode**: A one-click mode that forces background applications into a low-resource state. Includes a 5-second delayed activation to allow users to switch to their target foreground application.
- **EcoQoS Integration**: Implemented Windows 11 EcoQoS API (`SetProcessInformation` with `PROCESS_POWER_THROTTLING_STATE`) to place background apps in Efficiency Mode.
- **Targeted Trimmer**: A UI feature displaying the top 5 memory-consuming processes, allowing users to manually trim specific applications.
- **WMI Event Subscription**: Replaced CPU-intensive polling with a lightweight WMI Event Subscription mechanism to monitor available memory.
- **Log-Based Recommendation**: Automatic analysis of Windows Event Logs (Event ID 2004) to recommend an optimal memory optimization threshold.
- **Native Executable Wrapper**: Dynamic compilation of `WinMemoryOpt.exe` using `csc.exe` to provide a seamless, console-free launch experience.
- **Zero-UAC Installation**: Integrated Task Scheduler into the `Install.ps1` script to allow the tool to run silently in the background with administrative privileges without UAC prompts.
- **Dynamic System Tray Icon**: The tray icon now changes color (Green/Orange/Red) dynamically based on the current memory availability state.
- **Automated Setup**: Added `Install.ps1` and `Uninstall.ps1` for easy lifecycle management.
- **CI/CD Pipeline**: GitHub Actions for script analysis and automated release packaging.
- **Localization**: Added Traditional Chinese documentation (`README.zh-TW.md`).
- **Community Health**: Added `CONTRIBUTING.md` and Issue templates.

### Changed
- **Encoding Standards**: All PowerShell scripts explicitly set to UTF-8 BOM encoding to ensure full compatibility with Windows PowerShell 5.1 and multi-language environments.
- **Security Enhancements**: Scheduled task path wrappers now use double quotes to prevent path injection vulnerabilities.

### Fixed
- Fixed an issue where the `ProcessInformationClass` enum value for EcoQoS was incorrectly set to `11` instead of `4`.
- Fixed variable scoping issues (`$this` vs `$sender`) in PowerShell Event Handlers for the system tray.
- Fixed an application crash caused by attempting to overwrite the read-only `$PID` variable during process iteration.
- Fixed WMI Trigger printing Job output to the console during startup.
- Fixed `System.Windows.Forms.Application::Run()` hanging behavior in `TrayApp.ps1` by removing the hidden Form wrapper.
