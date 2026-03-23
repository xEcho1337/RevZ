using System;
using System.Collections.Generic;
using Disassembler.Core.Decompilation.Model;
using Disassembler.Core.Utils;
using ValueType = Disassembler.Core.Decompilation.Model.ValueType;

namespace Disassembler.Core.Decompilation.Simulator;

public class InstructionSimulator(BlockContext context, DataResolver dataResolver, CodeWriter writer)
{
    public void Simulate(Instruction instr)
    {
        switch (instr.Mnemonic)
        {
            case "mov":  HandleMov(instr); break;
            case "lea":  HandleLea(instr); break;
            case "add":  
            case "sub":  HandleArithmetic(instr); break;
            case "xor":  HandleXor(instr); break;
            case "call": HandleCall(instr); break;
            case "ret":  writer.WriteLine("return;"); break;
        }
    }

    private void HandleMov(Instruction instr)
    {
        var dest = instr.Operands[0];
        var src = instr.Operands[1];

        switch (dest)
        {
            case RegisterOperand regDest when src is ImmediateOperand imm:
                context.SetRegister(regDest.Formatted, SymbolicValue.Constant((ulong)imm.Value));
                break;
            case RegisterOperand regDest when src is RegisterOperand regSrc:
                context.SetRegister(regDest.Formatted, context.GetRegister(regSrc.Formatted));
                break;
            case RegisterOperand regDest:
            {
                if (src is MemoryOperand mem)
                {
                    var val = context.ReadMemory(dataResolver, mem, instr.Address, instr.Length);
                    context.SetRegister(regDest.Formatted, val);
                }
                break;
            }
            case MemoryOperand memDest:
            {
                // Store to stack/memory
                var val = src switch
                {
                    RegisterOperand rs => context.GetRegister(rs.Formatted),
                    ImmediateOperand i => SymbolicValue.Constant((ulong)i.Value),
                    _ => null
                };
                if (val != null) context.WriteMemory(memDest, val);
                break;
            }
        }
    }

    private void HandleLea(Instruction instr)
    {
        if (instr.Operands[0] is not RegisterOperand reg) return;
    
        var op1 = instr.Operands[1];
        ulong targetAddr;

        switch (op1)
        {
            case MemoryOperand mem:
                switch (mem.Base)
                {
                    case RegisterId.RIP:
                        targetAddr = instr.Address + (ulong)instr.Length + (ulong)mem.Displacement;
                        break;
                    case null:
                        targetAddr = (ulong)mem.Displacement;
                        break;
                    case RegisterId.RBP:
                        context.SetRegister(reg.Formatted, SymbolicValue.StackVar(mem.Displacement));
                        return;
                    default:
                        return;
                }

                break;
            case LabelOperand label:
                targetAddr = label.Address;
                break;
            default:
                return;
        }

        var resolved = dataResolver.ResolveAddress(targetAddr);
        context.SetRegister(reg.Formatted, resolved);
    }

    private void HandleArithmetic(Instruction instr)
    {
        if (instr.Operands[0] is not RegisterOperand reg || instr.Operands[1] is not ImmediateOperand imm) return;
        
        var old = context.GetRegister(reg.Formatted);
        var isAdd = instr.Mnemonic == "add";
            
        context.SetRegister(reg.Formatted, new SymbolicValue {
            Type = old.Type,
            NumericValue = isAdd ? old.NumericValue + (ulong)imm.Value : old.NumericValue - (ulong)imm.Value,
            Representation = $"({old.Representation} {(isAdd ? "+" : "-")} {imm.Value})"
        });
    }

    private void HandleXor(Instruction instr)
    {
        var d = instr.Operands[0] as RegisterOperand;
        var s = instr.Operands[1] as RegisterOperand;
        
        if (d?.Formatted == s?.Formatted) // xor eax, eax -> eax = 0
            context.SetRegister(d!.Formatted, SymbolicValue.Constant(0));
    }

    private void HandleCall(Instruction instr)
    {
        var funcName = OperandFormatter.Format(instr.Operands[0]);
        var args = new List<string>();
        string[] argRegs = ["rdi", "rsi", "rdx", "rcx", "r8", "r9"];

        Console.WriteLine($"Handling function call: {funcName}");
        // this is a "naive" way, TODO: check function signature
        foreach (var reg in argRegs)
        {
            var val = context.GetRegister(reg);

            Console.WriteLine($"Register {reg} has val {val}: {val.Type}");
            if (val.Type == ValueType.Register) continue;
            
            args.Add(val.ToString());
        }

        writer.WriteLine($"{funcName}({string.Join(", ", args)});");
    }
}