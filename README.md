# DSView MCP

DSView MCP turns a DreamSourceLab logic analyser into a local set of tools an AI assistant can call. It captures **headlessly** through DSView's `libsigrok4DSL` runtime, imports the samples, and serves an MCP server over **Streamable HTTP** directly from the WinUI tray app. There is no bridge process and no stdio transport.

```
AI client
  │  MCP over Streamable HTTP
  ▼
http://127.0.0.1:5588/mcp        (served by DsViewMCP.App.exe)
  │  P/Invoke
  ▼
libsigrok4DSL.dll  →  WinUSB  →  DSLogic / DSCope hardware
```

There is **no UI Automation** in the capture path and DSView does not need to be open. DSView is only used as an optional viewer and for the WinUSB driver it installs. The HTTP endpoint is bound to loopback only.

![DSView MCP dashboard showing the MCP server, headless engine and recent captures](docs/app-dashboard.png)

## What the model can do

| Tool | Purpose |
| --- | --- |
| `status` | HTTP endpoint, headless runtime, connected device, sample rate, window, warnings |
| `list_devices` | DSLogic / Demo devices exposed by libsigrok4DSL |
| `configure` | Device, buffer/stream mode, sample rate, window, channel mode |
| `capture` | Run a headless acquisition and return a stable `captureId` |
| `list_captures` / `get_capture` | Revisit captures and inspect transitions |
| `analyze_capture` | Edges, frequency, period, duty cycle and pulse widths |
| `export_capture` | VCD, normalized CSV, JSON, DSView `.dsl`, SVG waveform or PNG rendered from the SVG |
| `list_decoders` | Built-in UART/SPI/I2C tools plus DSView's decoder catalogue |
| `decode_uart` | Baud, data bits, parity, stop bits, inversion, errors |
| `decode_spi` | Clock/MOSI/MISO/CS, CPOL/CPHA, bit order, word size |
| `decode_i2c` | START/STOP, 7-bit address, R/W, data bytes, ACK/NACK |
| `open_dsview` | Launch the optional DSView viewer |
| `delete_capture` | Remove a capture and its files |

Use `export_capture` with `format: "svg"` for a vector waveform or `format: "png"` for a raster image rendered from the SVG. `imageWidth` defaults to 1600 pixels; the generated SVG is kept next to the PNG.

Example prompts:

- "Capture 100 ms at 50 MHz on channels 0–5, measure channel 0, then decode a 115200 baud UART on channel 1."
- "Is channel 2 a clean clock? Capture it and report frequency, duty cycle and jitter you can infer from the pulse widths."
- "Decode the SPI bus on channels 0 (clock), 1 (MOSI) and 2 (CS), then summarize the transactions."

## Requirements

- Windows 10 1809 or newer (Windows 11 recommended).
- A DreamSourceLab DSLogic/DSCope analyser and the **WinUSB driver installed by DSView**.
- [DSView](https://www.dreamsourcelab.com/download/) is recommended for the driver and useful as a visual viewer, but it does not need to be running while capturing.
- A [pydsview](https://github.com/fankai777/pydsview) Windows `libsigrok4DSL` build (GPL-3.0-or-later) is vendored in `third_party/dsview-native`. It includes the firmware resources and Windows libusb patches needed for headless acquisition.
- The published build is self-contained (.NET 10, ASP.NET Core and Windows App SDK 1.8 are bundled).

Tested with a DSLogic Plus, DSView 1.3.2 installed for the driver, and Windows 11.

## Build and test

```powershell
dotnet build DSViewMCP.slnx
dotnet test tests\DSViewMCP.Tests\DSViewMCP.Tests.csproj
dotnet run --project src\DSViewMCP.App\DSViewMCP.App.csproj
```

## Publish

```powershell
.\scripts\publish.ps1
```

The script publishes the app and the headless runtime into `publish\DSViewMCP` and creates `publish\DSViewMCP.zip`. Layout after publish:

```
DsViewMCP.App.exe
DsViewNative\
  libsigrok4dsl.dll
  libglib-2.0-0.dll
  libusb-1.0.dll
  ...
  res\                 (firmware / FPGA bitstreams)
```

The runtime is located from `DSVIEW_NATIVE_DIR`, a `DsViewNative` folder next to the app, `third_party\dsview-native`, or a local pydsview installation. The MCP HTTP server runs inside `DsViewMCP.App.exe`; nothing else needs to be started.

## Connect an AI client

Run `DsViewMCP.App.exe`, keep it in the tray, and point an HTTP-capable MCP client at:

```
http://127.0.0.1:5588/mcp
```

The app binds the endpoint to loopback only. Change the port on the **Settings** page; restart the app for the new port to take effect.

- **Claude Code:** merge into `%USERPROFILE%\.claude.json`, or add a project `.mcp.json`:

```json
{
  "mcpServers": {
    "dsview": {
      "type": "http",
      "url": "http://127.0.0.1:5588/mcp"
    }
  }
}
```

- **VS Code / GitHub Copilot:** add `.vscode/mcp.json`:

```json
{
  "servers": {
    "dsview": {
      "type": "http",
      "url": "http://127.0.0.1:5588/mcp"
    }
  }
}
```

- **Cursor:** merge into `%USERPROFILE%\.cursor\mcp.json` (the bare `url` denotes Streamable HTTP):

```json
{
  "mcpServers": {
    "dsview": {
      "url": "http://127.0.0.1:5588/mcp"
    }
  }
}
```

- **Codex CLI:** add to `%USERPROFILE%\.codex\config.toml`:

```toml
[mcp_servers.dsview]
url = "http://127.0.0.1:5588/mcp"
```

- **Claude Desktop:** its `claude_desktop_config.json` only supports stdio servers, so it cannot point at this HTTP URL directly. Use Claude Code, VS Code, Cursor or Codex for native Streamable HTTP.

The **Connect** page in the app shows the live URL and copy-ready snippets for these clients.

## Tray behaviour

- Closing the window hides it to the notification area; the MCP HTTP server keeps serving.
- Left-click the tray icon to restore the window.
- Right-click for **Open**, **Capture now**, **Show DSView**, **Open captures folder**, **Copy MCP config**, and **Exit**.
- **Start with Windows** (Settings) launches the app with `--background`, hidden in the tray.
- Only one app instance runs. Starting it again brings the existing window forward.

## Captures

Captures live under `%USERPROFILE%\Documents\DSViewMCP\Captures\<timestamp>-<device>-<channels>ch\`:

- `capture.csv` — normalized transition data
- `capture.json` — id, label, device, rate, window, channel metrics, warnings
- `capture.vcd` - created on demand by `export_capture` or the Captures page
- `capture.dsl` - created on demand by **View in DSView** on the Captures page; opens in DSView's logic viewer
- `capture.svg` / `capture.png` - waveform images created by `export_capture` with `format: "svg"` or `format: "png"`

## Capture notes

- **Buffer mode** stores samples in the analyser's memory and finishes automatically. RLE compression is enabled by default; without RLE, the window is limited by analyser memory (for a DSLogic Plus at 50 MHz and 6 channels, about 895 ms); longer requests are clamped and return a warning. Use RLE compression or stream mode for longer windows.
- **Stream mode** streams samples to the PC. Keep the window short or lower the sample rate; USB bandwidth and RAM limit the capture.
- **RLE compression** is a hardware buffer-mode option. It stores repeated runs compactly, so a DSLogic Plus can hold a longer window than its raw sample depth (for example 5 s at 50 MHz/6 ch, or much longer at lower rates). The RLE depth follows DSView's software limit of 16 GiB samples (about 343 s at 50 MHz); requests beyond it are capped with a warning. Compression effectiveness depends on the signal, so a very active signal may fill the buffer sooner. The summary reports the actual sample count and duration. It is enabled by default; turn it off with the Capture page checkbox, the Settings default toggle, or the MCP `useRle=false` argument.
- The MCP request specifies a sample rate and duration; the native runtime sets a sample limit and reports the **actual** sample count and duration in the capture summary. Buffer/transfer granularity can make the actual window slightly different.
- Only one program can hold the analyser. Close DSView (or any other capture program) before capturing.
- Channels are enabled as 0..N-1. `channelMode` is the number of enabled channels (1-16); the runtime selects a suitable device group (buffer: 4/8/16, stream: 3/6/12/16 on DSLogic Plus). Fewer channels allow higher sample rates.
- The default capture is 6 channels at 50 MHz for 1 s in buffer mode with RLE compression enabled. The tray quick capture and MCP calls use these settings until changed.
- The Capture page has an optional **Live view while capturing** checkbox. Stream captures update the waveform continuously; buffer captures may update as data is transferred near the end.
- Select a capture on the Captures page and choose **View in DSView** to write `capture.dsl` and open it in DSView's logic viewer.
- Captures created before DSView MCP 0.3.2 could include an invalid prefix when the requested window exceeded the analyser buffer or used the earlier packet decoder. Re-capture them after updating; the current decoder handles LA_CROSS_DATA, USB packet boundaries, and clamps buffer-mode captures to the analyser memory.
- The Demo Device uses a fixed demo stimulus; it is useful for smoke tests but is not a substitute for a real signal.

## Screenshots

**Capture** — configure the analyser and inspect the latest acquisition.

![Capture page](docs/app-capture.png)

**Captures** — browse the local capture library, preview waveforms and export.

![Captures page](docs/app-captures.png)

**Connect** — the live MCP endpoint and ready-to-copy client configuration.

![Connect page](docs/app-connect.png)

**Settings** — runtime, DSView viewer, capture library, MCP port and defaults.

![Settings page](docs/app-settings.png)

**About** — version, architecture and licence notes.

![About page](docs/app-about.png)

## Architecture notes

- `DSViewMCP.Contracts` — wire types and JSON options shared by the app and its MCP tools.
- `DSViewMCP.Engine` - native `libsigrok4DSL` bindings, capture parsing/metrics, VCD/CSV/DSL/SVG/PNG exporters, UART/SPI/I2C decoders and the capture repository.
- `DSViewMCP.App` — WinUI 3 tray app plus the in-process MCP Streamable HTTP host (`Services/Mcp`) and the tool implementations: Dashboard, Capture, Captures, Connect, Settings, About.
- `tests/DSViewMCP.Tests` — CSV parser, native transitions, metrics, preview, UART/SPI/I2C and VCD tests.

The app serializes native device access and hosts the MCP endpoint itself, so HTTP clients share one analyser and one capture library with no IPC hop.

## Troubleshooting

- **The MCP URL does not respond** — check that `DsViewMCP.App.exe` is running (including in the tray), then open `http://127.0.0.1:5588/` in a browser. If another program owns the port, change the HTTP port in Settings and restart the app.
- **"Headless runtime not found"** — ensure `third_party\dsview-native\libsigrok4dsl.dll` exists in development, or `DsViewNative\libsigrok4dsl.dll` next to the published app. `DSVIEW_NATIVE_DIR` can point at any compatible runtime folder.
- **No device listed** — check the USB cable and the WinUSB driver. DSView's installer binds the driver; [Zadig](https://zadig.akeo.ie/) can bind WinUSB manually.
- **"Could not open" / device busy** — close DSView and any other program that may hold the analyser. A USB reconnect can clear a device left in a bad state.
- **Capture is shorter than requested** — the native runtime may stop at a transfer/buffer boundary; the saved summary reports the actual sample count/duration. Use buffer mode and a rate/window combination the device supports.
- **No tray icon** — Windows may have moved it to the notification overflow; pin it from there.
- Logs are at `%LOCALAPPDATA%\DSViewMCP\logs\dsviewmcp.log`.

## Licence

The DSView MCP source is MIT. The published bundle also contains a GPL-3.0-or-later build of DSView's `libsigrok4DSL` via pydsview; that runtime and the bundled firmware remain under their own licences, and distributing the combined bundle must comply with the GPL. See `THIRD_PARTY_NOTICES.md` for sources and the GPL text. DSView is a separate GPLv3 application by DreamSourceLab; this project is not affiliated with DreamSourceLab and does not redistribute the DSView GUI.




