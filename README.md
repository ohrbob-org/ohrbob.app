# Ohrbob App

The cross-platform desktop (Linux, Windows, Mac) & mobile (iOS, Android) player client for **[Ohrbob](https://ohrbob.org)**, built with **Avalonia UI** and **CommunityToolkit.Mvvm**.

Ohrbob is your free and open-source radio station manager. With ohrbob you build your own radio stations and listen to them anywhere. 

![The Ohrbob player showing a station playing](android-screenshots/player.png)

## Features
- **Easy Setup**: You setup the Player with your ohrbob.org with a single click
- **Theme**: The player automatically adjust according to your system theme (dark and light mode are available)
- **Responsive**: The player window can work in tiny window in portrait mode or take full landscape mode size on your desktop
- **Persistent Sync**: The player is syncing your playback state so you can continue to listen anywhere exactly where you were
- **Media API**: On mobile and desktop the player registers correctly as a media player so you see and can control it via lock screens (eg. android) and notifications (eg. gnome)
- **Android Auto**: Browse your stations and control playback from a connected car head unit

## Screenshots

<p align="center">
  <img src="android-screenshots/stations.png" alt="The station grid" width="49%" />
  <img src="android-screenshots/connect.png" alt="The connect screen" width="49%" />
</p>
<p align="center">
  <img src="android-screenshots/stations_light_portrait.png" alt="Stations in light mode" width="30%" />
  <img src="android-screenshots/player_light_portrait.png" alt="Now playing in light mode" width="30%" />
  <img src="android-screenshots/playlist_light_portrait.png" alt="The playlist in light mode" width="30%" />
</p>

---

This is still really early and a lot of features are missing - but the basic functionality is there and I want to test how to deploy this to flatpak. 

## Disclosure Note on Generative AI

The boilerplate code for this setup and some of its features have been written by generative AI. 

Models used: DeepSeek v4.1 Flash via OpenCode CLI

## Install

Grab the latest build from the [releases page](https://github.com/ohrbob-org/ohrbob.app/releases/latest).

### Linux

Download `Ohrbob-<version>-x86_64.AppImage`, make it executable and run it:

```bash
chmod +x Ohrbob-*-x86_64.AppImage
./Ohrbob-*-x86_64.AppImage
```

The AppImage needs FUSE 2. On distributions without `libfuse2`, run it with `--appimage-extract-and-run` instead.

### Windows

Download `OhrbobSetup-<version>.exe` and run it. Windows SmartScreen may warn about an unknown publisher — choose **More info** → **Run anyway**.

### Android

Download `Ohrbob-<version>.apk` on your device and open it. Android will ask you to allow installs from this source; allow it and continue.

The APK is signed with the Android debug key, so it is meant for sideloading rather than the Play Store, and Android may warn about the developer.

## Self-Hosting

The player can easily connect to your self-hosted ohrbob instance. You want to self-host ohrbob.server? You need to go here: https://github.com/ohrbob-org/ohrbob.server

## Building it yourself

### Prerequisites
- .NET 10.0 SDK

### Launch the Application
To launch the app directly from your terminal, run:

```bash
dotnet run --project Ohrbob.App/Ohrbob.App.csproj
```

### Run Tests
To run the full test suite (including unit tests and headless UI E2E tests):

```bash
dotnet test Ohrbob.App.Tests/Ohrbob.App.Tests.csproj
```

### Build the macOS app

`scripts/build-macos-app.sh` publishes a self-contained bundle to `dist/Ohrbob.app`:

```bash
./scripts/build-macos-app.sh             # Universal (Apple Silicon + Intel)
./scripts/build-macos-app.sh osx-arm64   # Apple Silicon only
./scripts/build-macos-app.sh osx-x64     # Intel only
```

The default run publishes both RIDs and merges every Mach-O file with `lipo`,
so one bundle runs natively on either architecture. The thin variants are
smaller and useful while developing on one machine.

It must run on macOS, because producing the Mach-O executable needs the Apple
toolchain. The bundle's `AppIcon.icns` fills Apple's 1024 px icon grid, which
lets macOS 26 apply its Liquid Glass mask instead of insetting the artwork on a
grey tile. Older releases use the same icon as-is.

The bundle is ad-hoc signed by default: that is enough to start it locally
(Apple Silicon refuses to run unsigned code at all), but Gatekeeper still
rejects it on other machines.

For a distributable build, export a Developer ID identity and the notarization
credentials:

```bash
export MACOS_SIGNING_IDENTITY="Developer ID Application: Your Name (TEAMID)"

# Either a notarytool keychain profile (xcrun notarytool store-credentials) …
export MACOS_NOTARY_PROFILE=ohrbob-notary

# … or the Apple ID credentials directly
export MACOS_NOTARY_APPLE_ID=you@example.com
export MACOS_NOTARY_TEAM_ID=TEAMID
export MACOS_NOTARY_PASSWORD=app-specific-password

./scripts/build-macos-app.sh
```

A notarized run staples the ticket to `dist/Ohrbob.app` and leaves
`dist/Ohrbob.zip` ready to upload. The release workflow does the same on a
macOS runner once the `MACOS_SIGNING_*` and `MACOS_NOTARY_*` repository secrets
are configured; without them the macOS artifact is ad-hoc signed.


### Run the iOS app

`scripts/run-ios-devicehub.sh` builds the Debug simulator app and runs it in Xcode's Device Hub:

```bash
./scripts/run-ios-devicehub.sh              # first available iPhone simulator
./scripts/run-ios-devicehub.sh --list       # show available iPhone simulators
./scripts/run-ios-devicehub.sh "iPhone 17 Pro"
```

It requires Xcode and the iOS workload (`dotnet workload install ios`).

### Build the Android APK

`scripts/build-android-apk.sh` builds the release APK; the release workflow uses the same script, so a local build matches CI.

Prerequisites:
- .NET 10.0 SDK with the Android workload: `dotnet workload install android`
- A full JDK (`javac` and `jar`, not just a JRE)
- Android SDK with platform-tools and build-tools

Point the build at your SDK/JDK if they are not in the default locations:

```bash
export ANDROID_HOME=/path/to/android-sdk
export JAVA_HOME=/path/to/jdk
```

Build the APK (the version defaults to the latest git tag, or `0.0.0` when there is none):

```bash
./scripts/build-android-apk.sh
# or set the version explicitly
./scripts/build-android-apk.sh 1.2.3
```

The result is written to `dist/android/Ohrbob-<version>.apk`. Install it with:

```bash
adb install -r dist/android/Ohrbob-<version>.apk
```

The APK is signed with the .NET for Android debug key, so it is for sideloading and emulator testing, not the Play Store.

### Launch the Android App

```bash
dotnet run --project Ohrbob.App.Android -p:AndroidSdkDirectory=/home/kaiwegner/Projects/android-emu/android-sdk -- --adb /home/kaiwegner/Projects/android-emu/android-sdk/platform-tools/adb
```

---
