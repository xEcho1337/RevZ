# RevZ

Creating the modern, open-source, fast, x86_64 disassembler & decompiler.

## LLM providers

RevZ currently supports only OpenCode, as it's the only provider that has been tested. To enable the MCP tools, open
the settings menu and click on "Add RevZ MCP to OpenCode".

## Custom themes

Themes are JSON files containing UI and decompiler colors. Copy one of the JSON
files in `Themes/`, customize its palette, and import it from **View → Theme →
Import theme…**.
The **UI theme** and **Decompiler theme** menus are independent, so a different
palette can be used for the application and for decompiler syntax highlighting.
The built-in theme definitions are kept in the repository `Themes/` directory.
Imported themes are stored in the per-user theme directory:

- macOS: `~/Library/Application Support/RevZ/themes`
- Linux: `~/.config/RevZ/themes`
- Windows: `%APPDATA%/RevZ/themes`

## License

RevZ is licensed under the Apache 2.0 license.
