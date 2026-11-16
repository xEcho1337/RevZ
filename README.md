# RevZ

Creating the modern, open-source, fast, x86_64 disassembler & decompiler.

## LLM providers

RevZ includes adapters for OpenAI-compatible APIs (including DeepSeek) and Anthropic.
Configure providers in Settings or through their API key environment variables.
The built-in reverse-engineering tools are exposed directly to these providers.
A standalone MCP HTTP server is also started for external clients; its endpoint
is printed to the application console.

The model selector offers reasoning efforts from the provider/model catalog in
`Core/AI/ReasoningEfforts.cs`. DeepSeek offers None, Low, High, and Max; other
providers use the documented levels for each supported model family. Default
omits the effort setting from the request. Models without a catalog entry use
their provider defaults and do not show the effort slider. This catalog is
maintained locally rather than discovered through the models API.

## Binary inspection tools

The same read-only tools are available to the built-in AI providers and external
MCP clients:

- `get_bytes(address, length)` / `read_memory(va, size)`: exact hex, addressed hex
  dump, and source section/file offsets. Addresses accept decimal, `0x` hex, or a
  defined symbol name.
- `list_sections()` / `get_section_bytes(sectionName, offset, length)`: section
  metadata and paged raw reads, including nonallocated sections.
- `get_global(addressOrName, type)`: raw bytes and endian-aware numeric values.
  Select `u8/i8/u16/i16/u32/i32/u64/i64/f32/f64/pointer`; ELF symbol metadata does
  not identify the original C type. Numeric values are strings to preserve all
  64 bits across JSON clients.
- `get_string_at(address, maxLength, encoding)`: exact hex and escaped bytes,
  strict decoded text, and termination status. Supports UTF-8, ASCII, Latin-1,
  UTF-16LE, and UTF-16BE. Invalid text keeps its raw bytes without lossy decoding.
- `get_xrefs_to(addressOrName, length)` / `get_xrefs_from(functionName)`: decoded
  instruction references, including direct calls, RIP-relative accesses, and
  named relocation slots. Address-immediate candidates and unresolved indirect
  branches are identified explicitly. Computed runtime targets and pointers
  stored in data are outside this analysis.
- `search_bytes(pattern, sectionName)` / `search_immediate(value, functionName)`:
  hex patterns with optional `??` wildcards, or width-aware assembly immediate
  searches. Byte searches include overlapping matches and scan allocated
  file-backed sections by default; an explicit section can be nonallocated.

These tools inspect the **static ELF image at link-time virtual addresses**,
using allocated sections for address mapping. They do not read live process
memory or apply runtime relocations. NOBITS sections such as `.bss` return their
initial zero-filled contents and are excluded from byte searches.
Reads are limited to 4096 bytes per call; section reads return `NextOffset`.
Searches and xrefs accept `limit` (1–500) and a result-index `offset`, with
`HasMore` / `NextOffset` for paging. Unmapped gaps and truncated data produce
errors instead of partial or invented bytes.

For example, use `get_bytes("0x2010", 32)` for a blob,
`get_global("0x4050", "u32")` for a constant, or
`get_section_bytes(".rodata", 0, 256)` for a section dump.

## Custom themes

Themes are JSON files containing UI and decompiler colors. Copy one of the JSON
files in `Assets/Themes/`, customize its palette, and import it from **View → Theme →
Import theme…**.
The **UI theme** and **Decompiler theme** menus are independent, so a different
palette can be used for the application and for decompiler syntax highlighting.
Set `colors.icons` to customize the monochrome icon color, for example
`"icons": "#000000"` for a light theme or `"icons": "#FFFFFF"` for a dark theme.
Icons update immediately with the UI theme. Themes without this field use
`colors.textPrimary`. Provider logos with fixed brand colors keep their colors.
The built-in theme definitions are kept in the repository `Assets/Themes/` directory.
Imported themes are stored in the per-user theme directory:

- macOS: `~/Library/Application Support/RevZ/themes`
- Linux: `~/.config/RevZ/themes`
- Windows: `%APPDATA%/RevZ/themes`

## Regression checks

Run `dotnet run --project Tests/RevZ.RegressionTests.csproj` to check control-flow
rewrites, stack argument rendering, and the complete assembly-to-AST pipeline.
The main fixture checks call ordering and return values across 120 combinations
of argument counts, validator results, and returning/nonreturning helpers.
An optional path to the original `ObscureSecurity` ELF also checks its stripped
function discovery and decompiled main:

```sh
dotnet run --project Tests/RevZ.RegressionTests.csproj -- /path/to/ObscureSecurity
```

## License

RevZ is licensed under the Apache 2.0 license.
