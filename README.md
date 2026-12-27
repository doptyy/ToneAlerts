# Tone Alerts (SimHub Plugin)

Slightly janky and vibecoded plugin for SimHub that focuses mostly on giving audio cues for most optimal shifts, with some additional functions for beeping-out telemetry data. Plugin was made for my own use and I'm sharing it for the community, there will be some errors/bugs/poor coding issues that will be fixed asap.


Backed by data from [Lovely-Sim-Racing/lovely-car-data](https://github.com/Lovely-Sim-Racing/lovely-car-data)



## Installation

1. Download the latest `ToneAlerts-X.X.X.zip` from the [Releases](https://github.com/doptyy/ToneAlerts/releases) page.
2. Close **SimHub**.
3. Extract both DLL files into your SimHub installation folder (typically `C:\Program Files\SimHub` on 64-bit SimHub or `C:\Program Files (x86)\SimHub` on older installs):
   - `ToneAlerts.Plugin.dll`
   - `ToneAlerts.Core.dll`
4. Start **SimHub**, open **Settings → Plugins**, and enable **Tone Alerts** (optionally enable **Show in left main menu** under **Add/remove features**).
5. Open **Tone Alerts**, go to **Data Source**, and click **Sync All iRacing Cars** (optional — missing cars are also fetched automatically when you enter a session).

### Auto-Learning Gear Ratios
1. Enable **Auto-learn missing gear ratios while driving on track** in the **Car** tab.
2. Exit pit lane in a practice/test session and accelerate or cruise smoothly through each gear for **~1 second per gear** without wheelspin, braking, or clutch slip.
3. Each gear locks in automatically and saves when you stop in the pit box or exit the car (existing ratios are never overwritten; use **Clear Ratios** if you switch gear stacks).

## Compatibility
Plugin has been tested in licensed version of SimHub with 60Hz polling enabled, default 5Hz polling might not be sufficient.

Currently only iRacing is supported, there are plans on expanding it to other sim titles.


## Credits & License

- Car RPM profiles provided by [Lovely-Sim-Racing/lovely-car-data](https://github.com/Lovely-Sim-Racing/lovely-car-data).
- Built for [SimHub](https://www.simhubdash.com/).
- Licensed under the **[GNU General Public License v3.0](LICENSE)** (GPL-3.0). You are free to use, study, modify, and reuse parts of this project, provided that any distributed derivative work is also released as open source under the GPL-3.0 license.
