using System.Collections.Generic;
using Revbrrr.Core.Decompilation.Simulator;

namespace Revbrrr.Core.Decompilation.Model;

public class BlockContext
{
    private readonly Dictionary<string, SymbolicValue> _registers = new();
    private readonly Dictionary<long, StackSlot> _stackSlots = new();
    
    public string LastComparisonLhs { get; private set; } = string.Empty;
    public string LastComparisonRhs { get; private set; } = string.Empty;
    public string LastComparisonOp { get; private set; } = string.Empty;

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
        {
            GetOrCreateStackSlot(mem.Displacement, mem.Size).Write(val, mem.Size);
        }
    }

    public void SetComparison(string lhs, string rhs, string op)
    {
        LastComparisonLhs = lhs;
        LastComparisonRhs = rhs;
        LastComparisonOp = op;
    }

    public SymbolicValue ReadMemory(DataResolver resolver, MemoryOperand mem, ulong instrAddr, int instrLen)
    {
        // FS/GS segmented memory
        if (mem.Segment == RegisterId.FS) return ResolveFsMemory(mem);
        // if (mem.Segment == RegisterId.GS) return ResolveGsMemory(mem);
        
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
                {
                    // if memory address uses an index register (e.g., [rbp + rax - 0x210]) -> produce a symbolic expression
                    if (mem.Index == null) 
                        return GetOrCreateStackSlot(mem.Displacement, mem.Size).StoredValueSymbol();
                    
                    var idxName = mem.Index.Value.ToString().ToLower();
                    
                    var idxVal = GetRegister(idxName);
                    var slot = GetOrCreateStackSlot(mem.Displacement, mem.Size);
                    
                    var name = $"*({slot.AddressSymbol().Representation} + {idxVal.Representation})";
                    return SymbolicValue.Stack(name, 0);

                }
            default:
                return new SymbolicValue($"mem_{mem.Base}_{mem.Displacement:X}");
        }
    }

    public SymbolicValue GetStackAddress(long offset, int sizeInBits)
    {
        return GetOrCreateStackSlot(offset, sizeInBits).AddressSymbol();
    }

    public SymbolicValue GetStackValue(long offset, int sizeInBits)
    {
        return GetOrCreateStackSlot(offset, sizeInBits).ValueSymbol();
    }

    public StackSlot GetOrCreateStackSlot(long offset, int sizeInBits)
    {
        if (_stackSlots.TryGetValue(offset, out var slot))
        {
            return slot;
        }

        slot = new StackSlot(offset, sizeInBits);
        _stackSlots[offset] = slot;
        return slot;
    }
    
    private SymbolicValue ResolveFsMemory(MemoryOperand mem)
    {
        return new SymbolicValue($"*(long *)(fs + 0x{mem.Displacement:X})");
    }
}
