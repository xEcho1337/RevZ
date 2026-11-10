# RevZ

Creating the modern, open-source, fast, x86_64 disassembler & decompiler.

## LLM providers

RevZ currently supports only OpenCode, as it's the only provider that has been tested. To enable the MCP tools, open
the settings menu and click on "Add RevZ MCP to OpenCode".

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
