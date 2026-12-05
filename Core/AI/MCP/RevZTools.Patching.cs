using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using ModelContextProtocol.Server;
using RevZ.Core.Decompilation;
using RevZ.Core.Hex;
using RevZ.Core.Patching;

namespace RevZ.Core.AI.MCP;

public sealed record InstructionPatchResult(
    string Address,
    string Before,
    string After,
    string Instruction,
    IReadOnlyList<string> Functions,
    int PendingPatchCount);

public partial class RevZTools
{
    private static BinaryPatchSession? _patchSession;
    public static event Action<Decompiler, BinaryPatchSession, IReadOnlyList<string>>? InstructionsPatched;

    [McpServerTool(Name = "patch_instruction", ReadOnly = false, Destructive = true, OpenWorld = false)]
    [Description("Patch one loaded instruction at a decimal or 0x virtual address. Supply exactly one of assembly (Intel syntax) or bytes (hex pairs). The replacement must encode one complete instruction with exactly the original length. Updates the working binary, disassembly, IR and decompiled function. Changes are kept in memory for export through the app.")]
    public InstructionPatchResult PatchInstruction(string address, string? assembly = null, string? bytes = null)
    {
        Decompiler decompiler;
        BinaryPatchSession session;
        InstructionPatchResult result;

        lock (MutationGate)
        {
            decompiler = RequireDecompiler(out var error) ?? throw new InvalidOperationException(error);
            var input = address.Trim();
            var hexadecimal = input.StartsWith("0x", StringComparison.OrdinalIgnoreCase);

            if (!ulong.TryParse(hexadecimal ? input.AsSpan(2) : input.AsSpan(),
                    hexadecimal ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                    CultureInfo.InvariantCulture, out var location))
                throw new ArgumentException("Address must be an unsigned decimal or 0x hexadecimal virtual address.");

            if (string.IsNullOrWhiteSpace(assembly) == string.IsNullOrWhiteSpace(bytes))
                throw new ArgumentException("Supply exactly one of assembly or bytes.");

            session = _patchSession ??= new BinaryPatchSession(decompiler,
                HexDocument.LoadAsync(decompiler.File).GetAwaiter().GetResult());
            var original = decompiler.Asm.Values.SelectMany(items => items)
                .FirstOrDefault(instruction => instruction.Address == location)
                ?? throw new ArgumentException("Address must identify the start of a loaded instruction.");
            var patcher = new InstructionPatcher(decompiler.File, session.Document.Data, original);
            var replacement = !string.IsNullOrWhiteSpace(assembly) ? patcher.Assemble(assembly) : patcher.ParseBytes(bytes!);
            var instruction = patcher.Preview(replacement);
            var functions = session.Apply(location, replacement);
            result = new InstructionPatchResult($"0x{location:X}", Convert.ToHexString(original.Bytes),
                Convert.ToHexString(replacement), instruction, functions, session.PendingPatchCount);
        }

        InstructionsPatched?.Invoke(decompiler, session, result.Functions);
        return result;
    }
}
