# RevZ

Creating the modern, open-source, fast, x86/x86_64 disassembler & decompiler for Gen Z.

## Features

RevZ is still in heavy-development and many things are subject to change. For now, we support the following features:
- x86/x86_64 ELF binaries
- Disassembly, pseudo-C decompilation and hex view
- Instruction patching
- Functions viewer
- Control flow reconstruction
- Themes and mascottes

## Revbro

Revbro is RevZ's built-in AI assistant for reverse engineering. Ask it to explain functions, inspect binary data, or rename symbols as you explore a binary.

Choose your provider and model in Settings, and expand tool calls in the chat to see what it inspected or changed.

The MCP server exposes the same tools to compatible external AI clients:

- `get_decompiled_function`, `get_assembly`
- `list_functions`, `get_functions_count`
- `get_current_function`, `get_current_file`
- `rename_function`, `rename_variable`
- `patch_instruction`
- `get_bytes`, `read_memory`, `get_section_bytes`
- `list_sections`, `get_global`, `get_string_at`
- `get_xrefs_to`, `get_xrefs_from`, `search_bytes`, `search_immediate`

## License

RevZ is licensed under the Apache 2.0 license.
