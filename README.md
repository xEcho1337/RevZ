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

## License

RevZ is licensed under the Apache 2.0 license.
