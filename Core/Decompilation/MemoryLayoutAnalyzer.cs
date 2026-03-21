using System.Collections.Generic;
using System.Linq;

namespace Disassembler.Core.Decompilation;

public static class MemoryLayoutAnalyzer
{
    public static MemoryLayout Analyze(IReadOnlyList<Instruction> instructions)
    {
        var layout = new MemoryLayout();
        RegisterId? lastFsLoadReg = null;

        foreach (var inst in instructions)
        {
            if (inst.Operands.Count == 0) continue;

            if (IsFsCanaryLoad(inst, out var reg))
            {
                lastFsLoadReg = reg;
                continue;
            }

            if (lastFsLoadReg != null && IsStoreToStack(inst, lastFsLoadReg.Value, out var disp))
            {
                layout.CanaryOffset = disp;
                lastFsLoadReg = null;
            }

            foreach (var op in inst.Operands)
            {
                if (op is not MemoryOperand mem) continue;
                
                if (mem.Base != RegisterId.RBP && mem.Base != RegisterId.RSP) continue;
                
                switch (mem.Displacement)
                {
                    case < 0:
                        layout.GetLocal(mem.Displacement);
                        break;
                    case > 0:
                        layout.GetArg(mem.Displacement);
                        break;
                }
            }
        }

        return layout;
    }

    private static bool IsFsCanaryLoad(Instruction inst, out RegisterId? reg)
    {
        reg = null;
        if (inst.Mnemonic != "mov" || inst.Operands.Count < 2) return false;

        if (inst.Operands[0] is not RegisterOperand dst) return false;
        if (inst.Operands[1] is not MemoryOperand mem) return false;

        if (mem.Segment != RegisterId.FS) return false;
        if (mem.Displacement != 0x28) return false;

        reg = dst.Register;
        return true;
    }

    private static bool IsStoreToStack(Instruction inst, RegisterId reg, out long disp)
    {
        disp = 0;
        if (inst.Mnemonic != "mov" || inst.Operands.Count < 2) return false;

        if (inst.Operands[0] is not MemoryOperand mem) return false;
        if (inst.Operands[1] is not RegisterOperand src) return false;
        if (src.Register != reg) return false;
        if (mem.Base != RegisterId.RBP && mem.Base != RegisterId.RSP) return false;

        disp = mem.Displacement;
        return true;
    }
}
