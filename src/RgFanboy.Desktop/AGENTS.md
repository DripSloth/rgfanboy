# RgFanboy desktop

- This project uses WinUI 3 and the Windows App SDK. Build the unpackaged x64 executable and launch it directly from the build output.
- Reuse the Discovery project for hardware access and validation. Keep the UI responsive and wait for the existing restoration path when stopping a fan override.
- Verify UI changes in a real window. Microsoft WinApp CLI can inspect and capture the window without changing how the app is packaged.
