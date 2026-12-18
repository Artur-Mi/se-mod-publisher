# Steamworks binaries

From the Steamworks.NET **2025.165.0** standalone release
(https://github.com/rlabrecque/Steamworks.NET/releases/tag/2025.165.0), unchanged:

- `linux-x64/`: `Steamworks.NET.dll` (OSX-Linux-x64 build) + `libsteam_api.so`
- `win-x64/`: `Steamworks.NET.dll` (Windows-x64 build) + `steam_api64.dll`

Steamworks.NET is MIT (`LICENSE-Steamworks.NET.txt`); `libsteam_api.so` / `steam_api64.dll` are Valve's
redistributables from the Steamworks SDK. Both pairs speak `STEAMUGC_INTERFACE_VERSION021`.
The project file picks the pair for the OS / runtime identifier being built.
