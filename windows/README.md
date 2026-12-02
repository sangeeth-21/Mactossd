# PhotoBridge for Windows

The Windows version of PhotoBridge: compare the photos on your PC with an external drive (and your phone),
see what's missing where, and copy originals between them.

## Download

GitHub Actions builds it automatically. Open the **Actions** tab → **Windows build** → latest run →
*Artifacts* → `PhotoBridge-Windows-…`. It contains:

- `PhotoBridge-Setup-<version>.exe`: installer (no admin rights needed, adds Start menu and desktop shortcuts)
- `PhotoBridge-Portable-<version>.exe`: single file, runs without installing

Pushing a tag like `win-v1.0.0` also publishes both files as a GitHub Release.

Windows 10 (1809) or later, 64-bit. Windows SmartScreen may warn the first time because the app isn't
code-signed: click **More info → Run anyway**.

## Features

- **Compare** your PC photos folder (default: *Pictures*) with a folder on an external drive:
  In Both · Only on PC · Only on Drive, with counts and sizes.
- **Copy** originals both ways at full quality, optionally into `Year\Year-Month` folders.
- **Phones** over USB (iPhone and Android): see which phone photos are already on the PC / drive and copy them.
  **Save to Phone** sends selected photos to an Android phone (`Pictures\PhotoBridge`).
  iPhones are read-only over USB (Apple limitation).
- **Unwanted images**: Duplicates (SHA-256 / same shot), Screenshots, Chat & Forwarded, Bills & Documents
  (Windows OCR), Blurry & Low Quality (sharpness estimate).
- **Select Mode**, Select All, search, Photos/Videos filter, sort, thumbnail size.
- **Right panel**: file details, sizes, duplicates of the selected photo, totals, and drive storage.
- **Viewer** with side-by-side PC/drive copies and video playback.

## Safety

- Nothing is deleted unless you click **Delete** and choose an option. **Cancel** is the default button.
- Deleted files go to the **Recycle Bin**. PhotoBridge refuses to delete from drives without a Recycle Bin.
- Copies never overwrite: a name clash becomes `name (1).ext`. Sources are never moved or changed.
- Phones are never changed when reading. Uploads only add new files.
- Matching is strict, so a photo is never shown as "backed up" unless the evidence agrees.

## Build locally (Windows)

```powershell
dotnet test windows\tests\PhotoBridge.Core.Tests
dotnet publish windows\src\PhotoBridge.App -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o dist\app
```

Requires the .NET 10 SDK.
