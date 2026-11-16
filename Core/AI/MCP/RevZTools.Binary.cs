using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Threading;
using ModelContextProtocol.Server;
using RevZ.Core.Analysis;

namespace RevZ.Core.AI.MCP;

public partial class RevZTools
{
    private static BinaryInspector Inspector()
    {
        var decompiler = RequireDecompiler(out var error);
        return decompiler is null ? throw new InvalidOperationException(error) : new BinaryInspector(decompiler);
    }

    [McpServerTool(Name = "get_bytes", ReadOnly = true, OpenWorld = false)]
    [Description("Read exact bytes as hex and an addressed hex dump from the static ELF at a decimal/0x virtual address or defined symbol. Length 1..4096. NOBITS returns initial zeros, not runtime data. Rejects unmapped gaps.")]
    public BinaryBytes GetBytes(string address, int length) => Inspector().GetBytes(address, length);

    [McpServerTool(Name = "read_memory", ReadOnly = true, OpenWorld = false)]
    [Description("Alias of get_bytes: read the static ELF image at link-time VA (decimal/0x or symbol), NOT live process memory. Size 1..4096; NOBITS returns initial zeros. Returns lossless hex.")]
    public BinaryBytes ReadMemory(string va, int size) => Inspector().GetBytes(va, size);

    [McpServerTool(Name = "list_sections", ReadOnly = true, OpenWorld = false)]
    [Description("List ELF sections with virtual addresses, file offsets, sizes, permissions, and NOBITS/zero-initialized status.")]
    public IReadOnlyList<BinarySectionInfo> ListSections() => Inspector().ListSections();

    [McpServerTool(Name = "get_section_bytes", ReadOnly = true, OpenWorld = false)]
    [Description("Read exact hex from a named ELF section, including nonallocated sections. Offset is a byte offset in the section; length 1..4096. Returns HasMore/NextOffset for paging and initial zeros for NOBITS.")]
    public BinarySectionBytes GetSectionBytes(string sectionName, ulong offset = 0, int length = 256)
        => Inspector().GetSectionBytes(sectionName, offset, length);

    [McpServerTool(Name = "get_global", ReadOnly = true, OpenWorld = false)]
    [Description("Read a global at a decimal/0x address or defined symbol as a caller-selected primitive: u8/i8/u16/i16/u32/i32/u64/i64/f32/f64/pointer. Returns numeric value, exact hex, ELF endianness and symbol metadata. ELF does not supply the original C type.")]
    public BinaryGlobal GetGlobal(string addressOrName, string type = "u32") => Inspector().GetGlobal(addressOrName, type);

    [McpServerTool(Name = "get_string_at", ReadOnly = true, OpenWorld = false)]
    [Description("Read a null-terminated string from a static ELF address/symbol. Always returns exact hex, escaped bytes, byte length, termination and stop reason. Strict decoding: invalid text returns a decode error without replacement characters. Encoding: utf-8/ascii/latin1/utf-16le/utf-16be. MaxLength 1..4096 bytes; even for UTF-16. Hex excludes the terminator.")]
    public BinaryString GetStringAt(string address, int maxLength = 256, string encoding = "utf-8")
        => Inspector().GetStringAt(address, maxLength, encoding);

    [McpServerTool(Name = "get_xrefs_to", ReadOnly = true, OpenWorld = false)]
    [Description("Find decoded static instruction references to a decimal/0x address or symbol/function/import name; length 1..4096 selects a target address range. Includes named relocation slots. Marks address-immediate candidates and indirect slots explicitly; does not resolve runtime targets or data pointers. Limit 1..500; offset is a result index.")]
    public BinarySearchResults<BinaryReference> GetXrefsTo(string addressOrName, int length = 1, int limit = 100,
        int offset = 0, CancellationToken cancellationToken = default)
        => Inspector().GetXrefsTo(addressOrName, length, limit, offset, cancellationToken);

    [McpServerTool(Name = "get_xrefs_from", ReadOnly = true, OpenWorld = false)]
    [Description("List decoded static instruction references from a function name or decimal/0x start/contained address. Includes direct branches, memory/address references, candidate address immediates, and unresolved indirect branches. Does not prove complete runtime coverage. Limit 1..500; offset is a result index.")]
    public BinarySearchResults<BinaryReference> GetXrefsFrom(string functionName, int limit = 100, int offset = 0,
        CancellationToken cancellationToken = default)
        => Inspector().GetXrefsFrom(functionName, limit, offset, cancellationToken);

    [McpServerTool(Name = "search_bytes", ReadOnly = true, OpenWorld = false)]
    [Description("Search exact hex bytes, optionally with ?? wildcards (e.g. DE AD ?? EF). Scans allocated file-backed sections by default or a named section, including overlapping matches. No NOBITS or cross-section matches. Pattern 1..4096 bytes; limit 1..500, offset is a result index; HasMore/NextOffset support paging.")]
    public BinarySearchResults<BinaryByteMatch> SearchBytes(string pattern, string? sectionName = null, int limit = 100,
        int offset = 0, CancellationToken cancellationToken = default)
        => Inspector().SearchBytes(pattern, sectionName, limit, offset, cancellationToken);

    [McpServerTool(Name = "search_immediate", ReadOnly = true, OpenWorld = false)]
    [Description("Find numeric immediate operands in decoded assembly, optionally restricted to a function name/address. Value accepts signed decimal or unsigned decimal/0x (64 bits); matching respects operand width. Excludes data constants and memory displacements. Limit 1..500; offset is a result index.")]
    public BinarySearchResults<BinaryImmediateMatch> SearchImmediate(string value, string? functionName = null,
        int limit = 100, int offset = 0, CancellationToken cancellationToken = default)
        => Inspector().SearchImmediate(value, functionName, limit, offset, cancellationToken);
}
