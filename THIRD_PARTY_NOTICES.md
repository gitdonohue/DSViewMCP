# Third-party notices

## DSView / libsigrok4DSL

The headless capture runtime in `third_party/dsview-native` is built from DreamSourceLab's DSView project (`libsigrok4DSL`, GPL-3.0-or-later) with the Windows patches published by the pydsview project. It includes DreamSourceLab firmware and FPGA bitstream files under `res/`.

- DSView: https://github.com/DreamSourceLab/DSView (GPL-3.0)
- Firmware/bitstreams: DreamSourceLab, distributed with DSView; see `res/license.txt`.
- GPL-3.0 text: `third_party/dsview-native/COPYING.GPL-3.0.txt`.

`DsViewMCP.App` loads this GPL runtime in-process. The DSView MCP source is MIT-licensed, but a distributed bundle that includes `DsViewNative` is a combined distribution with GPL-3.0-or-later components and must comply with the GPL: keep the notices and licence text, and make the corresponding source for the runtime (the DSView and pydsview sources, including any patches used to build the bundled DLLs) available to recipients. The links above are the upstream sources used for this build.

## pydsview

The prebuilt Windows runtime bundle and its Windows-specific libsigrok4DSL patches come from pydsview:

- https://github.com/fankai777/pydsview
- pydsview is licensed GPL-3.0-or-later.

The runtime is loaded in-process by DSView MCP. It is not authored by this project; update or replace `third_party/dsview-native` as a unit if you need a newer build.

## MCP C# SDK

The MCP HTTP server uses the official Model Context Protocol C# SDK, licensed Apache-2.0:

- https://github.com/modelcontextprotocol/csharp-sdk

## DSView MCP

The DSView MCP source is MIT-licensed. See `LICENSE`.
