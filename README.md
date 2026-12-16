# ets2-phone-pedals

Turn a phone browser into gas and brake pedals for Euro Truck Simulator 2 over local Wi-Fi, so you can steer with your mouse and control throttle/braking smoothly on your phone.

It creates a virtual Xbox 360 controller on Windows using ViGEmBus and maps the pedals to `RT` (gas) and `LT` (brake).

## Setup

1. Install the [ViGEmBus driver](https://github.com/nefarius/ViGEmBus/releases/latest).
2. Download `PhonePedals.exe` from [Releases](https://github.com/SuruSpot/ets2-phone-pedals/releases).
3. Run `PhonePedals.exe`. On the first launch it will ask for admin permission to allow port `27770` through Windows Firewall / HTTP.sys.
4. Open the `http://<your-pc-ip>:27770/` link printed in the terminal on your phone (both devices need to be on the same Wi-Fi).

Slide up on the pedals for analog control, or switch to `Tap 100%` at the top if you just want on/off buttons. Pedals reset to 0 automatically if you close the page or Wi-Fi drops.

## Using mouse steering + phone pedals in ETS2

ETS2 greys out extra controller slots in the Controls menu if you pick `Keyboard + Mouse Steering`. To use both at the same time:

1. In ETS2 **Options -> Controls**, select `Keyboard + XInput Gamepad 1`.
2. Bind **Acceleration axis** to `RT` and **Brake axis** to `LT` using your phone, and unassign **Steering axis** (`N / A`).
3. Close ETS2 so it saves `controls.sii`.
4. Open `Documents\Euro Truck Simulator 2\steam_profiles\<profile>\controls.sii` (or `profiles\...`) and change:
   ```
   constant c_mousesteer 1.000000
   constant c_relatsteer 0.000000
   ```
5. Launch ETS2 again. Both mouse steering and the phone pedals will work together (just avoid changing the top Input Type dropdown in Controls or ETS2 will reset `c_mousesteer`).

## Building from source

If you don't have the .NET SDK installed, `build.ps1` uses the built-in Windows C# compiler (`csc.exe`):

```powershell
.\build.ps1
```

Or with the .NET 8 SDK:

```powershell
dotnet build -c Release
```

## License

MIT
