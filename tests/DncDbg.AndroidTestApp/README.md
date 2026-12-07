# Plain Android debugger fixture (.NET 12)

A minimal `net12.0-android` CoreCLR app for the independent mobile debugger
proofs. It has no MAUI, DevFlow or UI broker dependency, so it builds with only
the Android workload, for example the one in a local dotnet/android build.

The Debug build embeds the RID-specific target agent, the debugger-only fixture
control channel and `dncdbg-agent.json`, then seals the APK and writes
`dncdbg-package.json`. Only `android-arm64` and `android-x64` are supported.
The breakpoint line is marked `// MOBILE_BREAKPOINT:` in `MainActivity.cs`; the
proof expects the same 1/42/43 values as the MAUI fixture.

## Build

`global.json` pins SDK `12.0.100-alpha.1.26606.107`. Requirements: Java 21+,
an Android SDK with build-tools 37.0.0, Python, and an NDK. The default NDK is
`$ANDROID_HOME/ndk/29.0.14206865`; set `ANDROID_NDK_HOME` to use another one
(NDK 28.2.13676358 is verified).

```sh
cd tests/DncDbg.AndroidTestApp
dotnet build -c Debug -r android-arm64 \
  -p:AndroidSdkDirectory="$ANDROID_HOME" -p:JavaSdkDirectory="$JAVA_HOME"
```

To use a local dotnet/android build instead of an installed SDK, run the same
command through that checkout's `dotnet-local.sh` (or `dotnet-local.cmd`). The
sealing tool targets .NET 10 with `RollForward=Major` in its runtime configuration.
The seal command opts into preview runtimes with
`DOTNET_ROLL_FORWARD_TO_PRERELEASE=1`, so an SDK that contains only the .NET 12
preview runtime is enough.

Run the proofs with `tests/DncDbg.MobileTests/run_direct.py --fixture android`;
see [the mobile README](../DncDbg.MobileTests/README.md#physicalexisting-android-device-proof-plain-android-fixture).
