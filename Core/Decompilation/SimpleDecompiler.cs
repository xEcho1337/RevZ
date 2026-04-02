using System.Collections.Generic;
using System.Linq;
using Revbrrr.Core.Decompilation.Model;
using Revbrrr.Core.Decompilation.Simulator;
using Revbrrr.Core.Elf;

namespace Revbrrr.Core.Decompilation;

public static class SimpleDecompiler
{
    public static string Decompile(ElfFile elf, IReadOnlyList<Instruction> instructions, string functionName)
    {
        var blocks = ControlFlowGraphBuilder.Build(instructions);
        var dataResolver = new DataResolver(elf);
        var writer = new CodeWriter();
        
        var incomingJumps = new Dictionary<ulong, int>();
        foreach (var b in blocks)
        {
            foreach (var succ in b.Successors)
            {
                incomingJumps[succ.StartAddress] = incomingJumps.GetValueOrDefault(succ.StartAddress, 0) + 1;
            }
        }

        writer.WriteLine($"void {functionName}()");
        writer.OpenBracket();
        writer.WriteLine($"// {blocks.Count} blocks found");
        
        var context = new BlockContext();
        var simulator = new InstructionSimulator(context, dataResolver, writer);

        foreach (var block in blocks)
        {
            if (block.Instructions.Count == 0) continue;

            var jumpCount = incomingJumps.GetValueOrDefault(block.StartAddress, 0);
            
            if (jumpCount > 0)
            {
                writer.WriteLine($"LABEL_{block.StartAddress:X}:");
                writer.Indent();
            }

            foreach (var instr in block.Instructions)
                simulator.Simulate(instr);
            
            writer.WriteLine(""); // empty line for readability
            
            if (jumpCount > 0) writer.Unindent();
        }
        
        writer.CloseBracket();
        
        return writer.Text;
    }

    // CFG logic moved to ControlFlowGraphBuilder to reuse for CFG visualization.
}
