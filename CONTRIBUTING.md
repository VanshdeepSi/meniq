# Contributing to meniq

Thank you for checking out **meniq**.

## Guidelines

1. Keep changes lightweight, responsive, and compatible with battery mode (EcoQoS opt-out, zero per-frame Skia/GDI leaks, hardware DWM composition).
2. Avoid writing temporary files into Windows Controlled Folder Access directories (`Pictures`, `Documents`, `Videos`, `Desktop`).
3. Verify changes locally with `dotnet build OpenPixel.csproj -c Release` and (for Hub changes) `cd meniq-hub; npm run build` before opening a pull request.
