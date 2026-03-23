using System;
using System.Collections.Generic;
using System.Linq;
using Disassembler.Core.Decompilation.Model;
using Disassembler.Core.Decompilation.Simulator;
using Disassembler.Core.Elf;

namespace Disassembler.Core.Decompilation;

public static class SimpleDecompiler
{
    public static string Decompile(ElfFile elf, IReadOnlyList<Instruction> instructions, string functionName)
    {
        var blocks = SplitInBlocks(instructions);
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

    private static List<BasicBlock> SplitInBlocks(IReadOnlyList<Instruction> instructions)
    {
        if (instructions.Count == 0) return [];

        var leaders = new SortedSet<ulong> { instructions[0].Address };
        var jumpMnemonics = new HashSet<string> { 
            "jmp", "je", "jz", "jne", "jnz", "jg", "jge", "jl", "jle", "ja", "jae", "jb", "jbe" 
        };

        // find the leaders (first address of each jmp)
        for (var i = 0; i < instructions.Count; i++)
        {
            var instr = instructions[i];
            if (!jumpMnemonics.Contains(instr.Mnemonic)) continue;
            
            if (instr.Operands.Count > 0 && instr.Operands[0] is ImmediateOperand imm)
            {
                leaders.Add((ulong)imm.Value);
            }
                
            if (i + 1 < instructions.Count)
            {
                leaders.Add(instructions[i + 1].Address);
            }
        }

        var blocks = new List<BasicBlock>();
        BasicBlock? currentBlock = null;

        // add instructions for each block
        foreach (var instr in instructions)
        {
            if (leaders.Contains(instr.Address))
            {
                currentBlock = new BasicBlock { StartAddress = instr.Address };
                blocks.Add(currentBlock);
            }
            
            currentBlock?.Instructions.Add(instr);
        }

        ConnectBlocks(blocks, jumpMnemonics);

        return blocks;
    }

    private static void ConnectBlocks(List<BasicBlock> blocks, HashSet<string> jumpMnemonics)
    {
        var blockMap = blocks.ToDictionary(b => b.StartAddress);

        for (var i = 0; i < blocks.Count; i++)
        {
            var block = blocks[i];
            var lastInstr = block.Instructions.LastOrDefault();
            if (lastInstr == null) continue;

            if (jumpMnemonics.Contains(lastInstr.Mnemonic))
            {
                if (lastInstr.Operands[0] is ImmediateOperand imm && blockMap.TryGetValue((ulong)imm.Value, out var targetBlock))
                {
                    block.Successors.Add(targetBlock);
                }
                
                if (lastInstr.Mnemonic != "jmp" && i + 1 < blocks.Count)
                {
                    block.Successors.Add(blocks[i + 1]);
                }
            }
            else if (lastInstr.Mnemonic != "ret" && i + 1 < blocks.Count)
            {
                block.Successors.Add(blocks[i + 1]);
            }
        }
    }
}