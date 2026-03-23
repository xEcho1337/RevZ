using System;
using System.Collections.Generic;
using Disassembler.Core.Decompilation.Simulator;

namespace Disassembler.Core.Decompilation.Model;
public class BlockContext
{
    private readonly Dictionary<string, SymbolicValue> _registers = new();
    private readonly Dictionary<long, SymbolicValue> _stack = new();
    
    public string LastComparisonLhs { get; set; }
    public string LastComparisonRhs { get; set; }
    public string LastComparisonOp { get; set; }

    private static string Normalize(string name)
    {
        name = name.ToLower();
        return name switch
        {
            "eax" or "ax" or "al" => "rax",
            "ebx" or "bx" or "bl" => "rbx",
            "ecx" or "cx" or "cl" => "rcx",
            "edx" or "dx" or "dl" => "rdx",
            "edi" or "di"        => "rdi",
            "esi" or "si"        => "rsi",
            "ebp" or "bp"        => "rbp",
            "esp" or "sp"        => "rsp",
            "r8d" or "r8w" or "r8b" => "r8",
            "r9d" or "r9w" or "r9b" => "r9",
            _ => name
        };
    }

    public void SetRegister(string name, SymbolicValue val) 
        => _registers[Normalize(name)] = val;

    public SymbolicValue GetRegister(string name)
    {
        var n = Normalize(name);
        
        if (!_registers.TryGetValue(n, out var val))
            return new SymbolicValue(n) { Type = SymbolicType.Register };

        return val;
    }

    public void WriteMemory(MemoryOperand mem, SymbolicValue val)
    {
        if (mem.Base is RegisterId.RBP or RegisterId.RSP)
            _stack[mem.Displacement] = val;
    }

    public SymbolicValue ReadMemory(DataResolver resolver, MemoryOperand mem, ulong instrAddr, int instrLen)
    {
        switch (mem.Base)
        {
            case null:
            case RegisterId.RIP:
            {
                var targetAddr = mem.Base == RegisterId.RIP 
                    ? instrAddr + (ulong)instrLen + (ulong)mem.Displacement 
                    : (ulong)mem.Displacement;
            
                return resolver.ResolveAddress(targetAddr);
            }
            case RegisterId.RBP or RegisterId.RSP:
                if (_stack.TryGetValue(mem.Displacement, out var val))
                    return val;
    
                // [rbp - 0x218] -> local_218
                return new SymbolicValue($"local_{Math.Abs(mem.Displacement):X}");
            default:
                return new SymbolicValue($"mem_{mem.Displacement:X}");
        }
    }
}