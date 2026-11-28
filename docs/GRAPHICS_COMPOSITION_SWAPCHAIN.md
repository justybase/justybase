# DWM composition swapchain (opt-in)

Avalonia 12.2 adds `Win32PlatformOptions.UseCompositionSwapChain`. When the resolved
`Win32CompositionMode` is `WinUIComposition` or `DirectComposition` (the default on
Windows 10+), window content is rendered into a DXGI flip-model swapchain attached as
a composition visual instead of a composition drawing surface. DWM can then use
independent flip for fullscreen windows, which lowers presentation latency.

The option is **off by default** and currently exposed only through an environment
variable, so it can be measured and smoke-tested without affecting users.

## Enable

```powershell
$env:JUSTYBASE_COMPOSITION_SWAPCHAIN = "1"
dotnet run --project source/JustyBase
```

The switch is read once in `Program.BuildAvaloniaApp`. It is ignored on non-Windows
platforms.

## Smoke test checklist (Windows 11, ideally 120 Hz+)

Run once with the flag off and once with it on; compare:

- Main window: launch, splash hand-off, restore of the previous layout.
- Grid: scroll a large result set, resize columns, freeze a column, open the column
  flyout. No black/stale frames, no flicker.
- Editor: typing latency, IntelliSense popup, caret blink.
- Window chrome: drag, minimize/maximize, restore, snap layouts, fullscreen (F11 if
  enabled) and back. During interactive resize the WinUI composition path may show
  looser visual synchronization; note whether it is acceptable.
- Dialogs: `SqlParameterWindow` uses `TransparencyLevelHint="AcrylicBlur"`; open it,
  resize it, switch theme (light/dark) while open. Transparency forces premultiplied
  alpha, so the swapchain is recreated and the optimized presentation path is not used.
- Custom-chrome windows (`WindowDecorations="None"`): About, QuickOpen, diff windows,
  file-name prompt. Border/shadow rendering must stay correct.
- Alt+Tab, taskbar previews, and a window capture (Snipping Tool, PrintWindow or the
  FlaUI LiveTests screenshots) must not be black. `JustyBase.Screenshot` and the
  headless tests use the headless platform, so they never exercise this option.
- Multi-monitor with mixed DPI: move the window between monitors, check scaling.

## Trade-offs

- Two full-size buffers per open window (visible mostly with many large dialogs on 4K).
- Premultiplied alpha for translucent windows, which prevents optimized presentation.
- Looser visual synchronization during interactive resize on the WinUI composition path.
- The framework default is `null` (currently disabled); when Avalonia enables the
  swapchain by default, remove the override instead of pinning `false`.

## Decision

Keep the environment variable until the checklist passes on representative hardware.
If it does, promote the flag to a Settings → Performance option (default on) rather
than hardcoding it.
